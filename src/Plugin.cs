using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace EchoMimic
{
    [BepInPlugin(Guid, "EchoMimic", "0.3.0")]
    [BepInIncompatibility("asilfurkan.BorrowMimic"), BepInIncompatibility("asilfurkan.BorrowMimicWhisper")]
    [BepInDependency("REPOLib")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "asilfurkan.EchoMimic";

        internal static ManualLogSource Log;
        internal static string Folder;

        internal static ConfigEntry<bool> ShareMyVoice;
        internal static ConfigEntry<bool> NoticeAnswered;
        internal static ConfigEntry<bool> FirstLevel;
        internal static ConfigEntry<int> SpawnRate;
        internal static ConfigEntry<int> MonsterDamage;
        internal static ConfigEntry<int> TruckChance;
        internal static ConfigEntry<int> Health;
        internal static ConfigEntry<string> OnlyForm;
        internal static ConfigEntry<float> TransformAfter;
        internal static ConfigEntry<string> Language;
        internal static ConfigEntry<int> LinesPerPlayer;
        internal static ConfigEntry<int> CpuThreads;
        internal static ConfigEntry<bool> UseGpu;
        internal static ConfigEntry<float> TalkMin;
        internal static ConfigEntry<float> TalkMax;
        internal static ConfigEntry<float> VoiceVolume;
        internal static ConfigEntry<bool> DownloadModels;
        internal static ConfigEntry<string> VoicePython;
        internal static ConfigEntry<string> VoiceModels;

        private void Awake()
        {
            Log = Logger;
            Folder = Path.GetDirectoryName(Info.Location);

            ShareMyVoice = Config.Bind("Privacy", "ShareMyVoice", true,
                "Lets the mimic imitate YOUR voice. A sample of about 10 seconds and short phrases you say during the match are sent to the players in your room, kept in memory only and dropped when the session ends. Turn off to opt out.");
            NoticeAnswered = Config.Bind("Privacy", "NoticeAnswered", false, "The question in the main menu was answered. Your voice is not used before that. Set to false to see the question again.");
            FirstLevel = Config.Bind("Mimic", "FirstLevel", true, "The first level of a run always has a mimic. On later levels the game draws it like any other big monster. Off: it is drawn on the first level, too. The host's setting counts.");
            SpawnRate = Config.Bind("Mimic", "SpawnRate", 100, new ConfigDescription("How often a mimic comes, in percent of the chance of any other big monster. 0: never, 200: twice as often. The first level has its own setting. The host's setting counts.", new AcceptableValueRange<int>(0, 300)));
            MonsterDamage = Config.Bind("Mimic", "MonsterDamage", 100, new ConfigDescription("Damage of the monster to players, in percent. The host's setting counts for everybody.", new AcceptableValueRange<int>(0, 300)));
            TruckChance = Config.Bind("Mimic", "TruckChance", 10, new ConfigDescription("Chance in percent that a disguised mimic waits at the truck when everything is collected. Decided once for each mimic in a level. The host's setting counts.", new AcceptableValueRange<int>(0, 100)));
            Health = Config.Bind("Mimic", "Health", 350, new ConfigDescription("Health of the mimic. The host's setting counts.", new AcceptableValueRange<int>(50, 2000)));
            OnlyForm = Config.Bind("Mimic", "OnlyForm", "random", "random: every mimic becomes one of its monsters by chance. Or the name of one file in the 'forms' folder, such as harrow. The host's setting counts.");
            TransformAfter = Config.Bind("Mimic", "TransformAfter", 20f, new ConfigDescription("Seconds without a break the mimic stays next to players before it begins to transform. Its voice breaks up for some seconds first. The host's setting counts.", new AcceptableValueRange<float>(5f, 300f)));
            TalkMin = Config.Bind("Mimic", "TalkIntervalMin", 6f, new ConfigDescription("Shortest pause between lines, in seconds.", new AcceptableValueRange<float>(2f, 120f)));
            TalkMax = Config.Bind("Mimic", "TalkIntervalMax", 16f, new ConfigDescription("Longest pause between lines, in seconds.", new AcceptableValueRange<float>(2f, 180f)));
            VoiceVolume = Config.Bind("Mimic", "VoiceVolume", 1f, new ConfigDescription("Loudness of the copied voice.", new AcceptableValueRange<float>(0f, 2f)));
            Language = Config.Bind("Voice", "Language", "auto", "auto: the mimic answers in the language each player speaks. Or the name of one file in the 'lines' folder (tr, en). The host's setting counts.");
            LinesPerPlayer = Config.Bind("Voice", "LinesPerPlayer", 120, new ConfigDescription("How many lines the host prepares in each player's voice, for each language spoken in the room.", new AcceptableValueRange<int>(5, 200)));
            CpuThreads = Config.Bind("Voice", "CpuThreads", 4, new ConfigDescription("CPU threads for the voice model on the host.", new AcceptableValueRange<int>(1, 16)));
            UseGpu = Config.Bind("Voice", "UseGpu", true, "Use the host's NVIDIA graphics card for the voice model when it has at least 1.4 GB of free memory. It makes lines about twice as fast.");
            DownloadModels = Config.Bind("Voice", "DownloadModels", true, "The first time you host, download the speech models (2 GB, data files only) from huggingface.co into %LOCALAPPDATA%\\EchoMimic. Without them the mimic only repeats real phrases.");
            VoicePython = Config.Bind("Voice", "PythonPath", "", "python.exe of the voice environment. Empty: the one that comes with the mod.");
            VoiceModels = Config.Bind("Voice", "ModelPath", "", "Folder of the voice model. Empty: the downloaded one.");

            var harmony = new Harmony(Guid);
            harmony.PatchAll(typeof(VoiceCapture.MicPatch));
            harmony.PatchAll(typeof(WorldEvents));
            MimicEnemy.FindForms();
            if (MimicEnemy.Forms.Length == 0) Log.LogError("The 'forms' folder next to the mod is missing. EchoMimic adds no enemy.");
            else { harmony.PatchAll(typeof(EnemyBuilder)); harmony.PatchAll(typeof(Blows)); harmony.PatchAll(typeof(Orbs)); }

            var host = new GameObject("EchoMimic") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<VoiceNet>();
            host.AddComponent<VoiceCapture>();
            host.AddComponent<VoiceEngine>();
            host.AddComponent<ModelDownload>();
            host.AddComponent<Notice>();
            Log.LogInfo("EchoMimic is ready.");
            Mac.Check(Folder, VoiceEngine.Python, Log.LogInfo, Log.LogWarning);
        }
    }
}
