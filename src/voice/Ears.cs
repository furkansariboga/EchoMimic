using System;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace EchoMimic
{
    /// <summary>Hears with Whisper what players say, and checks whether a made line can be understood. One call at a time.</summary>
    internal sealed class Ears : IListener
    {
        private readonly object _one = new object();
        private readonly Whisper _whisper;

        internal Ears(string folder, string model, int threads) => _whisper = new Whisper(folder, model, threads);

        private Whisper.Result Hear(float[] wav, string[] langs, string expected, bool hint, bool onlyLanguage = false)
        {
            var pcm = new short[wav.Length]; for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(Math.Max(-1f, Math.Min(1f, wav[i])) * 32767f);
            lock (_one) return _whisper.Listen(pcm, Cloner.Rate, langs, expected, hint, onlyLanguage);
        }

        public JObject Listen(float[] wav, string[] langs, string expected)
        {
            var r = Hear(wav, langs, expected, true);
            return new JObject { ["lang"] = r.Language ?? langs[0], ["sure"] = r.Sure, ["text"] = r.Text, ["clear"] = r.Text.Length > 0, ["laugh"] = r.Laugh };
        }

        public (string Lang, float Sure) Language(float[] wav, string[] langs) { var r = Hear(wav, langs, null, false, true); return (r.Language, r.Sure); }

        public float Score(float[] wav, string text, string lang) => Alike(Letters(text, lang), Letters(Hear(wav, new[] { lang }, null, false).Text, lang));

        private static string Letters(string text, string lang) => new string((lang == "tr" ? text.Replace('\u0130', 'i').Replace('I', '\u0131') : text).Normalize(NormalizationForm.FormC).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

        /// <summary>1: the same. The longest common part counts, then the parts left and right of it.</summary>
        internal static float Alike(string a, string b) => a.Length + b.Length == 0 ? 1f : 2f * Same(a, b) / (a.Length + b.Length);

        private static int Same(string a, string b)
        {
            if (a.Length == 0 || b.Length == 0) return 0;
            int best = 0, x = 0, y = 0; var row = new int[b.Length + 1];
            for (int i = 1; i <= a.Length; i++)
                for (int j = b.Length; j > 0; j--) { row[j] = a[i - 1] == b[j - 1] ? row[j - 1] + 1 : 0; if (row[j] > best) { best = row[j]; x = i - best; y = j - best; } }
            return best == 0 ? 0 : best + Same(a.Substring(0, x), b.Substring(0, y)) + Same(a.Substring(x + best), b.Substring(y + best));
        }
        public void Dispose() { lock (_one) _whisper.Dispose(); }
    }
}
