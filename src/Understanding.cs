using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace EchoMimic
{
    /// <summary>
    /// Finds out what a player wants from the words they said, with the patterns in the line files.
    /// Patterns are regular expressions on simplified text: lower case, no punctuation, no Turkish accents.
    /// </summary>
    internal static class Understanding
    {
        private static readonly Dictionary<string, List<KeyValuePair<string, Regex>>> Compiled = new Dictionary<string, List<KeyValuePair<string, Regex>>>();

        /// <summary>The first matching subject in the order of the file, or null.</summary>
        internal static string Subject(string text, string book)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (!Compiled.TryGetValue(book, out var patterns))
                Compiled[book] = patterns = LineBook.Load(book).Patterns
                    .SelectMany(p => new[] { new KeyValuePair<string, Regex>(p.Key, new Regex(string.Join("|", p.Value), RegexOptions.CultureInvariant)), Joined(p.Key, p.Value) })
                    .Where(p => p.Value != null).ToList();
            string simple = Simplify(text), joined = simple.Replace(" ", "");
            string found = null;
            foreach (var pattern in patterns)
                if (pattern.Value.IsMatch((pattern.Value.Options & RegexOptions.ExplicitCapture) != 0 ? joined : simple)) { found = pattern.Key; break; }
            // "Tiplar misin" is a question, but almost certainly a misheard "ziplar misin".
            return found == null || found == "yesno" || found == "question" ? Closest(joined, LineBook.Load(book).Close) ?? found : found;
        }

        /// <summary>The subject of a short sentence that differs from the whole text by one letter in five at most.</summary>
        private static string Closest(string text, List<KeyValuePair<string, string>> sentences)
        {
            string best = null;
            int least = int.MaxValue;
            foreach (var sentence in sentences)
            {
                int longer = System.Math.Max(text.Length, sentence.Value.Length), wrong = Distance(text, sentence.Value);
                if (wrong > System.Math.Max(1, longer / 5) || wrong >= least) continue;
                least = wrong;
                best = sentence.Key;
            }
            return best;
        }

        // Letters to change, add or leave out.
        private static int Distance(string a, string b)
        {
            var row = Enumerable.Range(0, b.Length + 1).ToArray();
            for (int i = 1; i <= a.Length; i++)
            {
                int corner = row[0];
                row[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int above = row[j];
                    row[j] = System.Math.Min(System.Math.Min(above, row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1));
                    corner = above;
                }
            }
            return row[b.Length];
        }

        // The recognizer sometimes puts the gaps between words in the wrong place ("nere desin"), so the longer patterns
        // are tried once more without any gaps. ExplicitCapture only marks these.
        private static KeyValuePair<string, Regex> Joined(string subject, string[] patterns)
        {
            var parts = patterns.Where(p => !p.Contains("\\") && !p.Contains("^")).Select(p => p.Replace(" ", "")).Where(p => p.Length >= 6).ToArray();
            return new KeyValuePair<string, Regex>(subject, parts.Length == 0 ? null : new Regex(string.Join("|", parts), RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture));
        }

        /// <summary>Where to look for the answer, best first.</summary>
        internal static string[] Situations(string subject)
        {
            switch (subject)
            {
                case null: return new[] { "reply", "unheard" };
                case "greet": return new[] { "greet", "reply" };
                // Without a fitting line it did not hear the question. "Good idea." would be a strange answer to "Are you real?".
                // An order is followed, so without a fitting line it follows it silently. "What did you say?" would contradict that.
                case "jump": case "crouch": case "light": return new[] { "answer_done" };
                case "wait": case "come": case "help": case "carry": case "show": return new[] { "answer_" + subject };
                default: return new[] { "answer_" + subject, "unheard", "reply" };
            }
        }

        internal static string Simplify(string text)
        {
            var result = new StringBuilder(text.Length);
            foreach (char raw in text)
            {
                char c = raw;
                switch (c)
                {
                    case 'ç': case 'Ç': c = 'c'; break;
                    case 'ğ': case 'Ğ': c = 'g'; break;
                    case 'ı': case 'I': case 'İ': case 'î': c = 'i'; break;
                    case 'ö': case 'Ö': c = 'o'; break;
                    case 'ş': case 'Ş': c = 's'; break;
                    case 'ü': case 'Ü': case 'û': c = 'u'; break;
                    case 'â': case 'Â': c = 'a'; break;
                    case '\'': case '’': case '\u0307': continue;
                    default: c = char.ToLowerInvariant(c); break;
                }
                if (char.IsLetterOrDigit(c)) result.Append(c);
                else if (result.Length > 0 && result[result.Length - 1] != ' ') result.Append(' ');
            }
            return result.ToString().TrimEnd();
        }
    }
}
