using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace EchoMimic
{
    /// <summary>
    /// Host only. Starts the local voice model as a separate low-priority process and prepares the
    /// written lines in every player's voice while the game is running.
    /// </summary>
    internal class VoiceEngine : MonoBehaviour
    {
        internal static VoiceEngine Instance;

        private class Job { internal string Player, Book, Id, Text; }
        private class Phrase { internal string Player, Situation; internal short[] Pcm; internal bool LanguageKnown, Keep; internal float Time; }

        private const int MaxPhrases = 60; // per player

        private readonly ConcurrentQueue<JObject> _replies = new ConcurrentQueue<JObject>();
        private readonly Dictionary<string, Queue<Job>> _todo = new Dictionary<string, Queue<Job>>();
        private readonly Dictionary<string, short[]> _waitingVoices = new Dictionary<string, short[]>();
        private readonly Dictionary<string, short[]> _samples = new Dictionary<string, short[]>(); // for a restart
        private readonly Dictionary<string, Phrase> _phrases = new Dictionary<string, Phrase>();
        private readonly Dictionary<string, int> _phraseCount = new Dictionary<string, int>();
        private readonly Dictionary<string, float> _phraseTime = new Dictionary<string, float>(), _keptTime = new Dictionary<string, float>();
        private readonly Dictionary<string, Dictionary<string, float>> _spoken = new Dictionary<string, Dictionary<string, float>>();
        private readonly HashSet<string> _voices = new HashSet<string>(), _wanted = new HashSet<string>(), _failed = new HashSet<string>(); // learned; sent to the model; lines that were not clear
        private readonly List<string> _turns = new List<string>();
        private int _phraseNumber, _crashes;
        private readonly object _starting = new object();
        private volatile VoiceLink _link;
        private bool _ready, _busy, _broken, _copiedFirst;

        private void Awake() => Instance = this;
        private void OnApplicationQuit() => Stop();

        internal void AddVoice(string player, short[] pcm)
        {
            _waitingVoices[player] = pcm;
            if (_broken) return;
            if (_link == null) StartWorker();
            else if (_ready) SendVoices();
        }

        private static readonly HashSet<string> Situations = new HashSet<string> { "hurt", "monster", "broke", "loot", "smalltalk", "alone" };

        /// <summary>The recognizer runs, so the answer can depend on what was said.</summary>
        internal bool Listens { get; private set; }

        /// <summary>
        /// Something a player said. The speech recognizer writes it down: a mimic close by may answer it, and with
        /// keep it can be heard again later.
        /// </summary>
        internal void AddPhrase(string player, string situation, short[] pcm, bool keep)
        {
            if (!Situations.Contains(situation) || pcm.Length > 6 * Audio.Rate) return;
            if (_phraseTime.TryGetValue(player, out float last) && Time.time - last < 0.7f) return;
            _phraseTime[player] = Time.time;
            if (keep && _keptTime.TryGetValue(player, out float kept) && Time.time - kept < 5f) keep = false; // still worth an answer
            if (keep) _keptTime[player] = Time.time;
            if (!keep && !Listens) return;
            var phrase = new Phrase { Player = player, Situation = situation, Pcm = pcm, Keep = keep, Time = Time.time };
            if (_link == null && !_broken) StartWorker();
            if (_broken) { SharePhrase(phrase, "any", situation); return; }
            string id = (_phraseNumber++).ToString();
            _phrases[id] = phrase;
            if (_ready) Listen(id, phrase); // otherwise it waits for the model
        }

        private void Listen(string id, Phrase phrase)
        {
            // Too short to tell the language: trust what is known about this player.
            string known = BookFor(phrase.Player), expected = known == null ? null : LineBook.Load(known).Language;
            var langs = known == null || phrase.Pcm.Length >= 2 * Audio.Rate ? WantedLanguages : new[] { expected };
            phrase.LanguageKnown = langs.Length == 1;
            Send(new { op = "listen", player = phrase.Player, id, pcm = Audio.ToBase64(phrase.Pcm), langs, expected });
        }

        private void SharePhrase(Phrase phrase, string book, string situation)
        {
            _phraseCount.TryGetValue(phrase.Player, out int number);
            if (number >= MaxPhrases) return;
            _phraseCount[phrase.Player] = number + 1;
            string id = LinePicker.PhraseId(book, situation, number);
            LinePicker.HoldBack(phrase.Player, id);
            VoiceNet.Instance.ShareLine(phrase.Player, id, phrase.Pcm);
            Plugin.Log.LogInfo("Real phrase kept as " + id + ".");
        }

        private static bool AutoLanguage => Plugin.Language.Value.Trim().ToLowerInvariant() == "auto";
        private static string[] WantedLanguages => AutoLanguage ? LineBook.Languages : new[] { LineBook.Load(Plugin.Language.Value).Language };

        /// <summary>The line list for a player: the language they speak, or null when nobody knows yet.</summary>
        internal string BookFor(string player)
        {
            if (!AutoLanguage) return Plugin.Language.Value;
            return player != null && _spoken.TryGetValue(player, out var odds) ? odds.OrderByDescending(o => o.Value).First().Key : null;
        }

        internal static string DefaultBook =>
            !AutoLanguage ? Plugin.Language.Value : Application.systemLanguage == SystemLanguage.Turkish ? "tr" : "en";

        // Newer speech counts more, so a player who changes language is followed after about three phrases.
        private void NoteLanguage(string player, string language, float sure, float weight)
        {
            if (string.IsNullOrEmpty(language) || sure < 0.6f) return;
            if (!_spoken.TryGetValue(player, out var odds)) _spoken[player] = odds = new Dictionary<string, float>();
            foreach (var known in odds.Keys.ToList()) odds[known] *= 0.85f;
            odds.TryGetValue(language, out float now);
            odds[language] = now + sure * weight;
            PlanLines();
        }

        /// <summary>Every known voice gets lines in every language that is spoken in the room.</summary>
        private void PlanLines()
        {
            var books = AutoLanguage ? SemiFunc.PlayerGetAll().Select(p => BookFor(p.steamID)).Where(b => b != null).Distinct().ToList() : new List<string>();
            if (books.Count == 0) books.Add(DefaultBook);
            foreach (var player in _voices)
                foreach (var book in books)
                {
                    string key = player + "|" + book;
                    if (_todo.ContainsKey(key)) continue;
                    VoiceNet.Instance.Clips.TryGetValue(player, out var made); // not empty after a restart of the model
                    _todo[key] = new Queue<Job>(LineBook.Load(book).Shuffled(Plugin.LinesPerPlayer.Value).Where(l => made == null || !made.ContainsKey(l.Id))
                        .Select(l => new Job { Player = player, Book = book, Id = l.Id, Text = l.Text }));
                    _turns.Add(key);
                    Plugin.Log.LogInfo($"Preparing {_todo[key].Count} lines in '{book}'.");
                }
        }

        private void StartWorker()
        {
            string python = Python, models = Models, checker = Path.Combine(Path.GetDirectoryName(models.TrimEnd('/', '\\')) ?? "", "whisper-small");
            string script = Path.Combine(Plugin.Folder, "voice", "worker.py");
            bool program = File.Exists(python) && File.Exists(script);
            if (!program || !Directory.Exists(models))
            {
                _broken = true;
                Plugin.Log.LogWarning($"{(program ? "The speech models are not here yet." : NeedsProgram ? "The voice program is not unpacked yet." : "The voice program is missing. Install the mod again.")} Until then the mimic only repeats real phrases.");
                return;
            }
            try
            {
                bool check = Directory.Exists(checker);
                lock (_starting)
                _link = OnMac
                    ? Mac.Start(Plugin.Folder, python, models, check ? checker : null, Plugin.CpuThreads.Value, false, Received, Ended)
                    : VoiceLink.Windows(python, $"-I -B \"{script}\" --models \"{models}\" --threads {Plugin.CpuThreads.Value} --device {(Plugin.UseGpu.Value ? "auto" : "cpu")}" +
                        (check ? $" --checker \"{checker}\"" : ""), Plugin.Folder, Received, Ended);
                Plugin.Log.LogInfo("Voice model is starting.");
            }
            catch (Exception e)
            {
                _broken = true;
                Plugin.Log.LogError("The voice model did not start: " + e.Message);
            }
        }

        internal static string Shared => Path.GetDirectoryName(ModelDownload.Folder);
        private static bool OwnSetup => File.Exists(Path.Combine(Shared, "ready.txt")); // voice/setup.ps1 was run, which can use the graphics card

        internal static readonly bool OnMac = Mac.Host() == "Darwin";
        internal static string Archive => VoiceProgram.Archive(Plugin.Folder, OnMac);

        internal static string Python =>
            !string.IsNullOrWhiteSpace(Plugin.VoicePython.Value) ? Plugin.VoicePython.Value :
            OwnSetup ? Path.Combine(Shared, "voice-env", "Scripts", "python.exe") :
            Path.Combine(Archive is string packed ? VoiceProgram.Folder(packed, Shared) : Path.Combine(Plugin.Folder, "runtime"), OnMac ? Path.Combine("bin", "python3.12") : "python.exe");

        // A folder of its own for each version of the model: some files of two versions have the same size.
        private const string Voice = "chatterbox-v3";

        private static string Models
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Plugin.VoiceModels.Value)) return Plugin.VoiceModels.Value;
                string near = Path.Combine(Plugin.Folder, "models", Voice);
                return Directory.Exists(near) || !ModelDownload.Complete ? near : Path.Combine(ModelDownload.Folder, Voice);
            }
        }

        /// <summary>The voice program has to be unpacked.</summary>
        internal static bool NeedsProgram => !File.Exists(Python) && string.IsNullOrWhiteSpace(Plugin.VoicePython.Value) && Archive != null;

        /// <summary>The voice program is here, or can be unpacked, and the models are missing.</summary>
        internal static bool NeedsModels => (File.Exists(Python) || NeedsProgram) && !Directory.Exists(Models);

        /// <summary>The models have arrived.</summary>
        internal void Retry()
        {
            if (_link != null) return;
            _broken = false;
            if (_waitingVoices.Count > 0) StartWorker();
        }

        // Other threads. The lock waits until _link is set, so a program that ends at once is noticed.
        private void Received(VoiceLink link, string text)
        {
            var reply = JObject.Parse(text);
            lock (_starting) if (link == _link) _replies.Enqueue(reply);
        }

        private void Ended(VoiceLink link, string problem)
        {
            if (problem != null) Plugin.Log.LogWarning("Voice model output: " + problem);
            lock (_starting) if (link == _link) _replies.Enqueue(new JObject { ["event"] = "exit" });
        }

        private void Send(object message) => _link.Send(JsonConvert.SerializeObject(message, new JsonSerializerSettings { StringEscapeHandling = StringEscapeHandling.EscapeNonAscii }));

        private void SendVoices()
        {
            foreach (var voice in _waitingVoices)
            {
                _wanted.Add(voice.Key);
                _samples[voice.Key] = voice.Value;
                Send(new { op = "voice", player = voice.Key, pcm = Audio.ToBase64(voice.Value), langs = WantedLanguages });
            }
            _waitingVoices.Clear();
        }

        private void Update()
        {
            while (_replies.TryDequeue(out var reply)) Handle(reply);
            if (!_ready || _busy) return;
            // In turn, so everybody gets a voice early. Every other line goes to a player who is being copied right now.
            _copiedFirst = !_copiedFirst;
            string next = (_copiedFirst ? _turns.FirstOrDefault(k => _todo[k].Count > 0 && Mimic.IsCopied(_todo[k].Peek().Player)) : null)
                ?? _turns.FirstOrDefault(k => _todo[k].Count > 0);
            if (next == null) return;
            _turns.Remove(next);
            _turns.Add(next);
            var job = _todo[next].Dequeue();
            _busy = true;
            Send(new { op = "say", player = job.Player, id = job.Id, text = job.Text, lang = LineBook.Load(job.Book).Language });
        }

        // What was said beats where it was said.
        private static readonly Regex Greeting = new Regex(@"^\W*(selam|merhaba|naber|n'aber|hey|hi|hello|what's up)\b", RegexOptions.IgnoreCase);
        private static readonly Regex Answer = new Regex(@"^\W*(evet|aynen|tamam|olur|yok|hay\u0131r|yes|yeah|yep|no|nope|okay|ok|sure)\b(\W+\w+){0,2}\W*$", RegexOptions.IgnoreCase);
        private static readonly Regex Calling = new Regex(@"\b(neredesin|neredesiniz|kimse yok mu|where are you)\b", RegexOptions.IgnoreCase);
        // Players talking about the mimic itself would give it away.
        private static readonly Regex Suspicious = new Regex(@"mimi[ck]|taklit|robot|sahte|fake|imposter|impostor", RegexOptions.IgnoreCase);

        private void Heard(JObject reply)
        {
            string id = (string)reply["id"];
            if (id == null || !_phrases.TryGetValue(id, out var phrase)) return;
            _phrases.Remove(id);
            string language = (string)reply["lang"], text = (string)reply["text"] ?? "";
            string book = AutoLanguage ? language : Plugin.Language.Value;
            if (language != null) Plugin.Log.LogDebug($"Heard after {Time.time - phrase.Time:0.0} s in {language}.");
            if (language != null && Time.time - phrase.Time < 6f) Mimic.Understood(phrase.Player, text, book, (bool?)reply["laugh"] ?? false);
            if (!phrase.Keep) return;
            if (language == null) { SharePhrase(phrase, "any", phrase.Situation); return; } // no recognizer installed
            if ((bool)reply["laugh"]) { SharePhrase(phrase, "any", "laugh"); return; }
            if (!(bool)reply["clear"] || Suspicious.IsMatch(text)) return;
            if (!phrase.LanguageKnown) NoteLanguage(phrase.Player, language, (float)reply["sure"], phrase.Pcm.Length / (float)Audio.Rate);
            string situation = Greeting.IsMatch(text) ? "greet" : Answer.IsMatch(text) ? "reply" : Calling.IsMatch(text) ? "alone" : phrase.Situation;
            SharePhrase(phrase, book, situation);
        }

        private void Handle(JObject reply)
        {
            switch ((string)reply["event"])
            {
                case "ready":
                    _ready = true;
                    Listens = (bool?)reply["listens"] ?? false;
                    Plugin.Log.LogInfo($"Voice model is ready, running on the {reply["device"]}.");
                    SendVoices();
                    foreach (var phrase in _phrases) Listen(phrase.Key, phrase.Value);
                    break;
                case "voice":
                    string owner = (string)reply["player"];
                    if (!_wanted.Contains(owner)) break; // left while the sample was on its way
                    Plugin.Log.LogInfo($"Learned one player's voice, language {reply["lang"]}.");
                    _voices.Add(owner);
                    if (!_spoken.ContainsKey(owner)) NoteLanguage(owner, (string)reply["lang"], (float?)reply["sure"] ?? 0f, 8f);
                    PlanLines();
                    break;
                case "heard":
                    Heard(reply);
                    break;
                case "audio":
                    _busy = false;
                    if (!_voices.Contains((string)reply["player"])) break;
                    VoiceNet.Instance.ShareLine((string)reply["player"], (string)reply["id"], Audio.FromBase64((string)reply["pcm"]));
                    Plugin.Log.LogDebug($"Line {reply["id"]} ready in {reply["took"]} s, clarity {reply["score"]}, tries {reply["tries"]}, {reply["device"]}.");
                    break;
                case "error":
                    if (reply["id"] != null && reply["id"].Type != JTokenType.Null)
                    {
                        _busy = false;
                        Replace((string)reply["player"], (string)reply["id"]);
                    }
                    Plugin.Log.LogWarning("Voice model: " + reply["message"]);
                    if ((bool?)reply["fatal"] == true) _broken = true;
                    break;
                case "exit":
                    bool again = !_broken && _crashes++ < 2;
                    Stop(true); // the lines that exist still need to know who speaks what
                    _broken = !again;
                    Plugin.Log.LogWarning("Voice model stopped. The lines made so far stay in use." + (again ? " It starts again." : ""));
                    if (!again) break;
                    foreach (var sample in _samples) _waitingVoices[sample.Key] = sample.Value;
                    Invoke(nameof(Revive), 5f);
                    break;
            }
        }

        /// <summary>A line did not come out clearly in this voice: another one for the same situation takes its place.</summary>
        private void Replace(string player, string id)
        {
            string book = id.Split('/')[0], situation = id.Split('/', ':').ElementAtOrDefault(1), key = player + "|" + book;
            if (!_voices.Contains(player) || !_todo.TryGetValue(key, out var queue)) return;
            _failed.Add(player + "|" + id);
            VoiceNet.Instance.Clips.TryGetValue(player, out var made);
            var other = LineBook.Load(book).Lines.Where(l => l.Situation == situation && !_failed.Contains(player + "|" + l.Id) &&
                (made == null || !made.ContainsKey(l.Id)) && queue.All(j => j.Id != l.Id)).OrderBy(_ => UnityEngine.Random.value).FirstOrDefault();
            if (other.Id == null) return;
            var next = new Job { Player = player, Book = book, Id = other.Id, Text = other.Text };
            var rest = queue.ToList();
            bool urgent = made == null || !made.Keys.Any(k => k.StartsWith(book + "/" + situation + ":")); // nothing to say in this situation yet
            queue.Clear();
            if (urgent) queue.Enqueue(next);
            foreach (var job in rest) queue.Enqueue(job);
            if (!urgent) queue.Enqueue(next);
        }

        private void Revive() { if (_link == null && !_broken) StartWorker(); }

        /// <summary>The player has left or does not want to be imitated any more.</summary>
        internal void Forget(string player)
        {
            _waitingVoices.Remove(player);
            _samples.Remove(player);
            _voices.Remove(player);
            _wanted.Remove(player);
            _spoken.Remove(player);
            _phraseTime.Remove(player);
            _keptTime.Remove(player);
            _phraseCount.Remove(player);
            _failed.RemoveWhere(f => f.StartsWith(player + "|"));
            foreach (var id in _phrases.Where(p => p.Value.Player == player).Select(p => p.Key).ToList()) _phrases.Remove(id);
            foreach (var key in _turns.Where(k => k.StartsWith(player + "|")).ToList()) { _turns.Remove(key); _todo.Remove(key); }
            if (_ready) Send(new { op = "forget", player });
        }

        internal void Stop(bool keepLanguages = false)
        {
            _link?.Close();
            _link = null;
            _ready = _busy = _broken = Listens = false;
            _todo.Clear();
            _turns.Clear();
            _waitingVoices.Clear();
            _phrases.Clear();
            _phraseTime.Clear();
            _keptTime.Clear();
            CancelInvoke();
            if (!keepLanguages)
            {
                _spoken.Clear();
                _phraseCount.Clear();
                _samples.Clear();
                _failed.Clear();
                _crashes = 0;
            }
            _voices.Clear();
            _wanted.Clear();
            while (_replies.TryDequeue(out _)) { }
        }
    }
}
