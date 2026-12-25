using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace EchoMimic
{
    /// <summary>
    /// The connection to the voice program: one line of text per message, in both directions.
    /// On Windows it uses the program's own input and output. In CrossOver on a Mac the program runs directly
    /// on macOS, outside the Windows layer, and calls back on a port that only this computer can reach.
    /// </summary>
    internal class VoiceLink
    {
        private const int CallTimeout = 60000; // milliseconds; the first start on a Mac checks every library

        private readonly BlockingCollection<string> _input = new BlockingCollection<string>();
        private TcpClient _client; // held, so it is not collected while its stream is in use

        internal void Send(string line)
        {
            try { _input.Add(line); }
            catch (InvalidOperationException) { /* already closed */ }
        }

        /// <summary>The program ends when its input ends.</summary>
        internal void Close() => _input.CompleteAdding();

        /// <summary>received and ended are called from another thread.</summary>
        internal static VoiceLink Windows(string python, string arguments, string folder, Action<VoiceLink, string> received, Action<VoiceLink, string> ended)
        {
            var process = Process.Start(new ProcessStartInfo(python, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = folder
            });
            var link = new VoiceLink();
            link.Run(process.StandardOutput, process.StandardInput, received, ended);
            return link;
        }

        /// <summary>start gets the port and a password that the program has to send first.</summary>
        internal static VoiceLink Local(Action<int, string> start, Action<VoiceLink, string> received, Action<VoiceLink, string> ended)
        {
            var secret = new byte[16];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(secret);
            string token = BitConverter.ToString(secret).Replace("-", "");
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(1);
            try { start(((IPEndPoint)listener.LocalEndpoint).Port, token); }
            catch { listener.Stop(); throw; }
            var link = new VoiceLink();
            Background("EchoMimic wait", () =>
            {
                try
                {
                    var client = Accept(listener, token, link);
                    if (client == null) { ended(link, link._input.IsAddingCompleted ? null : "The voice program did not answer."); return; }
                    var stream = client.GetStream();
                    var text = new UTF8Encoding(false);
                    link.Run(new StreamReader(stream, text), new StreamWriter(stream, text), received, ended);
                }
                catch (Exception e) { ended(link, e.Message); }
                finally { listener.Stop(); }
            });
            return link;
        }

        private static TcpClient Accept(TcpListener listener, string token, VoiceLink link)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < CallTimeout && !link._input.IsAddingCompleted)
            {
                if (!listener.Pending()) { Thread.Sleep(100); continue; }
                var client = listener.AcceptTcpClient();
                link._client = client;
                try
                {
                    // Byte by byte: a reader would swallow what follows.
                    var stream = client.GetStream();
                    stream.ReadTimeout = 5000;
                    var said = new StringBuilder();
                    for (int b; said.Length <= token.Length && (b = stream.ReadByte()) >= 0 && b != '\n';) said.Append((char)b);
                    if (said.ToString() == token)
                    {
                        stream.ReadTimeout = Timeout.Infinite;
                        client.NoDelay = true;
                        return client;
                    }
                }
                catch (IOException) { }
                client.Close();
            }
            return null;
        }

        private void Run(TextReader reader, TextWriter writer, Action<VoiceLink, string> received, Action<VoiceLink, string> ended)
        {
            Background("EchoMimic write", () =>
            {
                try
                {
                    foreach (var line in _input.GetConsumingEnumerable())
                    {
                        writer.Write(line + "\n");
                        writer.Flush();
                    }
                    writer.Close();
                }
                catch (Exception) { /* the program is gone; the reader reports it */ }
            });
            Background("EchoMimic read", () =>
            {
                string problem = null;
                try
                {
                    string line;
                    while ((line = reader.ReadLine()) != null) received(this, line);
                }
                catch (Exception e) { if (!_input.IsAddingCompleted) problem = e.Message; }
                ended(this, problem);
            });
        }

        private static void Background(string name, ThreadStart work) => new Thread(work) { IsBackground = true, Name = name }.Start();
    }

    /// <summary>What is different when the game runs in CrossOver (Wine) on a Mac.</summary>
    internal static class Mac
    {
        [DllImport("ntdll.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void wine_get_host_version(out IntPtr system, out IntPtr release);

        [DllImport("kernel32.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private static extern IntPtr wine_get_unix_file_name(string path);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetProcessHeap();

        [DllImport("kernel32.dll")]
        private static extern bool HeapFree(IntPtr heap, uint flags, IntPtr memory);

        /// <summary>"Darwin" on a Mac, "Linux" on Linux, null on Windows.</summary>
        internal static string Host()
        {
            try
            {
                wine_get_host_version(out var system, out _);
                return Marshal.PtrToStringAnsi(system);
            }
            catch (EntryPointNotFoundException) { return null; } // real Windows
        }

        internal static string UnixPath(string path)
        {
            var found = wine_get_unix_file_name(Path.GetFullPath(path));
            if (found == IntPtr.Zero) throw new IOException("No macOS path for " + path);
            var bytes = new System.Collections.Generic.List<byte>();
            for (int i = 0; Marshal.ReadByte(found, i) != 0; i++) bytes.Add(Marshal.ReadByte(found, i));
            HeapFree(GetProcessHeap(), 0, found);
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        [DllImport("kernel32.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr wine_get_dos_file_name([MarshalAs(UnmanagedType.LPStr)] string path);

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo { internal int Size; internal IntPtr A, B, C; internal int D, E, F, G, H, I, J, K; internal short L, M; internal IntPtr N, In, Out, Error; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Started { internal IntPtr Process, Thread; internal int ProcessId, ThreadId; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string program, StringBuilder line, IntPtr process, IntPtr thread, bool inherit, uint flags, IntPtr environment, string folder, ref StartupInfo info, out Started started);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>
        /// Runs a program that belongs to the Mac itself. Wine does this when the file is not a Windows program, but it
        /// returns no process, which System.Diagnostics.Process does not expect. No argument may contain a quotation mark.
        /// </summary>
        internal static void Run(string program, params string[] arguments)
        {
            var line = new StringBuilder("\"" + program + "\"");
            foreach (var argument in arguments) line.Append(" \"" + argument + "\"");
            var info = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)) };
            const uint noWindow = 0x08000000;
            if (!CreateProcessW(program, line, IntPtr.Zero, IntPtr.Zero, false, noWindow, IntPtr.Zero, null, ref info, out var started))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            if (started.Process != IntPtr.Zero) CloseHandle(started.Process);
            if (started.Thread != IntPtr.Zero) CloseHandle(started.Thread);
        }

        private static string Bash()
        {
            var found = wine_get_dos_file_name("/bin/bash");
            if (found == IntPtr.Zero) return @"Z:\bin\bash";
            string path = Marshal.PtrToStringUni(found);
            HeapFree(GetProcessHeap(), 0, found);
            return path;
        }

        /// <summary>Another thread. Wine tells nothing about a program of the Mac, so the script leaves a sign.</summary>
        internal static void Unpack(string mod, string archive, string folder, Func<bool> stop)
        {
            string shared = Path.GetDirectoryName(folder), failed = folder + ".failed", log = folder + ".log";
            Directory.CreateDirectory(shared);
            if (File.Exists(failed)) File.Delete(failed);
            if (File.Exists(log)) File.Delete(log);
            Run(Bash(), UnixPath(Path.Combine(mod, "voice", "unpack-mac.sh")), UnixPath(archive), UnixPath(shared).TrimEnd('/') + "/" + Path.GetFileName(folder));
            for (int i = 0; !Directory.Exists(folder); i++)
            {
                if (stop()) return;
                if (i == 60 && !File.Exists(log)) throw new IOException("CrossOver did not start voice/unpack-mac.sh");
                if (File.Exists(failed) || i > 1200) throw new IOException("see " + Path.GetFileName(folder) + ".log in %LOCALAPPDATA%\\EchoMimic of the bottle");
                System.Threading.Thread.Sleep(500);
            }
            VoiceProgram.DropOld(shared, folder);
            foreach (var rest in Directory.GetDirectories(shared, "unpacking-*"))
                if (Directory.GetCreationTimeUtc(rest) < DateTime.UtcNow.AddHours(-1))
                    try { Directory.Delete(rest, true); } catch (Exception) { } // of a try that was cut off; it disturbs nobody
        }

        /// <summary>Starts voice/run-mac.sh and waits for its call. checker may be null.</summary>
        internal static VoiceLink Start(string folder, string python, string models, string checker, int threads, bool hello, Action<VoiceLink, string> received, Action<VoiceLink, string> ended) =>
            VoiceLink.Local((port, token) => Run(Bash(), UnixPath(Path.Combine(folder, "voice", "run-mac.sh")), port.ToString(), token, UnixPath(models),
                checker == null ? "-" : UnixPath(checker), threads.ToString(), UnixPath(python), hello ? "--hello" : ""), received, ended);

        /// <summary>At the start of the game: writes to the log what works here, long before a voice is needed.</summary>
        internal static void Check(string folder, string python, Action<string> good, Action<string> bad)
        {
            string host = Host();
            if (host == null) return;
            good("The game runs in Wine on " + (host == "Darwin" ? "a Mac." : host + "."));
            if (host != "Darwin") return;
            if (!File.Exists(python)) { good("The voice program is not set up yet. The game does that by itself the first time you host."); return; }
            bool answered = false;
            try
            {
                Start(folder, python, folder, null, 1, true, (link, text) => { answered = true; link.Close(); }, (link, problem) =>
                {
                    if (answered) good("The voice program on the Mac answers. This Mac can host.");
                    else bad("The voice program on the Mac does not answer: " + (problem ?? "it ended") + " See voice/mac.log next to the mod. If that file is missing, CrossOver did not start the program.");
                });
            }
            catch (Exception e) { bad("The voice program on the Mac did not start: " + e.Message); }
        }
    }
}
