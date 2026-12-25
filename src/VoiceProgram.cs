using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace EchoMimic
{
    /// <summary>
    /// The voice program (Python and its libraries) comes with the mod as one file, because mod managers have trouble with
    /// its 1,600 small files. It is unpacked once into a folder outside the mod. The file's name holds a part of its checksum,
    /// so another version gets a folder of its own. There is one file for Windows and one for Macs, where the game runs in CrossOver.
    /// </summary>
    internal static class VoiceProgram
    {
        /// <summary>The packed program in the mod's folder, or null.</summary>
        internal static string Archive(string mod, bool mac)
        {
            try { return Directory.GetFiles(mod, "runtime-*").FirstOrDefault(f => Regex.IsMatch(Path.GetFileName(f), mac ? @"^runtime-mac-\w+\.tar\.gz$" : @"^runtime-\w+\.zip$")); }
            catch (Exception) { return null; }
        }

        internal static string Folder(string archive, string shared) => Path.Combine(shared, Path.GetFileName(archive).Split('.')[0]);

        /// <summary>Windows only. The folder gets its real name only when everything is inside, so one that was cut off is never used.</summary>
        internal static void Unpack(string archive, string shared)
        {
            string folder = Folder(archive, shared), half = folder + ".part";
            if (Directory.Exists(folder)) return;
            Directory.CreateDirectory(shared);
            if (Directory.Exists(half)) Directory.Delete(half, true);
            ZipFile.ExtractToDirectory(archive, half);
            for (int i = 0; ; i++)
            {
                try { Directory.Move(half, folder); break; }
                catch (IOException) when (i < 20) { System.Threading.Thread.Sleep(500); } // a virus scanner still reads the new files
                catch (UnauthorizedAccessException) when (i < 20) { System.Threading.Thread.Sleep(500); }
            }
            DropOld(shared, folder);
        }

        /// <summary>The program of an earlier version of the mod is not needed any more.</summary>
        internal static void DropOld(string shared, string folder)
        {
            foreach (var old in Directory.GetDirectories(shared, "runtime-*"))
                if (!old.Equals(folder, StringComparison.OrdinalIgnoreCase))
                    try { Directory.Delete(old, true); } catch (Exception) { } // still in use, next time
        }
    }
}
