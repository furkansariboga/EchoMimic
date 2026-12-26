using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace EchoMimic
{
    /// <summary>
    /// Speech recognition with whisper.cpp, a native library that the game loads itself. Slow calls: use it on one thread of its own.
    /// It uses no network and writes nothing to disk.
    /// </summary>
    internal class Whisper : IDisposable
    {
        internal class Result { internal string Language, Text = ""; internal float Sure, Odds, Silence; internal bool Laugh; internal Dictionary<string, float> Languages; }

        private const int Rate = 16000;
        private const int Window = 500, ShortWindow = 300; // 10 and 6 seconds, in steps of 20 ms. The model normally looks at 30, which takes much longer.
        private const int MostTokens = 80;
        private static readonly Regex Laughs = new Regex(@"(h[aeiou])\1\1|\b[ae]?(h[aeiou])\2h?\b|\b(h[aeiou])h?\W+\3h?\b|laugh|gül(?:üş|me sesi)");
        // What the recognizer writes for noise, because it learned from video subtitles.
        private static readonly string[] Invented = { "altyaz", "abone ol", "izlediğiniz için", "subtitle", "for watching", "subscribe" };
        // Shown to the recognizer as if it was said just before. Without it, short orders are often misheard, above all in Turkish.
        private static readonly Dictionary<string, string> Hints = new Dictionary<string, string>
        {
            ["tr"] = " Neredesin? Buraya gel. Eğil, eğilsene! Çömel. Zıpla bakayım. Feneri kapat. Kaç kaç! Dur, beni bekle. Kapı açık mı? Nasılsın?",
            ["en"] = " Where are you? Come here. Crouch! Jump. Turn off your light. Wait for me.",
        };

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryEx(string path, IntPtr none, uint flags);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr library, string name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Text1(byte[] text);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Log(int level, IntPtr text, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetLog(Log log, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Make();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr MakeOf(int kind);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Open(byte[] path, IntPtr settings);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Free(IntPtr thing);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Full(IntPtr ctx, IntPtr settings, float[] sound, int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Mel(IntPtr ctx, float[] sound, int count, int threads);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Detect(IntPtr ctx, int offset, int threads, float[] odds);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Decode(IntPtr ctx, int[] tokens, int count, int past, int threads);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Tokenize(IntPtr ctx, byte[] text, int[] tokens, int most);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Logits(IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Token(IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int LanguageToken(IntPtr ctx, int language);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Number();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int LanguageNumber(byte[] code);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Name(int number);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr TokenText(IntPtr ctx, int token);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private delegate bool Begin(IntPtr ctx, IntPtr state, IntPtr data);
        private static readonly Begin Stop = (ctx, state, data) => false;
        private static readonly Log Quiet = (level, text, data) => { }; // kept here, or it would be collected while the library uses it

        private readonly Mel _mel; private readonly Detect _detect; private readonly Decode _decode; private readonly Tokenize _tokenize;
        private readonly Logits _logits; private readonly TokenText _word; private readonly Free _free, _freeSettings; private readonly MakeOf _make; private readonly Full _full; private readonly LanguageToken _languageToken;
        private readonly Dictionary<string, int> _languages = new Dictionary<string, int>();
        private readonly Dictionary<string, int[]> _hints = new Dictionary<string, int[]>();
        private readonly int _threads, _vocabulary, _end, _start, _before, _nothing, _noTimes, _write, _languageCount;
        private readonly float[] _row;
        private static bool _loaded;
        private int _window;
        private IntPtr _ctx;

        /// <summary>Microsoft's Visual C++ runtime is on nearly every PC with games, but Windows itself does not have it. Returns the first missing file or null.</summary>
        internal static string MissingRuntime() =>
            new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "vcomp140.dll" }.FirstOrDefault(file => LoadLibraryEx(file, IntPtr.Zero, 0) == IntPtr.Zero);

        /// <summary>folder: with whisper.dll and the libraries it needs. model: a ggml file.</summary>
        internal Whisper(string folder, string model, int threads)
        {
            _threads = Math.Max(1, threads);
            IntPtr ggml = Load(folder, "ggml.dll"), whisper = Load(folder, "whisper.dll");
            T Get<T>(IntPtr library, string name) where T : Delegate
            {
                var at = GetProcAddress(library, name);
                if (at == IntPtr.Zero) throw new EntryPointNotFoundException(name);
                return Marshal.GetDelegateForFunctionPointer<T>(at);
            }
            Get<SetLog>(whisper, "whisper_log_set")(Quiet, IntPtr.Zero);
            // Picks the library that suits this processor. Once is enough, the libraries stay until the game ends.
            if (!_loaded) Get<Text1>(ggml, "ggml_backend_load_all_from_path")(Utf8(folder));
            _loaded = true;

            _mel = Get<Mel>(whisper, "whisper_pcm_to_mel");
            _detect = Get<Detect>(whisper, "whisper_lang_auto_detect");
            _decode = Get<Decode>(whisper, "whisper_decode");
            _tokenize = Get<Tokenize>(whisper, "whisper_tokenize");
            _logits = Get<Logits>(whisper, "whisper_get_logits");
            _word = Get<TokenText>(whisper, "whisper_token_to_str");
            _free = Get<Free>(whisper, "whisper_free");
            _make = Get<MakeOf>(whisper, "whisper_full_default_params_by_ref");
            _full = Get<Full>(whisper, "whisper_full");
            _freeSettings = Get<Free>(whisper, "whisper_free_params");
            _languageToken = Get<LanguageToken>(whisper, "whisper_token_lang");

            // A large struct goes to a function as a pointer in 64-bit Windows, so the library's own defaults can be handed back.
            var settings = Get<Make>(whisper, "whisper_context_default_params_by_ref")();
            Marshal.WriteByte(settings, 0, 0); // use_gpu
            _ctx = Get<Open>(whisper, "whisper_init_from_file_with_params")(Utf8(model), settings);
            Get<Free>(whisper, "whisper_free_context_params")(settings);
            if (_ctx == IntPtr.Zero) throw new InvalidDataException("the speech model could not be opened");
            try
            {
                int One(string name) => Get<Token>(whisper, name)(_ctx);
                _vocabulary = One("whisper_n_vocab");
                _end = One("whisper_token_eot");
                _start = One("whisper_token_sot");
                _before = One("whisper_token_prev");
                _nothing = One("whisper_token_nosp");
                _noTimes = One("whisper_token_not");
                _write = One("whisper_token_transcribe");
                _row = new float[_vocabulary];
                _languageCount = Get<Number>(whisper, "whisper_lang_max_id")() + 1;
                var name1 = Get<Name>(whisper, "whisper_lang_str");
                for (int i = 0; i < _languageCount; i++) _languages[Read(name1(i))] = i;
                Look(Window);
            }
            catch (Exception) { Dispose(); throw; }
        }

        // Only whisper_full can set the window, and it stays set for the calls after it. It is told to stop before it listens.
        private void Look(int window)
        {
            if (window == _window) return;
            var settings = _make(0);
            try
            {
                float At(int offset) => BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(settings, offset)), 0);
                if (Math.Abs(At(32) - 0.01f) > 1e-6f || Math.Abs(At(140) - 0.6f) > 1e-6f || Marshal.ReadIntPtr(settings, 192) != IntPtr.Zero)
                    throw new NotSupportedException("this version of whisper.dll is not the expected one");
                Marshal.WriteInt32(settings, 4, _threads);
                Marshal.WriteInt32(settings, 56, window); // audio_ctx
                Marshal.WriteIntPtr(settings, 192, Marshal.GetFunctionPointerForDelegate(Stop)); // encoder_begin_callback
                if (_full(_ctx, settings, new float[2 * Rate], 2 * Rate) != 0) throw new InvalidOperationException("the speech model could not be set up");
                _window = window;
            }
            finally { _freeSettings(settings); }
        }

        /// <summary>pcm: 16-bit mono at the given rate. languages: the ones that count. expected: what this player spoke before, or null.</summary>
        internal Result Listen(short[] pcm, int rate, IList<string> languages, string expected, bool useHint = true, bool onlyLanguage = false)
        {
            var result = new Result();
            const int lead = 3200; // a word right at the start is easily lost
            int count = (int)Math.Min((long)pcm.Length * Rate / rate, Window * 320 - lead);
            if (count < 1) return result;
            languages = languages.Where(_languages.ContainsKey).ToList(); // somebody may have added a file for a language it does not know
            if (languages.Count == 0) return result;
            int window = count + lead < (ShortWindow - 60) * 320 ? ShortWindow : Window; // some silence has to follow the words
            Look(window);
            var sound = new float[window * 320];
            for (int i = 0; i < count; i++)
            {
                double at = (double)i * rate / Rate;
                int left = Math.Min((int)at, pcm.Length - 1), right = Math.Min(left + 1, pcm.Length - 1);
                sound[lead + i] = (float)((pcm[left] + (pcm[right] - pcm[left]) * (at - left)) / 32768.0);
            }
            var all = new float[_languageCount];
            if (_mel(_ctx, sound, sound.Length, _threads) != 0) throw new InvalidOperationException("the sound could not be prepared");
            int found = _detect(_ctx, 0, _threads, all); // also listens to the sound; the steps below use that
            if (found < 0) throw new InvalidOperationException("the sound could not be read");
            Row(1);
            double silence = Math.Exp(LogOdds(_nothing));
            result.Silence = (float)silence;
            result.Languages = languages.ToDictionary(l => l, l => all[_languages[l]]);

            string language = languages[0];
            float sure = 1f;
            if (languages.Count > 1)
            {
                if (!languages.Any(l => _languages[l] == found) && all[found] > 0.7f && count > 1.5f * Rate) return result; // another language: writing it down in a wrong one only gives nonsense
                float sum = languages.Sum(l => all[_languages[l]]);
                language = languages.OrderByDescending(l => all[_languages[l]]).First();
                sure = all[_languages[language]] / Math.Max(sum, 1e-6f);
                if (expected != null && languages.Contains(expected) && language != expected && sure < 0.95f) { language = expected; sure = 0f; } // a short sentence often sounds like another language
            }

            result.Language = language;
            result.Sure = sure;
            if (onlyLanguage) return result;

            var prompt = new List<int>();
            if (useHint && Hint(language) is int[] hint) { prompt.Add(_before); prompt.AddRange(hint); }
            prompt.AddRange(new[] { _start, _languageToken(_ctx, _languages[language]), _write, _noTimes });
            var words = new List<int>();
            double odds = 0;
            int past = 0, written = 0;
            var next = prompt.ToArray();
            while (true)
            {
                if (_decode(_ctx, next, next.Length, past, _threads) != 0) throw new InvalidOperationException("the words could not be read");
                past += next.Length;
                Row(next.Length);
                // Everything after the end mark is a special sign.
                int best = _end;
                for (int i = 0; i < _end; i++) if (_row[i] > _row[best]) best = i;
                odds += LogOdds(best);
                written++;
                if (best == _end || written >= MostTokens) break;
                words.Add(best);
                if (Repeats(words) is int loop) { words.RemoveRange(words.Count - loop, loop); break; }
                next = new[] { best };
            }
            string text = Encoding.UTF8.GetString(words.SelectMany(w => ReadBytes(_word(_ctx, w))).ToArray()).Trim(), low = Lower(text, language);
            result.Odds = (float)(odds / written);
            if (Invented.Any(low.Contains) || odds / written < -0.9 || silence > 0.6 || low.Count(char.IsLetterOrDigit) < 2) return result;
            result.Text = text;
            result.Laugh = Laughs.IsMatch(Regex.Replace(low, @"(.)\1+", "$1")); // "ahahhaa" counts as "ahaha"
            return result;
        }

        /// <summary>It sometimes writes the same sentence again and again. Returns the length of what now stands there three times in a row.</summary>
        private static int? Repeats(List<int> words)
        {
            for (int length = 3; length * 3 <= words.Count; length++)
            {
                int i = words.Count - 1, first = words.Count - 2 * length;
                while (i >= first && words[i] == words[i - length]) i--;
                if (i < first) return length;
            }
            return null;
        }

        private int[] Hint(string language)
        {
            if (_hints.TryGetValue(language, out var tokens)) return tokens;
            if (Hints.TryGetValue(language, out var text))
            {
                var room = new int[200];
                int count = _tokenize(_ctx, Utf8(text), room, room.Length);
                tokens = count > 0 ? room.Take(count).ToArray() : null;
            }
            return _hints[language] = tokens;
        }

        // One row for each token that went in, but only the last one is filled.
        private void Row(int tokens) => Marshal.Copy(IntPtr.Add(_logits(_ctx), (tokens - 1) * _vocabulary * sizeof(float)), _row, 0, _vocabulary);

        private double LogOdds(int token)
        {
            double most = _row.Max(), sum = 0;
            foreach (float v in _row) sum += Math.Exp(v - most);
            return _row[token] - most - Math.Log(sum);
        }

        private static string Lower(string text, string language) =>
            (language == "tr" ? text.Replace('İ', 'i').Replace('I', 'ı') : text).ToLowerInvariant();

        private static IntPtr Load(string folder, string file)
        {
            var library = LoadLibraryEx(Path.Combine(folder, file), IntPtr.Zero, 8); // 8: look for the other libraries in the same folder
            return library != IntPtr.Zero ? library : throw new DllNotFoundException($"{file} could not be loaded (error {Marshal.GetLastWin32Error()})");
        }

        private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");
        private static string Read(IntPtr text) => Encoding.UTF8.GetString(ReadBytes(text));

        private static byte[] ReadBytes(IntPtr text)
        {
            int length = 0;
            while (Marshal.ReadByte(text, length) != 0) length++;
            var bytes = new byte[length];
            Marshal.Copy(text, bytes, 0, length);
            return bytes;
        }

        public void Dispose()
        {
            if (_ctx != IntPtr.Zero) _free(_ctx);
            _ctx = IntPtr.Zero;
        }
    }
}
