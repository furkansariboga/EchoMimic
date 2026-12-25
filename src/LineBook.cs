using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Random = UnityEngine.Random;

namespace EchoMimic
{
    /// <summary>The written lines, grouped by situation. Players can edit or add files in the lines folder.</summary>
    internal class LineBook
    {
        internal struct Line { internal string Id, Situation, Text; }

        internal string Language = "en";
        internal readonly List<Line> Lines = new List<Line>();
        internal readonly List<KeyValuePair<string, string[]>> Patterns = new List<KeyValuePair<string, string[]>>();
        internal readonly List<KeyValuePair<string, string>> Close = new List<KeyValuePair<string, string>>(); // subject, short sentence without gaps

        private static readonly Dictionary<string, LineBook> Loaded = new Dictionary<string, LineBook>();
        private static string[] _languages;

        /// <summary>Languages with a line list of their own.</summary>
        internal static string[] Languages => _languages ?? (_languages =
            Directory.GetFiles(Path.Combine(Plugin.Folder, "lines"), "*.json").Select(Path.GetFileNameWithoutExtension).Where(n => n.Length == 2).OrderBy(n => n).ToArray());

        internal static LineBook Load(string name)
        {
            if (Loaded.TryGetValue(name, out var known)) return known;
            var book = new LineBook();
            try
            {
                var json = JObject.Parse(File.ReadAllText(Path.Combine(Plugin.Folder, "lines", Path.GetFileName(name) + ".json")));
                book.Language = (string)json["language"];
                foreach (var situation in ((JObject)json["situations"]).Properties())
                {
                    int number = 0;
                    foreach (var text in situation.Value)
                        book.Lines.Add(new Line { Id = name + "/" + situation.Name + ":" + number++, Situation = situation.Name, Text = (string)text });
                }
                if (json["patterns"] is JObject patterns)
                    foreach (var subject in patterns.Properties())
                        book.Patterns.Add(new KeyValuePair<string, string[]>(subject.Name, subject.Value.Select(t => (string)t).ToArray()));
                if (json["close"] is JObject close)
                    foreach (var subject in close.Properties())
                        foreach (var text in subject.Value) book.Close.Add(new KeyValuePair<string, string>(subject.Name, (string)text));
            }
            catch (Exception e) { Plugin.Log.LogError($"Could not read the line list '{name}': {e.Message}"); }
            return Loaded[name] = book;
        }

        // Lines take seconds to make, so the situations that come up most go first.
        private static readonly string[] First = { "greet", "reply", "smalltalk", "follow", "unheard", "lure", "answer_where", "answer_real", "answer_yesno", "answer_come", "answer_show", "answer_money", "answer_okay", "answer_done", "call", "break", "help", "chase", "search", "catch", "chat", "astray_truck", "astray_far", "funny", "hurry", "alone", "monster", "scared" };

        /// <summary>Random lines, covering every situation before it returns to the first one.</summary>
        internal IEnumerable<Line> Shuffled(int count)
        {
            var groups = Lines.GroupBy(l => l.Situation)
                .Select(g => new Queue<Line>(g.OrderBy(_ => Random.value))).ToList();
            groups = groups.OrderBy(g => (Array.IndexOf(First, g.Peek().Situation) + First.Length + 1) % (First.Length + 1)).ToList();
            var result = new List<Line>();
            // Questions come all the time, so a slow PC first makes a few different answers.
            var replies = groups.FirstOrDefault(g => g.Peek().Situation == "reply");
            for (int i = 0; replies != null && i < 3 && replies.Count > 1 && result.Count < count; i++) result.Add(replies.Dequeue());
            while (result.Count < count && groups.Count > 0)
            {
                foreach (var group in groups)
                    if (result.Count < count) result.Add(group.Dequeue());
                groups.RemoveAll(g => g.Count == 0);
            }
            return result;
        }
    }

    /// <summary>
    /// Host only. Chooses something that fits the moment and the listener's language. All mimics share one memory,
    /// so nobody hears the same line twice within a few minutes (answers to a question: one minute). Returns null when nothing fresh is left.
    /// </summary>
    internal static class LinePicker
    {
        private const float LinePause = 300f, AnswerPause = 60f, PhrasePause = 900f, PhraseDelay = 45f;
        private const float SoonestAgain = 45f;
        private static readonly Dictionary<string, float> NotBefore = new Dictionary<string, float>(), Said = new Dictionary<string, float>();

        internal static string PhraseId(string book, string situation, int number) => book + "/" + situation + ":r" + number;
        private static bool IsPhrase(string id) => id.Contains(":r");
        // The same written line counts as repeated in anybody's voice, a real phrase belongs to one player.
        private static string Key(string player, string id) => IsPhrase(id) ? player + "|" + id : id;

        internal static void Forget() { NotBefore.Clear(); Said.Clear(); }

        /// <summary>A phrase that was said a moment ago would sound like an echo.</summary>
        internal static void HoldBack(string player, string id) => NotBefore[Key(player, id)] = Time.time + PhraseDelay;

        /// <summary>For an answer when nothing new is left: saying something twice in a match is better than silence.</summary>
        internal static string PickAgain(string player, string book, params string[] situations)
        {
            if (player == null || !VoiceNet.Instance.Clips.TryGetValue(player, out var clips)) return null;
            foreach (var situation in situations)
            {
                string line = clips.Keys.Where(id => !IsPhrase(id) && id.StartsWith(book + "/" + situation + ":") && Said.TryGetValue(id, out float time) && Time.time - time > SoonestAgain)
                    .OrderBy(id => Said[id]).FirstOrDefault();
                if (line == null) continue;
                Said[line] = Time.time;
                return line;
            }
            return null;
        }

        internal static string Pick(string player, string book, params string[] situations)
        {
            if (player == null || !VoiceNet.Instance.Clips.TryGetValue(player, out var clips)) return null;
            foreach (var situation in situations)
            {
                var fresh = clips.Keys.Where(id => (id.StartsWith(book + "/" + situation + ":") || id.StartsWith("any/" + situation + ":")) &&
                    (!NotBefore.TryGetValue(Key(player, id), out float time) || Time.time >= time)).ToList();
                if (fresh.Count == 0) continue;
                var real = fresh.Where(IsPhrase).ToList();
                if (real.Count > 0 && (real.Count == fresh.Count || Random.value < 0.5f)) fresh = real;
                string line = fresh[Random.Range(0, fresh.Count)];
                Said[Key(player, line)] = Time.time;
                NotBefore[Key(player, line)] = Time.time + (IsPhrase(line) ? PhrasePause : line.Contains("/answer_") ? AnswerPause : LinePause);
                return line;
            }
            return null;
        }
    }
}
