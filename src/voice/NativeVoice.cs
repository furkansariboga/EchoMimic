using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EchoMimic
{
    /// <summary>Writes down what a recording says.</summary>
    internal interface IListener : IDisposable
    {
        /// <summary>lang, sure, text, clear, laugh</summary>
        JObject Listen(float[] wav, string[] langs, string expected);
        (string Lang, float Sure) Language(float[] wav, string[] langs);
        /// <summary>How well a made line can be understood, 0..1.</summary>
        float Score(float[] wav, string text, string lang);
    }

    /// <summary>
    /// The voice models inside the game, on their own quiet threads.
    /// </summary>
    internal sealed class NativeVoice
    {
        // exaggeration, temperature, text guidance for each attempt
        private static readonly (float, double, float)[] Attempts = { (0.5f, 0.8, 0.5f), (0.5f, 0.7, 0f), (0.7f, 0.6, 0.3f), (0.3f, 0.5, 0.5f) };
        private const float Good = 0.85f, Reject = 0.75f;

        private readonly BlockingCollection<JObject> _work = new BlockingCollection<JObject>(), _toHear = new BlockingCollection<JObject>();
        private readonly Action<NativeVoice, JObject> _send;
        private volatile bool _closed;

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32")] private static extern uint GetCurrentProcessId();
        [DllImport("kernel32")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint process);
        [DllImport("kernel32")] private static extern bool Thread32First(IntPtr snapshot, ref ThreadEntry entry);
        [DllImport("kernel32")] private static extern bool Thread32Next(IntPtr snapshot, ref ThreadEntry entry);
        [DllImport("kernel32")] private static extern IntPtr OpenThread(uint access, bool inherit, uint id);
        [DllImport("kernel32")] private static extern bool SetThreadPriority(IntPtr thread, int priority);
        [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr handle);
        [StructLayout(LayoutKind.Sequential)] private struct ThreadEntry { internal uint Size, Usage, Id, Process; internal int Base, Delta; internal uint Flags; }

        internal NativeVoice(string libraries, string models, int threads, Func<IListener> listener, Action<NativeVoice, JObject> send)
        {
            _send = send;
            Quiet("EchoMimic voice", () => Speak(libraries, models, threads, listener));
        }

        internal void Send(JObject message) { try { ((string)message["op"] == "listen" ? _toHear : _work).Add(message); } catch (InvalidOperationException) { } }

        /// <summary>The models are freed when the line that is being made has ended.</summary>
        internal void Close() { _closed = true; _work.CompleteAdding(); _toHear.CompleteAdding(); }

        private static void Quiet(string name, ThreadStart work) => new Thread(work) { IsBackground = true, Name = name, Priority = System.Threading.ThreadPriority.BelowNormal }.Start();

        private void Tell(object message) { if (!_closed) _send(this, JObject.FromObject(message)); }

        private static HashSet<uint> Threads()
        {
            var all = new HashSet<uint>(); var shot = CreateToolhelp32Snapshot(4, 0); var e = new ThreadEntry { Size = (uint)Marshal.SizeOf<ThreadEntry>() };
            for (bool more = Thread32First(shot, ref e); more; more = Thread32Next(shot, ref e)) if (e.Process == GetCurrentProcessId()) all.Add(e.Id);
            CloseHandle(shot); return all;
        }

        /// <summary>The library starts its own threads. The game goes first.</summary>
        private static T Calm<T>(Func<T> load)
        {
            var before = Threads(); var made = load();
            foreach (var id in Threads()) if (!before.Contains(id)) { var t = OpenThread(0x20, false, id); if (t != IntPtr.Zero) { SetThreadPriority(t, -1); CloseHandle(t); } }
            return made;
        }

        private void Speak(string libraries, string models, int threads, Func<IListener> listener)
        {
            Cloner cloner = null; IListener ears = null, checker = null;
            try
            {
                // By its full path: Windows has an older library with the same name.
                if (LoadLibraryW(Path.Combine(libraries, "onnxruntime.dll")) == IntPtr.Zero) throw new DllNotFoundException("onnxruntime.dll, Windows error " + Marshal.GetLastWin32Error());
                cloner = Calm(() => new Cloner(models, threads, Pieces.Load(Path.Combine(models, "tokenizer.json"))));
                if (listener != null) { ears = Calm(listener); checker = Calm(listener); } // two, so an answer does not wait until a line is checked
            }
            catch (Exception e) { Tell(new { @event = "error", fatal = true, message = e.GetType().Name + ": " + e.Message }); cloner?.Dispose(); ears?.Dispose(); return; }
            Tell(new { @event = "ready", device = "cpu", listens = ears != null });
            var hears = new ManualResetEvent(false);
            Quiet("EchoMimic ears", () => { try { Hear(ears, cloner); } finally { hears.Set(); } });
            foreach (var m in _work.GetConsumingEnumerable())
            {
                if (_closed) break;
                string player = (string)m["player"], id = (string)m["id"];
                try
                {
                    switch ((string)m["op"])
                    {
                        case "voice":
                            var wav = Floats((string)m["pcm"]); cloner.Add(player, wav);
                            var langs = m["langs"]?.ToObject<string[]>(); var known = checker != null && langs != null ? checker.Language(wav, langs) : (null, 0f);
                            Tell(new { @event = "voice", player, lang = known.Item1, sure = known.Item2 });
                            break;
                        case "forget": cloner.Forget(player); break;
                        case "say":
                            if (!cloner.Knows(player)) throw new ArgumentException("no voice for this player");
                            var clock = Stopwatch.StartNew(); var line = Make(cloner, checker, player, (string)m["text"], (string)m["lang"] ?? "tr", out float score, out int tries, out double check);
                            Tell(new { @event = "audio", player, id, pcm = Text(line), took = Math.Round(clock.Elapsed.TotalSeconds, 2), score = Math.Round(score, 2), tries, check = Math.Round(check, 2), device = "cpu" });
                            break;
                    }
                }
                catch (Exception e) { Tell(new { @event = "error", player, id, message = e.GetType().Name + ": " + e.Message }); }
            }
            hears.WaitOne(); cloner.Dispose(); ears?.Dispose(); checker?.Dispose();
        }

        private static float[] Make(Cloner cloner, IListener ears, string player, string text, string lang, out float score, out int tries, out double check)
        {
            float[] best = null; score = 0f; tries = 0; check = 0;
            foreach (var (exaggeration, temperature, cfg) in Attempts)
            {
                tries++; float[] wav;
                try { wav = cloner.Say(player, text, lang, exaggeration, temperature, cfg); } catch (InvalidOperationException) { continue; }
                if (ears == null) return wav;
                var clock = Stopwatch.StartNew(); float s = ears.Score(wav, text, lang); check += clock.Elapsed.TotalSeconds; if (s > score) { best = wav; score = s; }
                if (s >= Good) break;
            }
            if (best == null || score < Reject) throw new InvalidOperationException($"line was not clear enough ({score:0.00})");
            return best;
        }

        // A player waits for an answer, so listening does not queue behind the making of lines.
        private void Hear(IListener ears, Cloner cloner)
        {
            foreach (var m in _toHear.GetConsumingEnumerable())
            {
                if (_closed) return;
                var langs = m["langs"].ToObject<string[]>(); JObject heard;
                cloner.Go.Reset();
                try { heard = ears == null ? new JObject { ["lang"] = null } : ears.Listen(Floats((string)m["pcm"]), langs, (string)m["expected"]); }
                catch (Exception e) { heard = new JObject { ["lang"] = langs[0], ["sure"] = 0f, ["text"] = "", ["clear"] = false, ["laugh"] = false }; Tell(new { @event = "error", message = "listening failed: " + e.Message }); }
                finally { cloner.Go.Set(); }
                heard["event"] = "heard"; heard["player"] = m["player"]; heard["id"] = m["id"]; if (!_closed) _send(this, heard);
            }
        }

        private static float[] Floats(string base64) { var b = Convert.FromBase64String(base64); var x = new float[b.Length / 2]; for (int i = 0; i < x.Length; i++) x[i] = BitConverter.ToInt16(b, 2 * i) / 32768f; return x; }
        private static string Text(float[] x) { var b = new byte[x.Length * 2]; for (int i = 0; i < x.Length; i++) { short s = (short)(Math.Max(-1f, Math.Min(1f, x[i])) * 32767f); b[2 * i] = (byte)s; b[2 * i + 1] = (byte)(s >> 8); } return Convert.ToBase64String(b); }
    }
}
