using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using Newtonsoft.Json.Linq;
using Photon.Pun;
using UnityEngine;

namespace EchoMimic
{
    /// <summary>
    /// Unpacks the voice program and fetches the speech models the first time somebody hosts, while the game goes on.
    /// The models are data files, not programs: everything that runs comes with the mod. voice/models.json names the exact version, size and checksum of each file.
    /// A download that was cut off goes on where it stopped, also after the game was closed.
    /// </summary>
    internal class ModelDownload : MonoBehaviour
    {
        private const double GentleBytesPerSecond = 3e6; // in a level, so nobody's connection to the match suffers

        private class Part { internal string Path, Url, Sha; internal long Size; }

        private List<Part> _parts;
        private long _total, _have; // bytes
        private volatile bool _running, _finished, _stop, _gentle, _unpacking, _failed;
        private string _archive;
        private volatile string _problem;
        private bool _told;
        private float _look, _hide;

        /// <summary>Where the models are kept, so that an update of the mod does not delete them.</summary>
        internal static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EchoMimic", "models");

        private static List<Part> Read()
        {
            var list = JObject.Parse(File.ReadAllText(Path.Combine(Plugin.Folder, "voice", "models.json")))["models"];
            return list.Select(m => new Part { Path = Path.Combine(Folder, ((string)m["path"]).Replace('/', Path.DirectorySeparatorChar)), Url = (string)m["url"], Sha = (string)m["sha256"], Size = (long)m["size"] }).ToList();
        }

        private static bool Has(Part part) => new FileInfo(part.Path) is var file && file.Exists && file.Length == part.Size;

        /// <summary>A file gets its real name only after its checksum was right.</summary>
        internal static bool Complete
        {
            get
            {
                try { return Read().All(Has); }
                catch (Exception) { return false; }
            }
        }

        private void Update()
        {
            _gentle = SemiFunc.RunIsLevel();
            if (_failed) { _failed = false; _hide = Time.unscaledTime + 30f; }
            if (_finished)
            {
                _finished = false;
                _hide = Time.unscaledTime + 8f;
                Plugin.Log.LogInfo("The voices are set up.");
                VoiceEngine.Instance.Retry();
            }
            if (_running || _told || Time.unscaledTime < _look) return;
            _look = Time.unscaledTime + 2f;
            if (!Plugin.NoticeAnswered.Value || !(PhotonNetwork.InRoom || SemiFunc.RunIsLevel()) || !SemiFunc.IsMasterClientOrSingleplayer()) return;
            _told = true; // one look per start of the game is enough
            _archive = VoiceEngine.NeedsProgram ? VoiceEngine.Archive : null;
            bool models = VoiceEngine.NeedsModels && Plugin.DownloadModels.Value;
            if (_archive == null && !models) return;
            try
            {
                _parts = models ? Read() : new List<Part>();
                _total = _parts.Sum(p => p.Size);
                _have = _parts.Where(Has).Sum(p => p.Size);
                long missing = _total - _have - _parts.Where(p => !Has(p) && File.Exists(p.Path + ".part")).Sum(p => new FileInfo(p.Path + ".part").Length);
                Directory.CreateDirectory(Folder);
                if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Folder))).AvailableFreeSpace < missing + 700_000_000L)
                {
                    _problem = $"needs {missing / 1e9 + 0.7:0.0} GB of free disk space";
                    Plugin.Log.LogWarning("The voices are not set up: not enough free disk space.");
                    _hide = Time.unscaledTime + 30f;
                    return;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("The voices can not be set up: " + e.Message);
                return;
            }
            if (_archive != null) Plugin.Log.LogInfo("Unpacking the voice program into " + VoiceProgram.Folder(_archive, "%LOCALAPPDATA%\\EchoMimic"));
            _unpacking = _archive != null;
            if (_total > 0) Plugin.Log.LogInfo($"Downloading the speech models from huggingface.co, {(_total - _have) / 1e9:0.0} GB.");
            _running = true;
            new Thread(Work) { IsBackground = true, Name = "EchoMimic download", Priority = System.Threading.ThreadPriority.BelowNormal }.Start();
        }

        private void Work()
        {
            if (_archive != null)
            {
                try
                {
                    if (VoiceEngine.OnMac) Mac.Unpack(Plugin.Folder, _archive, VoiceProgram.Folder(_archive, VoiceEngine.Shared), () => _stop);
                    else VoiceProgram.Unpack(_archive, VoiceEngine.Shared);
                    if (_stop) return;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError("The voice program could not be unpacked, so the mimic only repeats real phrases: " + e.Message);
                    _problem = "the voice program could not be unpacked, see the log";
                    _failed = true;
                    _running = false;
                    return;
                }
                _unpacking = false;
                if (VoiceEngine.OnMac) Mac.Check(Plugin.Folder, VoiceEngine.Python, Plugin.Log.LogInfo, Plugin.Log.LogWarning);
            }
            int failures = 0;
            foreach (var part in _parts)
            {
                while (!_stop && !Has(part))
                {
                    long before = Interlocked.Read(ref _have);
                    try
                    {
                        Fetch(part);
                        failures = 0;
                        _problem = null;
                    }
                    catch (Exception e)
                    {
                        if (_stop) return;
                        if (e is ThreadAbortException) return;
                        if (failures++ % 10 == 0) Plugin.Log.LogWarning($"The download of the speech models stopped and will go on by itself: {e.Message}");
                        _problem = "waiting for the connection";
                        Interlocked.Exchange(ref _have, before);
                        for (int i = 0; i < Math.Min(60, 3 * failures) && !_stop; i++) Thread.Sleep(1000);
                    }
                }
                if (_stop) return;
            }
            _running = false;
            _finished = true;
        }

        private void Fetch(Part part)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(part.Path));
            string partial = part.Path + ".part";
            long start = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (start > part.Size) { File.Delete(partial); start = 0; }
            long basis = Interlocked.Read(ref _have);
            if (start < part.Size)
            {
                var request = (HttpWebRequest)WebRequest.Create(part.Url);
                request.UserAgent = "EchoMimic";
                request.Timeout = request.ReadWriteTimeout = 30000;
                if (start > 0) request.AddRange(start);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.ResponseUri.Scheme != "https") throw new IOException("the server sent us to an unsafe address");
                    if (start > 0 && response.StatusCode != HttpStatusCode.PartialContent) start = 0; // it sends the whole file again
                    using (var from = response.GetResponseStream())
                    using (var to = new FileStream(partial, start > 0 ? FileMode.Append : FileMode.Create))
                    {
                        var buffer = new byte[65536];
                        long done = start;
                        Interlocked.Exchange(ref _have, basis + done);
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        long since = 0;
                        for (int n; !_stop && (n = from.Read(buffer, 0, buffer.Length)) > 0;)
                        {
                            to.Write(buffer, 0, n);
                            done += n;
                            since += n;
                            if (done > part.Size) throw new IOException("the file is longer than expected");
                            Interlocked.Exchange(ref _have, basis + done);
                            _problem = null;
                            if (_gentle)
                            {
                                int early = (int)(since / GentleBytesPerSecond * 1000.0 - clock.ElapsedMilliseconds);
                                if (early > 0) Thread.Sleep(Math.Min(early, 1000));
                            }
                            if (clock.ElapsedMilliseconds > 2000) { clock.Restart(); since = 0; }
                        }
                        if (_stop) return;
                    }
                }
            }
            if (new FileInfo(partial).Length < part.Size) throw new IOException("the connection ended early");
            string sum;
            using (var sha = SHA256.Create())
            using (var file = File.OpenRead(partial)) sum = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
            if (!sum.Equals(part.Sha, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partial);
                throw new IOException("a file had a wrong checksum and is fetched again");
            }
            if (File.Exists(part.Path)) File.Delete(part.Path);
            File.Move(partial, part.Path);
            Interlocked.Exchange(ref _have, basis + part.Size);
        }

        private void OnApplicationQuit() => _stop = true;

        private void OnGUI()
        {
            if (!_running && Time.unscaledTime > _hide) return;
            long have = Interlocked.Read(ref _have);
            string text = _problem != null ? $"EchoMimic voices: {_problem}" : _unpacking ? "EchoMimic voices: unpacking" : _running
                ? $"EchoMimic voices: downloading {(_total > 0 ? 100.0 * have / _total : 0):0} %  ({have / 1e9:0.0} of {_total / 1e9:0.0} GB)"
                : "EchoMimic voices: ready";
            float scale = Mathf.Max(1f, Screen.height / 900f);
            var style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(15 * scale), alignment = TextAnchor.LowerRight };
            var place = new Rect(0, Screen.height - 34 * scale, Screen.width - 12 * scale, 28 * scale);
            style.normal.textColor = Color.black;
            GUI.Label(new Rect(place.x + 1, place.y + 1, place.width, place.height), text, style);
            style.normal.textColor = new Color(1f, 0.6f, 0.2f);
            GUI.Label(place, text, style);
        }
    }
}
