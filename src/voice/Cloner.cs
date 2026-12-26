using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Newtonsoft.Json.Linq;

namespace EchoMimic
{
    /// <summary>The text pieces the voice model knows: a small byte pair table with special words.</summary>
    internal sealed class Pieces
    {
        internal Dictionary<string, int> Vocab; internal Dictionary<(string, string), int> Merges; internal string[] Raw, Late; internal Dictionary<string, int> Special; internal int[] Before, After;
        private Regex _raw, _late; private static readonly Regex Words = new Regex(@"\w+|[^\w\s]+", RegexOptions.CultureInvariant);

        internal static Pieces Load(string file)
        {
            var all = JObject.Parse(File.ReadAllText(file)); var model = all["model"]; var ends = (JArray)all["post_processor"]["single"]; var known = all["post_processor"]["special_tokens"];
            var added = all["added_tokens"].ToArray(); int middle = ends.ToList().FindIndex(e => e["Sequence"] != null);
            int[] ids(IEnumerable<JToken> list) => list.SelectMany(e => known[(string)e["SpecialToken"]["id"]]["ids"].Select(i => (int)i)).ToArray();
            string[] words(bool late) => added.Where(a => (bool)a["normalized"] == late).Select(a => (string)a["content"]).ToArray();
            var p = new Pieces
            {
                Vocab = ((JObject)model["vocab"]).Properties().ToDictionary(v => v.Name, v => (int)v.Value),
                Merges = new Dictionary<(string, string), int>(), Raw = words(false), Late = words(true),
                Special = added.ToDictionary(a => (string)a["content"], a => (int)a["id"]), Before = ids(ends.Take(middle)), After = ids(ends.Skip(middle + 1))
            };
            foreach (var m in model["merges"]) { var pair = m.Type == JTokenType.Array ? new[] { (string)m[0], (string)m[1] } : ((string)m).Split(' '); p.Merges[(pair[0], pair[1])] = p.Merges.Count; }
            p._raw = Any(p.Raw); p._late = Any(p.Late);
            return p;
        }

        private static Regex Any(string[] words) => words.Length == 0 ? null : new Regex("(" + string.Join("|", words.OrderByDescending(w => w.Length).Select(Regex.Escape)) + ")");

        internal long[] Encode(string text)
        {
            var ids = new List<int>(Before);
            foreach (var part in Split(_raw, text))
                if (Special.TryGetValue(part, out int id) && Raw.Contains(part)) ids.Add(id);
                else foreach (var piece in Split(_late, part.Normalize(NormalizationForm.FormKD).Replace(" ", "[SPACE]")))
                    if (Special.TryGetValue(piece, out id) && Late.Contains(piece)) ids.Add(id);
                    else foreach (Match word in Words.Matches(piece)) Word(word.Value, ids);
            ids.AddRange(After);
            return ids.Select(i => (long)i).ToArray();
        }

        private static IEnumerable<string> Split(Regex by, string text) => (by == null ? new[] { text } : by.Split(text)).Where(p => p.Length > 0);

        private void Word(string word, List<int> ids)
        {
            var parts = new List<string>();
            for (int i = 0; i < word.Length; i += char.IsSurrogatePair(word, i) ? 2 : 1) parts.Add(word.Substring(i, char.IsSurrogatePair(word, i) ? 2 : 1));
            while (parts.Count > 1)
            {
                int best = int.MaxValue, at = -1;
                for (int i = 0; i + 1 < parts.Count; i++) if (Merges.TryGetValue((parts[i], parts[i + 1]), out int rank) && rank < best) { best = rank; at = i; }
                if (at < 0) break;
                parts[at] += parts[at + 1]; parts.RemoveAt(at + 1);
            }
            foreach (var p in parts) ids.Add(Vocab.TryGetValue(p, out int id) ? id : Vocab["[UNK]"]);
        }
    }

    /// <summary>Copies a voice with the ONNX models, inside this process.</summary>
    internal sealed class Cloner : IDisposable
    {
        internal const int Rate = 24000, Start = 6561, Stop = 6562, Heads = 16, HeadDim = 64, PerSecond = 25;
        private readonly InferenceSession _encoder, _embed, _lm, _decoder; private readonly Pieces _pieces; private readonly Random _random = new Random();
        private readonly string[] _lmIn, _lmOut; private readonly RunOptions _run = new RunOptions();
        private sealed class Voice { internal float[] Cond, X, Feat; internal long[] CondShape, Prompt; }
        /// <summary>Not set: the making of lines waits, because somebody has said something.</summary>
        internal readonly System.Threading.ManualResetEventSlim Go = new System.Threading.ManualResetEventSlim(true);
        private readonly Dictionary<string, Voice> _voices = new Dictionary<string, Voice>();

        internal Cloner(string folder, int threads, Pieces pieces)
        {
            _pieces = pieces;
            OrtEnv.Instance().DisableTelemetryEvents(); // Microsoft's Windows build reports to Windows otherwise
            var o = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            o.AddSessionConfigEntry("session.intra_op.allow_spinning", "0"); // the game needs those CPU cycles
            InferenceSession load(string name) => new InferenceSession(Path.Combine(folder, "onnx", name + ".onnx"), o);
            _encoder = load("speech_encoder"); _embed = load("embed_tokens"); _lm = load("language_model_q4"); _decoder = load("conditional_decoder");
            var past = _lm.OutputMetadata.Keys.Where(k => k.StartsWith("present")).ToArray();
            _lmOut = new[] { "logits" }.Concat(past).ToArray();
            _lmIn = new[] { "inputs_embeds", "attention_mask" }.Concat(past.Select(p => p.Replace("present", "past_key_values"))).ToArray();
        }

        private static OrtValue Of<T>(T[] data, params long[] shape) where T : unmanaged => OrtValue.CreateTensorValueFromMemory(data, shape);

        internal bool Knows(string player) => _voices.ContainsKey(player);
        internal void Forget(string player) => _voices.Remove(player);

        internal void Add(string player, float[] wav)
        {
            float peak = wav.Max(Math.Abs); if (wav.Length < 3 * Rate || peak < 0.01f) throw new ArgumentException("the recording is too short or silent");
            var loud = wav.Select(x => x * (0.9f / peak)).ToArray();
            using (var input = Of(loud, 1, loud.Length))
            using (var r = _encoder.Run(_run, new[] { "audio_values" }, new[] { input }, new[] { "audio_features", "audio_tokens", "speaker_embeddings", "speaker_features" }))
            {
                int n = (int)Math.Min(r[1].GetTensorTypeAndShape().Shape[1], 2.5 * PerSecond); // a shorter prompt is much faster, the voice itself comes from the rest
                _voices[player] = new Voice { Cond = r[0].GetTensorDataAsSpan<float>().ToArray(), CondShape = r[0].GetTensorTypeAndShape().Shape,
                    Prompt = r[1].GetTensorDataAsSpan<long>().Slice(0, n).ToArray(), X = r[2].GetTensorDataAsSpan<float>().ToArray(), Feat = r[3].GetTensorDataAsSpan<float>().Slice(0, 2 * n * 80).ToArray() };
            }
        }

        private float[] Embed(long[] ids, long[] pos, float exaggeration)
        {
            using (var a = Of(ids, 1, ids.Length)) using (var b = Of(pos, 1, pos.Length)) using (var c = Of(new[] { exaggeration }, 1))
            using (var r = _embed.Run(_run, new[] { "input_ids", "position_ids", "exaggeration" }, new[] { a, b, c }, new[] { "inputs_embeds" }))
                return r[0].GetTensorDataAsSpan<float>().ToArray();
        }

        internal float[] Say(string player, string text, string lang, float exaggeration, double temperature, float cfg)
        {
            var v = _voices[player]; text = text.Trim().Normalize(NormalizationForm.FormKD);
            var ids = _pieces.Encode($"[{lang}]{text}");
            var emb = Embed(ids, ids.Select((id, i) => id >= Start ? 0L : i - 1).ToArray(), exaggeration);
            int batch = cfg > 0 ? 2 : 1, width = 1024, length = v.Cond.Length / width + ids.Length;
            var first = new float[batch * length * width];
            for (int b = 0; b < batch; b++)
            {
                int at = b * length * width; v.Cond.CopyTo(first, at); at += v.Cond.Length;
                for (int i = 0; i < ids.Length; i++) if (b == 0 || ids[i] >= Start) Array.Copy(emb, i * width, first, at + i * width, width); // the second row has no text
            }
            var past = Enumerable.Range(0, _lmOut.Length - 1).Select(_ => Of(new float[0], batch, Heads, 0, HeadDim)).ToArray();
            IDisposable held = null;
            var said = new List<long> { Start }; bool done = false; int all = length;
            try
            {
                int limit = (int)(PerSecond * (2.0 + text.Length / 7.0)); var input = first; int now = length;
                for (int n = 0; n < limit; n++)
                {
                    Go.Wait(5000);
                    var mask = new long[batch * all]; for (int i = 0; i < mask.Length; i++) mask[i] = 1;
                    using (var e = Of(input, batch, now, width)) using (var m = Of(mask, batch, all))
                    {
                        var r = _lm.Run(_run, _lmIn, new[] { e, m }.Concat(past).ToArray(), _lmOut);
                        long token;
                        {
                            var logits = r[0].GetTensorDataAsSpan<float>(); int size = (int)r[0].GetTensorTypeAndShape().Shape[2]; var row = new double[size];
                            for (int i = 0; i < size; i++) { double a = logits[(now - 1) * size + i]; row[i] = cfg > 0 ? a + cfg * (a - logits[(2 * now - 1) * size + i]) : a; }
                            token = Pick(row, said, temperature);
                        }
                        if (held != null) held.Dispose(); else foreach (var p in past) p.Dispose();
                        held = r; past = r.Skip(1).ToArray();
                        if (token == Stop) { done = true; break; }
                        said.Add(token);
                        var one = Embed(new[] { token }, new[] { n + 1L }, exaggeration);
                        input = batch == 2 ? one.Concat(one).ToArray() : one; now = 1; all++;
                    }
                }
            }
            finally { held?.Dispose(); }
            if (!done) throw new InvalidOperationException("generation did not stop"); if (said.Count < 6) throw new InvalidOperationException("generation stopped too early");
            var speech = v.Prompt.Concat(said.Skip(1)).ToArray();
            using (var a = Of(speech, 1, speech.Length)) using (var b = Of(v.X, 1, 192)) using (var c = Of(v.Feat, 1, v.Feat.Length / 80, 80))
            using (var r = _decoder.Run(_run, new[] { "speech_tokens", "speaker_embeddings", "speaker_features" }, new[] { a, b, c }, new[] { "waveform" }))
            {
                var w = r[0].GetTensorDataAsSpan<float>().ToArray(); int end = w.Length - Rate / PerSecond, from = 0;
                while (from < end && Math.Abs(w[from]) <= 0.01f) from++; while (end > from && Math.Abs(w[end - 1]) <= 0.01f) end--;
                int pad = (int)(0.06 * Rate); from = Math.Max(0, from - pad); end = Math.Min(w.Length, end + pad);
                return w.Skip(from).Take(end - from).ToArray();
            }
        }

        private long Pick(double[] s, List<long> said, double temperature)
        {
            foreach (var id in said.Distinct()) s[id] = s[id] < 0 ? s[id] * 1.2 : s[id] / 1.2;
            s[Start] = double.NegativeInfinity; for (int i = Stop + 1; i < s.Length; i++) s[i] = double.NegativeInfinity;
            double top = s.Max(); if (temperature <= 0) return Array.IndexOf(s, top);
            double sum = 0; for (int i = 0; i < s.Length; i++) { double p = Math.Exp((s[i] - top) / temperature); s[i] = p < 0.05 ? 0 : p; sum += s[i]; }
            double r = _random.NextDouble() * sum; for (int i = 0; i < s.Length; i++) if (s[i] > 0 && (r -= s[i]) <= 0) return i;
            return Array.IndexOf(s, s.Max());
        }

        public void Dispose() { _encoder.Dispose(); _embed.Dispose(); _lm.Dispose(); _decoder.Dispose(); _run.Dispose(); }
    }
}
