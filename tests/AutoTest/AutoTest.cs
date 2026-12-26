using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace EchoMimic.AutoTest
{
    /// <summary>
    /// Developer tool, never shipped. Starts a singleplayer level in a test copy of the game, spawns the
    /// mimic next to the player, lets the player "say" recordings (ECHO_TEST_WAV, 16-bit mono wavs separated by ;) and writes
    /// what happens to the log. Saving is switched off, so real save files are not touched.
    /// </summary>
    [BepInPlugin("EchoMimic.AutoTest", "EchoMimic.AutoTest", "0.1.0")]
    [BepInDependency("asilfurkan.EchoMimic")]
    public partial class AutoTest : BaseUnityPlugin
    {
        private static string _shots;

        private void Awake()
        {
            var harmony = new Harmony("EchoMimic.AutoTest");
            var skip = new HarmonyMethod(typeof(AutoTest), nameof(Skip));
            foreach (var name in new[] { "SaveFileCreate", "SaveFileSave", "SaveGame", "SaveFileDelete" })
                harmony.Patch(AccessTools.Method(typeof(StatsManager), name), prefix: skip);
            harmony.Patch(AccessTools.Method(typeof(MetaManager), "Save"), prefix: skip);
            harmony.Patch(AccessTools.Method(typeof(GraphicsManager), "UpdateWindowMode"), prefix: new HarmonyMethod(typeof(AutoTest), nameof(SmallWindow)));
            harmony.Patch(AccessTools.Method(typeof(HurtCollider), "EnemyHurt"), prefix: new HarmonyMethod(typeof(AutoTest), nameof(Hits)));
            harmony.Patch(AccessTools.Method(typeof(EnemyHealth), "Hurt"), prefix: new HarmonyMethod(typeof(AutoTest), nameof(Hurts)));
            _shots = Environment.GetEnvironmentVariable("ECHO_TEST_SHOTS");
            var host = new GameObject("AutoTest") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<Runner>().Log = Logger;
        }

        private static bool Skip() => false;

        private static string _hitBy = "";
        private static void Hits(HurtCollider __instance, Enemy _enemy) => _hitBy = !__instance.enemyHost ? "nobody's " + __instance.name : __instance.enemyHost == _enemy ? "itself" : "another " + __instance.enemyHost.EnemyParent.enemyName;

        private static void Hurts(EnemyHealth __instance, int _damage)
        {
            if (__instance.GetComponent("Mimic")) Debug.Log($"TEST hurt {_damage} of {__instance.healthCurrent} at {__instance.transform.position}, body {__instance.GetComponent<Enemy>().Rigidbody.transform.position}, last blow of {_hitBy}, by " +
                string.Join(" < ", new System.Diagnostics.StackTrace().GetFrames().Skip(2).Take(4).Select(f => f.GetMethod().DeclaringType?.Name + "." + f.GetMethod().Name)));
        }

        /// <summary>Tests run in a small window. The saved setting of the player is not read and not changed.</summary>
        private static bool SmallWindow(GraphicsManager __instance)
        {
            AccessTools.Field(typeof(GraphicsManager), "windowMode").SetValue(__instance, FullScreenMode.Windowed);
            AccessTools.Field(typeof(GraphicsManager), "windowFullscreen").SetValue(__instance, false);
            AccessTools.Field(typeof(GraphicsManager), "fullscreenCheckTimer").SetValue(__instance, 3f);
            Screen.SetResolution(960, 540, FullScreenMode.Windowed);
            return false;
        }

        private partial class Runner : MonoBehaviour
        {
            internal BepInEx.Logging.ManualLogSource Log;
            private void Start() { StartCoroutine(Run()); StartCoroutine(Guard()); }

            private readonly List<float> _times = new List<float>(); private float _sum;
            /// <summary>How evenly the game runs while the voice models work.</summary>
            private void Update()
            {
                if (!LevelGenerator.Instance || !LevelGenerator.Instance.Generated) { _times.Clear(); _sum = 0f; return; }
                _times.Add(Time.unscaledDeltaTime * 1000f);
                if ((_sum += Time.unscaledDeltaTime) < 20f) return; _sum = 0f;
                _times.Sort();
                Log.LogInfo($"TEST frames {_times.Count / 20f:0} per second, middle {_times[_times.Count / 2]:0.0} ms, slowest 1 % {_times[_times.Count * 99 / 100]:0.0}, worst {_times.Last():0}, over 50 ms: {_times.Count(t => t > 50f)}");
                _times.Clear();
            }

            /// <summary>Closes a test game that hangs on the loading screen.</summary>
            private IEnumerator Guard()
            {
                float since = Time.realtimeSinceStartup;
                while (true)
                {
                    yield return new WaitForSecondsRealtime(5f);
                    if (LevelGenerator.Instance && LevelGenerator.Instance.Generated) since = Time.realtimeSinceStartup;
                    if (Time.realtimeSinceStartup - since < 120f) continue;
                    Log.LogError("TEST FAIL stuck in loading");
                    Application.Quit();
                }
            }

            private IEnumerator Run()
            {
                while (!RunManager.instance || RunManager.instance.levelCurrent != RunManager.instance.levelMainMenu) yield return null;
                AudioListener.volume = 0f;
                yield return new WaitForSecondsRealtime(4f);
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "9") { Dump(); Application.Quit(); yield break; }
                Log.LogInfo("TEST main menu reached, starting a level");
                var asked = AccessTools.Field(AccessTools.TypeByName("EchoMimic.Plugin"), "NoticeAnswered").GetValue(null);
                if (!(bool)asked.GetType().GetProperty("Value").GetValue(asked))
                {
                    float wait = Time.realtimeSinceStartup + 20f;
                    while (!MenuPageTwoOptions.instance && Time.realtimeSinceStartup < wait) yield return null;
                    Log.LogInfo("TEST question in the menu: " + (bool)MenuPageTwoOptions.instance);
                    Screen.SetResolution(960, 540, false);
                    yield return new WaitForSecondsRealtime(5f);
                    if (MenuPageTwoOptions.instance)
                        foreach (var text in MenuPageTwoOptions.instance.GetComponentsInChildren<TMPro.TMP_Text>())
                        {
                            text.font.HasCharacters(text.text.Replace("\n", ""), out uint[] missing, true, true);
                            text.ForceMeshUpdate();
                            Log.LogInfo($"TEST text \"{text.text.Replace("\n", "|")}\" missing letters: {(missing == null || missing.Length == 0 ? "none" : new string(missing.Select(u => (char)u).ToArray()))}, needs {text.preferredHeight:0} of {text.rectTransform.rect.height:0}, overflows {text.isTextOverflowing}, lines {text.textInfo.lineCount}");
                        }
                    // The Turkish question in its place, on any PC.
                    if (Environment.GetEnvironmentVariable("ECHO_TEST_LANG") == "tr" && MenuPageTwoOptions.instance)
                    {
                        var shown = MenuPageTwoOptions.instance.bodyTextMesh;
                        shown.text = (string)AccessTools.Field(AccessTools.TypeByName("EchoMimic.Notice"), "TextTr").GetValue(null);
                        shown.font.HasCharacters("ışğçöüİŞĞÇÖÜ" + shown.text.Replace("\n", ""), out uint[] none, true, true);
                        shown.ForceMeshUpdate();
                        Log.LogInfo($"TEST Turkish question, missing letters: {(none == null || none.Length == 0 ? "none" : new string(none.Select(u => (char)u).ToArray()))}, lines {shown.textInfo.lineCount}, needs {shown.preferredHeight:0}");
                    }
                    yield return new WaitForEndOfFrame();
                    var picture = ScreenCapture.CaptureScreenshotAsTexture();
                    Log.LogInfo($"TEST screen {picture.width}x{picture.height}");
                    if (Environment.GetEnvironmentVariable("ECHO_TEST_SHOTS") is string where && picture.width > 100) File.WriteAllBytes(Path.Combine(where, "question.png"), picture.EncodeToPNG());
                    yield return new WaitForSecondsRealtime(5f);
                    if (MenuPageTwoOptions.instance) MenuPageTwoOptions.instance.ButtonEventOption1();
                    yield return new WaitForSecondsRealtime(2f);
                    Log.LogInfo("TEST answered: " + asked.GetType().GetProperty("Value").GetValue(asked));
                }
                var menu = LevelGenerator.Instance; // its level counts as finished, so it must not be taken for the new one
                string wanted = Environment.GetEnvironmentVariable("ECHO_TEST_LEVEL");
                if (!string.IsNullOrEmpty(wanted)) RunManager.instance.levels.RemoveAll(l => !l.name.Contains(wanted));
                RunManager.instance.ResetProgress();
                RunManager.instance.ChangeLevel(true, false, RunManager.ChangeLevelType.RunLevel);
                while (!SemiFunc.RunIsLevel() || !LevelGenerator.Instance || LevelGenerator.Instance == menu || !LevelGenerator.Instance.Generated || !PlayerAvatar.instance) yield return null;
                yield return new WaitForSecondsRealtime(4f);
                var player = PlayerAvatar.instance;
                player.playerHealth.godMode = true;
                StartCoroutine(WatchPlayer());
                Log.LogInfo($"TEST level {RunManager.instance.levelCurrent.name}, player '{player.playerName}' id set: {!string.IsNullOrEmpty(player.steamID)}");

                string wav = Environment.GetEnvironmentVariable("ECHO_TEST_WAV");
                Sentences();
                if (!string.IsNullOrEmpty(wav)) StartCoroutine(Talk(player, wav.Split(';')));

                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "12") { yield return Models(player); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "6") { yield return Stress(player); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "5") { yield return Play(player); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_NEAR") == "1")
                {
                    // As in a real match: the players have been talking for a while when the mimic turns up.
                    var net = AccessTools.TypeByName("EchoMimic.VoiceNet");
                    var clips = (System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, AudioClip>>)
                        AccessTools.Field(net, "Clips").GetValue(AccessTools.Field(net, "Instance").GetValue(null));
                    while (!clips.TryGetValue(player.steamID, out var made) || made.Count < 6) yield return new WaitForSecondsRealtime(1f);
                }

                var setup = REPOLib.Modules.Enemies.AllEnemies.First(e => e.name.Contains("EchoMimic"));
                var point = SemiFunc.LevelPointGet(player.transform.position, 3f, 15f);
                var at = point ? point.transform.position : player.transform.position + player.transform.forward * 4f;
                // Only at a point of the level: elsewhere there may be no floor.
                LevelPoint start = null;
                while (!(start = SemiFunc.LevelPointGet(player.transform.position, 4f, 14f) ?? NearestPoint(player))) yield return new WaitForSecondsRealtime(0.5f);
                var parent = REPOLib.Modules.Enemies.SpawnEnemy(setup, start.transform.position, Quaternion.identity).First();
                Log.LogInfo("TEST spawned " + setup.name);
                yield return new WaitForSecondsRealtime(1f);
                var type = AccessTools.TypeByName("EchoMimic.Mimic");
                var mimic = parent.GetComponentInChildren(type, true);
                if (!mimic) { Log.LogError("TEST FAIL no Mimic on the enemy"); Application.Quit(); yield break; }
                var look = Traverse.Create(mimic);
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "4") { yield return Wire(player, mimic, type); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") is string scenes && (scenes == "2" || scenes == "3")) { yield return Voices(player, mimic, type); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "10") { yield return Film(player, mimic); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "15") { yield return Trailer(player, parent, setup); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "16") { yield return Rounds(player, parent); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "14") { yield return Dodge(player, parent, setup); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "13") { yield return Monsters(player, parent, setup); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "8") { yield return Clock(player, mimic); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "7") { yield return Hiding(player, mimic); Application.Quit(); yield break; }
                if (Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "1") { yield return Act(player, mimic, type); Application.Quit(); yield break; }
                float seconds = float.Parse(Environment.GetEnvironmentVariable("ECHO_TEST_SECONDS") ?? "45");
                int shot = 0;
                for (float t = 0; t < seconds; t += 1f)
                {
                    var voice = look.Field("_copy").GetValue() == null ? null : look.Field("_copy").Field("_voice").GetValue<AudioSource>();
                    var body = look.Field("_copy").GetValue() == null ? null : look.Field("_copy").Field("_body").GetValue<GameObject>();
                    Log.LogInfo($"TEST t={t} state={look.Field("_body").Property("Now").GetValue()} disguised={look.Property("Disguised").GetValue()} " +
                                $"body={(body ? body.activeInHierarchy + " renderers " + body.GetComponentsInChildren<Renderer>().Count(r => r.enabled) : "none")} speaking={(voice && voice.isPlaying ? voice.clip.name : "-")}");
                    if (t == Mathf.Floor(seconds * 0.88f))
                    {
                        look.Field("_body").Method("SetTarget", player).GetValue();
                        look.Field("_body").Method("BeginReveal").GetValue();
                        Log.LogInfo("TEST asked for the transformation");
                    }
                    // Stay close, so the mimic has somebody to answer.
                    if (Environment.GetEnvironmentVariable("ECHO_TEST_NEAR") == "1" && Vector3.Distance(player.transform.position, mimic.transform.position) > 5f)
                    {
                        var self = PlayerController.instance.rb;
                        self.position = PlayerController.instance.transform.position = mimic.transform.position + mimic.transform.forward * 2.5f + Vector3.up * 0.3f;
                    }
                    if (!string.IsNullOrEmpty(_shots) && t % 4 == 0) Shoot(mimic.transform, Path.Combine(_shots, $"shot{shot++:00}.png"));
                    yield return new WaitForSecondsRealtime(1f);
                }
                Log.LogInfo("TEST done");
                Application.Quit();
            }

            /// <summary>Every monster in the real mod: change, attacks, stun, death, and what a frame costs.</summary>
            private static void FakeLines(string who)
            {
                var net = AccessTools.TypeByName("EchoMimic.VoiceNet");
                var clips = (System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, AudioClip>>)AccessTools.Field(net, "Clips").GetValue(AccessTools.Field(net, "Instance").GetValue(null));
                var mine = clips[who] = new System.Collections.Generic.Dictionary<string, AudioClip>();
                foreach (var name in new[] { "tr", "en" })
                    foreach (var line in Traverse.Create(AccessTools.Method(AccessTools.TypeByName("EchoMimic.LineBook"), "Load").Invoke(null, new object[] { name })).Field("Lines").GetValue<IEnumerable>())
                    {
                        var id = Traverse.Create(line).Field("Id").GetValue<string>();
                        mine[id] = AudioClip.Create("EchoMimic " + id, 36000, 1, 24000, false);
                    }
            }

            private IEnumerator Monsters(PlayerAvatar player, EnemyParent parent, EnemySetup setup)
            {
                FakeLines(player.steamID);
                var kind = AccessTools.TypeByName("EchoMimic.MimicEnemy");
                var only = (BepInEx.Configuration.ConfigEntry<string>)AccessTools.Field(AccessTools.TypeByName("EchoMimic.Plugin"), "OnlyForm").GetValue(null);
                string shots = Environment.GetEnvironmentVariable("ECHO_TEST_SHOTS") ?? "";
                foreach (var name in ((string[])AccessTools.Property(kind, "Forms").GetValue(null)).Where(f => string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ECHO_TEST_FORMS")) || Environment.GetEnvironmentVariable("ECHO_TEST_FORMS").Contains(f)))
                {
                    if (parent) { parent.GetComponentInChildren<Enemy>(true).EnemyParent.Despawn(); Destroy(parent.gameObject); }
                    yield return new WaitForSecondsRealtime(1f);
                    only.Value = name;
                    LevelPoint start = null;
                    while (!(start = SemiFunc.LevelPointGet(player.transform.position, 4f, 14f) ?? NearestPoint(player))) yield return null;
                    parent = REPOLib.Modules.Enemies.SpawnEnemy(setup, start.transform.position, Quaternion.identity).First();
                    yield return new WaitUntil(() => parent.Spawned); // the game hides a new enemy for up to five seconds
                    yield return new WaitForSecondsRealtime(1f);
                    // Without a free place the game takes it away again and tries later.
                    for (float since = Time.time; Time.time < since + 2f;) { if (!parent.Spawned || parent.GetComponentInChildren<Enemy>(true).CurrentState == EnemyState.Despawn) since = Time.time; yield return null; }
                    // The level has a mimic and other enemies of its own, and they hit each other.
                    foreach (var other in EnemyDirector.instance.enemiesSpawned) if (other && other != parent && other.Spawned) other.Despawn();
                    var body = parent.GetComponentInChildren(kind, true);
                    var enemy = parent.GetComponentInChildren<Enemy>(true);
                    var t = Traverse.Create(body);
                    Func<string> now = () => t.Property("Now").GetValue().ToString();
                    Action put = () =>
                    {
                        // A free place in front of it, with floor.
                        for (int a = 0; a < 12; a++)
                        {
                            var way = Quaternion.Euler(0f, a * 30f, 0f) * body.transform.forward;
                            var from = body.transform.position + Vector3.up;
                            if (Physics.SphereCast(from, 0.3f, way, out _, 3.8f, LayerMask.GetMask("Default", "PhysGrabObject")) || !Physics.Raycast(from + way * 3.4f, Vector3.down, 2f, LayerMask.GetMask("Default"))) continue;
                            PlayerController.instance.rb.position = PlayerController.instance.transform.position = body.transform.position + way * 3.4f + Vector3.up * 0.1f;
                            return;
                        }
                    };
                    int frames = 0, attacks = 0, damage = 0, hits = 0;
                    float spent = 0f, worst = 0f;
                    Action count = () =>
                    {
                        frames++; spent += Time.unscaledDeltaTime; worst = Mathf.Max(worst, Time.unscaledDeltaTime);
                        if (player.playerHealth.health < 100) { hits++; damage += 100 - player.playerHealth.health; player.playerHealth.health = 100; }
                        CameraAim.Instance.AimTargetSet(body.transform.position + Vector3.up * 1.2f, 0.1f, 20f, gameObject, 150);
                    };
                    Func<string> cost = () => { var text = $"{spent / Mathf.Max(1, frames) * 1000f:0.0} ms per frame, worst {worst * 1000f:0}"; frames = 0; spent = worst = 0f; return text; };
                    Action<string> shot = part => { if (shots != "") ShootFrom(body.transform.position + (Quaternion.Euler(0f, -35f, 0f) * body.transform.forward) * 2.6f + Vector3.up * 1.7f, body.transform.position + Vector3.up * 0.9f, Path.Combine(shots, $"m_{name}_{part}.png")); };
                    put();
                    float at = Time.time;
                    while (Time.time < at + 3f) { count(); yield return null; }
                    string calm = cost();
                    player.playerHealth.godMode = false;
                    t.Method("SetTarget", player).GetValue();
                    t.Method("BeginReveal").GetValue();
                    at = Time.time;
                    bool half = false, open = false;
                    while (now() == "Reveal" && Time.time < at + 30f)
                    {
                        count();
                        if (!half && Time.time > at + 3f) { half = true; shot("reveal"); }
                        yield return null;
                    }
                    float took = Time.time - at;
                    string change = cost(), was = now();
                    at = Time.time;
                    float again = 0f;
                    while (attacks < 3 && Time.time < at + 40f)
                    {
                        count();
                        if (was != "Attack" && now() == "Attack") { attacks++; again = Time.time + 0.9f; open = false; }
                        if (!open && now() == "Attack" && Time.time > again) { open = true; shot("attack" + attacks); }
                        was = now();
                        if (now() == "Hunt" && Time.time - again > 9f) { put(); again = Time.time; }
                        yield return null;
                    }
                    at = Time.time;
                    while (now() == "Attack" && Time.time < at + 8f) { count(); yield return null; }
                    string fight = cost();
                    // Nobody in sight for a while: it should call for help.
                    var away = SemiFunc.LevelPointsGetAll().OrderByDescending(p => Vector3.Distance(p.transform.position, body.transform.position)).First().transform.position;
                    player.playerHealth.godMode = true;
                    PlayerController.instance.rb.position = PlayerController.instance.transform.position = away + Vector3.up * 0.1f;
                    Log.LogInfo($"TEST {name}: the player is gone, {Vector3.Distance(away, body.transform.position):0} m away");
                    yield return new WaitForSecondsRealtime(25f);
                    shot("alone");
                    put();
                    yield return null;
                    player.playerHealth.godMode = true;
                    enemy.StateStunned.Set(3f);
                    yield return new WaitForSecondsRealtime(1f);
                    bool stunned = now() == "Stunned";
                    shot("stun");
                    at = Time.time;
                    while (now() == "Stunned" && Time.time < at + 10f) yield return null;
                    string after = now();
                    enemy.Health.Hurt(100, Vector3.forward);
                    yield return new WaitForSecondsRealtime(0.5f);
                    bool lives = now() != "Dead";
                    enemy.Health.Hurt(400, Vector3.forward);
                    at = Time.time;
                    while (now() != "Dead" && Time.time < at + 5f) yield return null;
                    bool dead = now() == "Dead";
                    yield return new WaitForSecondsRealtime(0.8f);
                    shot("death");
                    yield return new WaitForSecondsRealtime(6f);
                    bool gone = !parent.EnableObject.activeSelf;
                    bool fine = took < 29f && attacks > 0 && hits > 0 && stunned && after != "Stunned" && lives && dead && gone;
                    Log.LogInfo($"TEST {(fine ? "ok  " : "FAIL")} {name}: change {took:0.0} s, {attacks} attacks, {hits} hits, {damage} damage, stunned {stunned} then {after}, survives 100 {lives}, dead {dead}, gone {gone}");
                    Log.LogInfo($"TEST frames {name}: calm {calm} | change {change} | fight {fight}");
                }
                only.Value = "random";
                Log.LogInfo("TEST done");
            }

            /// <summary>How often each monster hits somebody who stands, walks around it, runs around it or runs away.</summary>
            private IEnumerator Dodge(PlayerAvatar player, EnemyParent parent, EnemySetup setup)
            {
                var kind = AccessTools.TypeByName("EchoMimic.MimicEnemy");
                var only = (BepInEx.Configuration.ConfigEntry<string>)AccessTools.Field(AccessTools.TypeByName("EchoMimic.Plugin"), "OnlyForm").GetValue(null);
                var control = PlayerController.instance;
                float walk = control.MoveSpeed, run = control.SprintSpeed;
                float react = float.TryParse(Environment.GetEnvironmentVariable("ECHO_TEST_REACT"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : 0.6f; // seconds from the start of the attack to the first step
                { var follows = Traverse.Create(parent.GetComponentInChildren<EnemyRigidbody>(true)); Log.LogInfo($"TEST body follows with {follows.Field("positionSpeedIdle").GetValue()} to {follows.Field("positionSpeedChase").GetValue()} m/s, warp {follows.Field("distanceWarpChase").GetValue()} m"); }
                Log.LogInfo($"TEST player speeds: walk {walk:0.0}, run {run:0.0} m/s");
                int walls = LayerMask.GetMask("Default", "PhysGrabObject", "PhysGrabObjectHinge", "PhysGrabObjectCart", "StaticGrabObject");
                // The most open place of the level.
                Func<Vector3, float> open = p => Enumerable.Range(0, 24).Min(a => Physics.SphereCast(p + Vector3.up * 0.9f, 0.3f, Quaternion.Euler(0f, a * 15f, 0f) * Vector3.forward, out var h, 8f, walls) ? h.distance : 8f);
                var place = SemiFunc.LevelPointsGetAll().OrderByDescending(p => Mathf.Min(open(p.transform.position), 4f)).First().transform.position;
                float room = open(place), far = 0f, wayOut = 0f;
                for (int a = 0; a < 360; a += 10)
                {
                    float free = Physics.SphereCast(place + Vector3.up * 0.9f, 0.4f, Quaternion.Euler(0f, a, 0f) * Vector3.forward, out var end, 20f, walls) ? end.distance : 20f;
                    // only as far as there is floor
                    for (float d = 1f; d < free; d += 0.5f) if (!Physics.Raycast(place + Quaternion.Euler(0f, a, 0f) * Vector3.forward * d + Vector3.up, Vector3.down, 1.6f, walls)) free = d - 0.5f;
                    if (free > far) { far = free; wayOut = a; }
                }
                Log.LogInfo($"TEST open place with {room:0.0} m around it, {far:0.0} m free in one direction");
                string chosen = Environment.GetEnvironmentVariable("ECHO_TEST_FORMS");
                foreach (var name in ((string[])AccessTools.Property(kind, "Forms").GetValue(null)).Where(f => string.IsNullOrEmpty(chosen) || chosen.Contains(f)))
                {
                    if (parent) { parent.GetComponentInChildren<Enemy>(true).EnemyParent.Despawn(); Destroy(parent.gameObject); }
                    yield return new WaitForSecondsRealtime(1f);
                    only.Value = name;
                    float reach = Mathf.Min(name == "harrow" ? 5f : name == "stilts" ? 2.6f : name == "snapjaw" ? 2.4f : 2f, room - 0.5f);
                    if (float.TryParse(Environment.GetEnvironmentVariable("ECHO_TEST_GAP"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var wide)) reach = wide;
                    float angle = reach > room ? wayOut : 0f, away = reach;
                    var middle = place;
                    Action put = () =>
                    {
                        var to = middle + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * away + Vector3.up * 0.05f;
                        control.rb.position = control.transform.position = to;
                        control.rb.velocity = Vector3.zero;
                    };
                    put();
                    parent = REPOLib.Modules.Enemies.SpawnEnemy(setup, place, Quaternion.identity).First();
                    // The game hides a new enemy for up to five seconds, and takes it away again when it finds no free place.
                    float limit = Time.realtimeSinceStartup + 90f;
                    for (float since = Time.time; Time.time < since + 2f && Time.realtimeSinceStartup < limit;) { put(); if (!parent.Spawned || parent.GetComponentInChildren<Enemy>(true).CurrentState == EnemyState.Despawn) since = Time.time; yield return null; }
                    foreach (var other in EnemyDirector.instance.enemiesSpawned) if (other && other != parent && other.Spawned) other.Despawn();
                    var body = parent.GetComponentInChildren(kind, true);
                    var t = Traverse.Create(body);
                    Func<string> now = () => t.Property("Now").GetValue().ToString();
                    player.playerHealth.godMode = true;
                    t.Method("SetTarget", player).GetValue();
                    t.Method("BeginReveal").GetValue();
                    limit = Time.realtimeSinceStartup + 40f;
                    while ((now() == "Reveal" || now() == "Calm") && Time.realtimeSinceStartup < limit) { put(); yield return null; }
                    if (now() != "Hunt" && now() != "Attack") { Log.LogError($"TEST FAIL {name}: not there for the dodge test, {now()}, spawned {parent.Spawned}"); continue; }
                    var enter = AccessTools.Method(kind, "Enter");
                    var attack = Enum.Parse(AccessTools.Inner(kind, "State"), "Attack");
                    foreach (var way in new[] { "stands", "walks around", "runs around", "walks away", "runs away" }.Where(w => string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ECHO_TEST_WAYS")) || Environment.GetEnvironmentVariable("ECHO_TEST_WAYS").Split(',').Contains(w)))
                    {
                        int hit = 0, tries = 4, damage = 0;
                        string turns = "";
                        for (int n = 0; n < tries; n++)
                        {
                            float side = n % 2 == 0 ? 1f : -1f, at = Time.time;
                            away = reach;
                            while (Time.time < at + 1.5f || now() != "Hunt" && Time.time < at + 10f)
                            {
                                t.Field("_attackAt").SetValue(Time.time + 100f);
                                t.Field("_lastSeen").SetValue(Time.time);
                                // The monster comes back to the middle by itself while the player circles there; the way out starts there too.
                                if (reach <= room) { middle = place; if (way.EndsWith("away")) angle = wayOut; }
                                if (way == "walks around") angle += side * walk / reach * Mathf.Rad2Deg * Time.deltaTime;
                                if (player.tumble && player.tumble.isTumbling) player.tumble.TumbleRequest(false, false);
                                put();
                                yield return null;
                            }
                            // From the middle, looking at the player, with the whole distance between them.
                            if (reach <= room) parent.GetComponentInChildren<Enemy>(true).NavMeshAgent.Warp(place);
                            else
                            {
                                // Far away: from where the monster really is, in the direction with the most room.
                                middle = body.transform.position;
                                float most = 0f;
                                for (int a = 0; a < 360; a += 10)
                                {
                                    var out1 = Quaternion.Euler(0f, a, 0f) * Vector3.forward;
                                    float free = Physics.SphereCast(middle + Vector3.up * 0.9f, 0.4f, out1, out var end, 12f, walls) ? end.distance : 12f;
                                    for (float d = 1f; d < free; d += 0.5f) if (!Physics.Raycast(middle + out1 * d + Vector3.up, Vector3.down, 1.6f, walls)) free = d - 0.5f;
                                    if (free > most) { most = free; angle = a; }
                                }
                                far = most;
                                if (most < reach) Log.LogWarning($"TEST only {most:0.0} m of room");
                            }
                            for (float w = Time.time + 0.8f; Time.time < w;)
                            {
                                if (way == "walks around") angle += side * walk / reach * Mathf.Rad2Deg * Time.deltaTime;
                                put();
                                yield return null;
                            }
                            float gap = Vector3.Distance(body.transform.position, player.transform.position);
                            player.playerHealth.health = 100;
                            player.playerHealth.godMode = false;
                            enter.Invoke(body, new[] { attack });
                            at = Time.time;
                            int taken = 0;
                            float off = 0f, near = 0f;
                            while (now() == "Attack" && Time.time < at + 6f)
                            {
                                float gone = Time.time - at;
                                if (way == "walks around") angle += side * walk / reach * Mathf.Rad2Deg * Time.deltaTime;
                                if (way == "runs around" && gone > 0.6f) angle += side * run / reach * Mathf.Rad2Deg * Time.deltaTime;
                                if (way == "walks away" && gone > 0.6f) away = Mathf.Min(away + walk * Time.deltaTime, far - 0.4f);
                                if (way == "runs away" && gone > react) away = Mathf.Min(away + run * Time.deltaTime, far - 0.4f);
                                put();
                                if (Environment.GetEnvironmentVariable("ECHO_TEST_TRACE") != null && (int)(gone * 5f) != (int)((gone - Time.deltaTime) * 5f))
                                    Log.LogInfo($"TEST trace {gone:0.0}: body {body.transform.position} agent {parent.GetComponentInChildren<Enemy>(true).NavMeshAgent.transform.position} player {player.transform.position} control {control.transform.position} tumbling {player.isTumbling} faces {body.transform.eulerAngles.y:0} wanted {angle:0}");
                                if (gone < 1f) near = Vector3.Distance(body.transform.position, player.transform.position);
                                if (gone > 1f && gone < 1.7f) off = Mathf.Max(off, Mathf.Abs(Mathf.DeltaAngle(angle, body.transform.eulerAngles.y)));
                                if (player.playerHealth.health < 100) { taken += 100 - player.playerHealth.health; player.playerHealth.health = 100; }
                                yield return null;
                            }
                            player.playerHealth.godMode = true;
                            if (taken > 0) hit++;
                            damage += taken;
                            turns += $" {off:0} ({gap:0.0} to {near:0.0} m)";
                        }
                        Log.LogInfo($"TEST dodge {name}: {way} at {reach:0.0} m: hit {hit} of {tries}, {damage / tries} damage per attack, worst angle{turns}");
                    }
                }
                only.Value = "random";
                Log.LogInfo("TEST done");
            }

            /// <summary>The host's way to spawn an enemy in an online room.</summary>
            private void Online(PlayerAvatar player)
            {
                try
                {
                    var setup = (EnemySetup)AccessTools.Property(AccessTools.TypeByName("EchoMimic.EnemyBuilder"), "Setup").GetValue(null);
                    string path = setup.spawnObjects[0].ResourcePath;
                    var body = Photon.Pun.PhotonNetwork.InstantiateRoomObject(path, player.transform.position + player.transform.forward * 3f, Quaternion.identity, 0);
                    var views = body.GetComponentsInChildren<Photon.Pun.PhotonView>(true);
                    Log.LogInfo($"TEST {(body && body.GetComponentInChildren(AccessTools.TypeByName("EchoMimic.Mimic"), true) && views.All(v => v.ViewID != 0) ? "ok  " : "FAIL")} online spawn of '{path}', network ids {string.Join(",", views.Select(v => v.ViewID))}, active {body.activeInHierarchy}");
                    Photon.Pun.PhotonNetwork.Destroy(body);
                }
                catch (Exception e) { Log.LogError("TEST FAIL online spawn: " + e); }
            }

            /// <summary>The models arrive while the game goes on, and the voice starts by itself afterwards.</summary>
            private IEnumerator Models(PlayerAvatar player)
            {
                Log.LogInfo("TEST enemies of this level: " + string.Join(", ", EnemyDirector.instance.enemiesSpawned.Where(e => e).Select(e => e.name + (e.GetComponentInChildren(AccessTools.TypeByName("EchoMimic.Mimic"), true) ? " (mimic)" : ""))));
                yield return Room(player);
                var engine = AccessTools.TypeByName("EchoMimic.VoiceEngine");
                var download = Resources.FindObjectsOfTypeAll(AccessTools.TypeByName("EchoMimic.ModelDownload")).FirstOrDefault();
                var net = AccessTools.TypeByName("EchoMimic.VoiceNet");
                var clips = (Dictionary<string, Dictionary<string, AudioClip>>)AccessTools.Field(net, "Clips").GetValue(AccessTools.Field(net, "Instance").GetValue(null));
                Log.LogInfo($"TEST in a room: {Photon.Pun.PhotonNetwork.InRoom}, needs models: {AccessTools.Property(engine, "NeedsModels").GetValue(null)}");
                AccessTools.Method(engine, "AddVoice").Invoke(AccessTools.Field(engine, "Instance").GetValue(null), new object[] { player.steamID, ReadWav(Environment.GetEnvironmentVariable("ECHO_TEST_VOICE")).Take(240000).ToArray() });
                float limit = Time.realtimeSinceStartup + 1100f, worst = 0f, next = 0f;
                while (Time.realtimeSinceStartup < limit && !(clips.TryGetValue(player.steamID, out var made) && made.Count > 0))
                {
                    worst = Mathf.Max(worst, Time.unscaledDeltaTime);
                    if (Time.realtimeSinceStartup > next)
                    {
                        next = Time.realtimeSinceStartup + 5f;
                        var d = Traverse.Create(download);
                        Log.LogInfo($"TEST download {d.Field("_have").GetValue<long>() / 1e6:0} of {d.Field("_total").GetValue<long>() / 1e6:0} MB, running {d.Field("_running").GetValue()}, {d.Field("_problem").GetValue() ?? "no problem"}, longest frame {worst * 1000:0} ms");
                        worst = 0f;
                    }
                    yield return null;
                }
                Log.LogInfo($"TEST {(clips.ContainsKey(player.steamID) ? "ok  " : "FAIL")} the voice speaks after the download");
                Online(player);
                Log.LogInfo("TEST done");
            }

            /// <summary>Sound packed for the network and unpacked again: size, time, and how well it matches at each shift.</summary>
            private void Packing()
            {
                string file = Environment.GetEnvironmentVariable("ECHO_TEST_VOICE");
                if (string.IsNullOrEmpty(file)) return;
                var pcm = ReadWav(file).Take(72000).ToArray();
                var audio = AccessTools.TypeByName("EchoMimic.Audio");
                foreach (int bits in new[] { 24000, 48000 })
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var packed = (byte[])AccessTools.Method(audio, "Pack").Invoke(null, new object[] { pcm, bits });
                    long pack = watch.ElapsedMilliseconds; watch.Restart();
                    var back = (short[])AccessTools.Method(audio, "Unpack").Invoke(null, new object[] { packed });
                    double best = 0; int shift = 0;
                    for (int s = -400; s <= 400; s++)
                    {
                        double ab = 0, aa = 0, bb = 0;
                        for (int i = 500; i < pcm.Length - 500; i += 3) { double a = pcm[i], b = back[i + s]; ab += a * b; aa += a * a; bb += b * b; }
                        double c = ab / Math.Sqrt(aa * bb + 1);
                        if (c > best) { best = c; shift = s; }
                    }
                    Log.LogInfo($"TEST packing {bits} bit/s: format {packed[0]}, {packed.Length} bytes for {pcm.Length / 24000f:0.0} s, {pack} + {watch.ElapsedMilliseconds} ms, same length {back.Length == pcm.Length}, match {best:0.000} at shift {shift}");
                }
            }

            private void Sentences()
            {
                Packing();
                var subject = AccessTools.Method(AccessTools.TypeByName("EchoMimic.Understanding"), "Subject");
                var cases = new[]
                {
                    "tr|jump|Tıplar mısın?", "tr|where|Meredesin?", "tr|crouch|Çömer çabuk.", "tr|wait|Beni bırakma.", "tr|monster|Kaç kaç kaç!", "tr|okay|Canın kaç?", "en|light|Turn off yor light.",
                    "tr|where|Neredesin?", "tr|where|nere desinsen", "tr|where|Ne rede sin?", "tr|come|Bura ya gel sene.", "tr|where|Şu an neredesin sen ya?", "tr|come|Buraya gel.", "tr|come|Hadi gidelim!", "tr|wait|Dur bir dakika.", "tr|wait|Beni bekle!",
                    "tr|real|Sen gerçek misin?", "tr|real|Sen ger çekmişsin.", "tr|real|Bu mimik olmasın?", "tr|who|Sen kimsin?", "tr|money|Ne kadar topladık?", "tr|money|Kaç para oldu?", "tr|monster|Kaç kaç kaç!",
                    "tr|monster|Canavar geliyor!", "tr|show|Bir şey buldun mu?", "tr|help|Yardım et!", "tr|carry|Şunu taşıyalım mı?", "tr|carry|ARABAYA KOY", "tr|okay|İyi misin?", "tr|okay|Naber?", "tr|thanks|Sağ ol.",
                    "tr|sorry|Pardon ya.", "tr|greet|Selam!", "tr|yesno|Haritaya baktın mı?", "tr|yesno|Bu güzel mi?", "tr|question|Niye öyle yaptın?", "tr|jump|Zıplasana.", "tr|crouch|EĞİL!", "tr|light|Işığını kapat.",
                    "tr|-|Burası çok karanlık.", "tr|-|Hava güzel bugün.", "tr|-|Kapıyı açtım.",
                    "en|where|Where are you?", "en|come|Come over here.", "en|wait|Wait for me!", "en|real|Are you real?", "en|who|Who are you?", "en|money|How much do we have?", "en|monster|Run, it's coming!",
                    "en|help|Help me!", "en|okay|Are you okay?", "en|yesno|Did you check the map?", "en|question|What was that noise?", "en|sorry|Oh, my bad.", "en|jump|Can you jump?", "en|-|This room is dark.", "en|-|I opened the door."
                };
                int wrong = 0;
                foreach (var one in cases)
                {
                    var part = one.Split('|');
                    var got = (string)subject.Invoke(null, new object[] { part[2], part[0] }) ?? "-";
                    if (got != part[1]) { wrong++; Log.LogWarning($"TEST sentence '{part[2]}' gives {got}, wanted {part[1]}"); }
                }
                Log.LogInfo($"TEST sentences {cases.Length - wrong}/{cases.Length} right");
            }

            private readonly System.Collections.Generic.List<PlayerAvatar> _standIns = new System.Collections.Generic.List<PlayerAvatar>();

            // A second player without a second PC: an inactive copy, good enough for distance and looks.
            private void StandIn(PlayerAvatar player, string name, Vector3 at, bool dead, int view)
            {
                var holder = new GameObject(name);
                holder.SetActive(false);
                var copy = Instantiate(player.gameObject, holder.transform).GetComponent<PlayerAvatar>();
                copy.transform.position = at;
                copy.playerName = name;
                copy.steamID = name;
                copy.isDisabled = dead;
                AccessTools.Field(typeof(Photon.Pun.PhotonView), "viewIdField").SetValue(copy.photonView, view);
                GameDirector.instance.PlayerList.Add(copy);
                _standIns.Add(copy);
                Log.LogInfo($"TEST stand-in {name} dead={dead}");
            }

            // ---- the network code without a second PC: messages go through Photon's serializer and come back as if from somebody else

            private static readonly System.Collections.Generic.List<KeyValuePair<object, Photon.Realtime.RaiseEventOptions>> Sent = new System.Collections.Generic.List<KeyValuePair<object, Photon.Realtime.RaiseEventOptions>>();
            private static bool _online;
            private static int _rulesSent; // the host repeats its settings every ten seconds, which would mix up the counts
            private static bool Catch(object __0, Photon.Realtime.RaiseEventOptions __1) { if (!_online) return true; if (__0 is object[] c && c.Length == 1 && c[0] is int) { _rulesSent++; return false; } Sent.Add(new KeyValuePair<object, Photon.Realtime.RaiseEventOptions>(__0, __1)); return false; }

            // Singleplayer has no Photon room. The offline one has a host and a player number, and the mod records only inside a room.
            private IEnumerator Room(PlayerAvatar player)
            {
                Photon.Pun.PhotonNetwork.OfflineMode = true;
                Photon.Pun.PhotonNetwork.CreateRoom("test");
                yield return new WaitForSecondsRealtime(2f);
                player.photonView.OwnerActorNr = Photon.Pun.PhotonNetwork.LocalPlayer.ActorNumber;
                Log.LogInfo($"TEST room={Photon.Pun.PhotonNetwork.CurrentRoom?.Name} me={Photon.Pun.PhotonNetwork.LocalPlayer.ActorNumber} master={Photon.Pun.PhotonNetwork.MasterClient?.ActorNumber} owner={player.photonView.OwnerActorNr}/{player.photonView.Owner?.ActorNumber}");
            }

            /// <summary>Feeds recordings to the game's own microphone class in real time, 20 ms at a time, with a little noise.</summary>
            private class Microphone
            {
                private readonly System.Collections.Concurrent.ConcurrentQueue<float[]> _say = new System.Collections.Concurrent.ConcurrentQueue<float[]>();
                internal volatile bool Busy;
                internal volatile bool Stop;

                internal void Start() => new System.Threading.Thread(Run) { IsBackground = true }.Start();

                internal void Say(string file) { Busy = true; _say.Enqueue(Read48k(file)); }

                private void Run()
                {
                    var processor = new PlayerVoiceChat.LocalVoicePlaybackProcessor(48000, 1, 960, null, false);
                    var random = new System.Random(1);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    float[] now = null;
                    int at = 0, after = 0;
                    for (long frame = 0; !Stop; frame++)
                    {
                        while (clock.ElapsedMilliseconds < frame * 20) System.Threading.Thread.Sleep(2);
                        if (now == null && _say.TryDequeue(out now)) at = 0;
                        var data = new float[960];
                        for (int i = 0; i < 960; i++) data[i] = (float)(random.NextDouble() - 0.5) * 0.004f + (now != null && at + i < now.Length ? now[at + i] * 0.7f : 0f);
                        if (now != null) { at += 960; after = 25; if (at >= now.Length) { now = null; Busy = !_say.IsEmpty; } }
                        else if (after > 0) after--;
                        processor.ProcessedFrame(data, now != null || after > 0); // the game closes the microphone half a second after the voice
                    }
                }

                private static float[] Read48k(string file)
                {
                    var bytes = File.ReadAllBytes(file);
                    int rate = BitConverter.ToInt32(bytes, 24), at = 12;
                    while (System.Text.Encoding.ASCII.GetString(bytes, at, 4) != "data") at += 8 + BitConverter.ToInt32(bytes, at + 4);
                    int count = Math.Min(BitConverter.ToInt32(bytes, at + 4), bytes.Length - at - 8) / 2;
                    var result = new float[(int)(count * 48000L / rate)];
                    for (int i = 0; i < result.Length; i++)
                    {
                        double p = (double)i * rate / 48000; int a = (int)p, b = Math.Min(a + 1, count - 1); float t = (float)(p - a);
                        result[i] = (BitConverter.ToInt16(bytes, at + 8 + a * 2) * (1 - t) + BitConverter.ToInt16(bytes, at + 8 + b * 2) * t) / 32768f;
                    }
                    return result;
                }
            }

            private static void Text(string text) => LogText("PLAY   heard as: " + text);
            private static Action<string> LogText;

            private Transform _goal;
            private float _keep = 3f;

            // Walks like a player, round walls and through doors, not faster than 4 metres per second.
            private IEnumerator Walk()
            {
                var path = new UnityEngine.AI.NavMeshPath();
                while (true)
                {
                    yield return new WaitForFixedUpdate();
                    var body = PlayerController.instance;
                    if (!_goal || !body || Vector3.Distance(body.transform.position, _goal.position) < _keep) continue;
                    if (!UnityEngine.AI.NavMesh.SamplePosition(body.transform.position, out var from, 3f, -1) || !UnityEngine.AI.NavMesh.SamplePosition(_goal.position, out var to, 3f, -1) ||
                        !UnityEngine.AI.NavMesh.CalculatePath(from.position, to.position, -1, path) || path.corners.Length < 2) continue;
                    var next = Vector3.MoveTowards(from.position, path.corners[1], 4f * Time.fixedDeltaTime) + Vector3.up * 0.1f;
                    body.rb.position = body.transform.position = next;
                    body.rb.velocity = Vector3.zero;
                }
            }

            /// <summary>One match from start to end with a fake microphone.</summary>
            private IEnumerator Play(PlayerAvatar player)
            {
                string language = Environment.GetEnvironmentVariable("ECHO_TEST_LANG"), folder = Environment.GetEnvironmentVariable("ECHO_TEST_MIC");
                yield return Room(player);
                var mimicType = AccessTools.TypeByName("EchoMimic.Mimic");
                var net = AccessTools.TypeByName("EchoMimic.VoiceNet");
                var clips = (Dictionary<string, Dictionary<string, AudioClip>>)AccessTools.Field(net, "Clips").GetValue(AccessTools.Field(net, "Instance").GetValue(null));
                var texts = new Dictionary<string, string>();
                foreach (var name in new[] { "tr", "en" })
                    foreach (var line in Traverse.Create(AccessTools.Method(AccessTools.TypeByName("EchoMimic.LineBook"), "Load").Invoke(null, new object[] { name })).Field("Lines").GetValue<IEnumerable>())
                        texts["EchoMimic " + Traverse.Create(line).Field("Id").GetValue<string>()] = Traverse.Create(line).Field("Text").GetValue<string>();
                var microphone = new Microphone();
                microphone.Start();
                float started = Time.realtimeSinceStartup;
                Action<string> note = text => Log.LogInfo($"PLAY {Time.realtimeSinceStartup - started:0.0} {text}");
                StartCoroutine(Walk());

                string reel = Environment.GetEnvironmentVariable("ECHO_TEST_FILM"); // a folder: pictures and sound of the questions, the change and the attack
                bool film = false;
                Recorder sound = null;
                Func<double> clock = () => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
                bool quick = Environment.GetEnvironmentVariable("ECHO_TEST_QUICK") == "1"; // only the second level
                LogText = text => Log.LogInfo(text); // only here: the mod itself never writes down what players say
                new Harmony("EchoMimic.PlayTest").Patch(AccessTools.Method(mimicType, "Understood"), prefix: new HarmonyMethod(AccessTools.Method(typeof(Runner), nameof(Text))));
                note("chapter 1: the team talks, no monster yet");
                for (int n = 0; n < 16 && !quick && !(clips.TryGetValue(player.steamID, out var early) && early.Count >= 3 && n >= 8); n++)
                {
                    microphone.Say(Path.Combine(folder, $"{language}_talk{n % 8}.wav"));
                    while (microphone.Busy) yield return null;
                    yield return new WaitForSecondsRealtime(1.5f);
                }
                note("finished talking");
                int wanted = 34;
                float limit = Time.realtimeSinceStartup + 130f;
                while ((!clips.TryGetValue(player.steamID, out var made) || made.Count < wanted) && !quick && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(1f);
                note($"voice ready with {(clips.TryGetValue(player.steamID, out var all) ? all.Count : 0)} clips");

                for (int life = 1; life <= 2; life++)
                {
                    var setup = REPOLib.Modules.Enemies.AllEnemies.First(e => e.name.Contains("EchoMimic"));
                    var point = SemiFunc.LevelPointGet(player.transform.position, 12f, 25f);
                    if (!point) point = NearestPoint(player);
                    var parent = REPOLib.Modules.Enemies.SpawnEnemy(setup, point ? point.transform.position : player.transform.position, Quaternion.identity).First();
                    yield return new WaitForSecondsRealtime(1f);
                    var mimic = parent.GetComponentInChildren(mimicType, true);
                    var look = Traverse.Create(mimic);
                    note($"chapter {life + 1}: the mimic is in the level, {Vector3.Distance(mimic.transform.position, player.transform.position):0} m away");
                    string lastSaid = "", lastPhase = "", lastState = "";
                    float asked = 0f;
                    var ask = life != 1 ? new int[0] : reel != null ? new[] { 0, 2, 5, 7, 1 } : new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };
                    int question = 0, answered = 0;
                    float nextAsk = Time.realtimeSinceStartup + 14f, end = Time.realtimeSinceStartup + 170f, delay = 0f;
                    bool heardEnd = true;
                    float report = 0f;
                    if (quick && life == 1) end = 0f;
                    int health = player.playerHealth.health;
                    _goal = mimic.transform;
                    _keep = 3f;
                    while (Time.realtimeSinceStartup < end && mimic)
                    {
                        if (film) CameraAim.Instance.AimTargetSet(mimic.transform.position + Vector3.up * 1.1f, 0.2f, 8f, gameObject, 150);
                        string state = look.Field("_body").Property("Now").GetValue().ToString(), phase = look.Field("_actor").GetValue() == null ? "-" : look.Field("_actor").Property("Now").GetValue().ToString();
                        float distance = Vector3.Distance(mimic.transform.position, player.transform.position);
                        if (Time.realtimeSinceStartup > report) { report = Time.realtimeSinceStartup + 10f; Log.LogInfo($"PLAY   microphone busy {microphone.Busy}, mimic says '{lastSaid}', sound clock {AudioSettings.dspTime:0.0}, driver {AudioSettings.driverCapabilities}, volume {AudioListener.volume}, paused {AudioListener.pause}"); var p = parent.GetComponent<EnemyParent>(); note($"  spawned={p.Spawned} in {p.DespawnedTimer:0} left {p.SpawnedTimer:0} active={mimic.gameObject.activeInHierarchy} close={p.playerClose} enemy {p.Enemy.transform.position} player {player.transform.position}, others {string.Join(" ", EnemyDirector.instance.enemiesSpawned.Where(e => e && e != p && e.Spawned && e.Enemy && e.Enemy.CenterTransform).Select(e => $"{e.enemyName} {Vector3.Distance(e.Enemy.CenterTransform.position, player.transform.position):0} m"))}"); }
                        if (film && state != lastState) Log.LogInfo($"FILM {clock():0.000} state {state}");
                        if (phase != lastPhase || state != lastState) { note($"  {state}/{phase}, {distance:0.0} m"); lastPhase = phase; lastState = state; }
                        var voice = look.Field("_copy").GetValue() == null ? null : look.Field("_copy").Field("_voice").GetValue<AudioSource>();
                        string said = voice && voice.isPlaying ? voice.clip.name : "";
                        if (said != lastSaid)
                        {
                            lastSaid = said;
                            if (said != "")
                            {
                                bool answer = asked > 0f && Time.realtimeSinceStartup - asked < 5f;
                                if (answer) { answered++; delay += Time.realtimeSinceStartup - asked; }
                                note($"  MIMIC: \"{(texts.TryGetValue(said, out var t) ? t : "(a real phrase of the player)")}\" [{said.Replace("EchoMimic ", "")}], pitch {voice.pitch:0.00}{(answer ? $", {Time.realtimeSinceStartup - asked:0.0} s after the question" : "")}");
                                if (film) Log.LogInfo($"FILM {clock():0.000} say {(texts.TryGetValue(said, out var words) ? words : "...")}");
                                asked = 0f;
                            }
                        }
                        if (!heardEnd && !microphone.Busy) { heardEnd = true; asked = Time.realtimeSinceStartup; }
                        if (question < ask.Length)
                        {
                            if (look.Field("_actor").GetValue() != null) look.Field("_actor").Field("_beside").SetValue(0f); // it must not strike before all questions are asked
                            if (Time.realtimeSinceStartup > nextAsk && distance < 7f && said == "" && !microphone.Busy)
                            {
                                if (reel != null && !film)
                                {
                                    foreach (var other in EnemyDirector.instance.enemiesSpawned) if (other && other.Enemy && other != parent.GetComponent<EnemyParent>()) other.gameObject.SetActive(false);
                                    film = true;
                                    sound = FindObjectOfType<AudioListener>().gameObject.AddComponent<Recorder>();
                                    AudioListener.volume = 1f;
                                    StartCoroutine(Frames(reel, () => film, clock));
                                }
                                Log.LogInfo($"FILM {clock():0.000} ask {ask[question]}");
                                note($"PLAYER asks question {ask[question]}");
                                microphone.Say(Path.Combine(folder, $"{language}_ask{ask[question++]}.wav"));
                                heardEnd = false;
                                if (question == 9) StartCoroutine(TalkOver(mimic, player)); // it must still answer
                                nextAsk = Time.realtimeSinceStartup + 9f;
                            }
                        }
                        if (state == "Reveal") { player.playerHealth.godMode = false; _goal = null; }
                        if (player.playerHealth.health != health) { note($"  player health {health} -> {player.playerHealth.health}"); health = player.playerHealth.health; }
                        if ((state == "Attack" || state == "Hunt") && health < 100) break;
                        if (player.isDisabled) { note("  the player died"); break; }
                        yield return null;
                    }
                    if (ask.Length > 0) note($"questions {question}, answered {answered}, average {(answered > 0 ? delay / answered : 0f):0.0} s");
                    _goal = null;
                    if (film)
                    {
                        yield return new WaitForSecondsRealtime(2.5f);
                        film = false;
                        yield return new WaitForSecondsRealtime(0.5f);
                        Log.LogInfo($"FILM {sound.First:0.000} sound {AudioSettings.outputSampleRate} {sound.Channels}");
                        lock (sound.Data)
                        {
                            var bytes = new byte[sound.Data.Count * 4];
                            Buffer.BlockCopy(sound.Data.ToArray(), 0, bytes, 0, bytes.Length);
                            File.WriteAllBytes(Path.Combine(reel, "sound.f32"), bytes);
                        }
                        AudioListener.volume = 0f;
                        break;
                    }
                    player.playerHealth.godMode = true;
                    if (life == 2) break;

                    note("next level");
                    yield return new WaitForSecondsRealtime(3f);
                    int before = clips.TryGetValue(player.steamID, out var kept) ? kept.Count : 0;
                    var last = LevelGenerator.Instance;
                    RunManager.instance.ChangeLevel(true, false, RunManager.ChangeLevelType.RunLevel);
                    while (!SemiFunc.RunIsLevel() || !LevelGenerator.Instance || LevelGenerator.Instance == last || !LevelGenerator.Instance.Generated || !PlayerAvatar.instance) yield return null;
                    yield return new WaitForSecondsRealtime(4f);
                    player = PlayerAvatar.instance;
                    player.photonView.OwnerActorNr = Photon.Pun.PhotonNetwork.LocalPlayer.ActorNumber;
                    player.playerHealth.godMode = true;
                    note($"level {RunManager.instance.levelCurrent.name}, clips {before} -> {(clips.TryGetValue(player.steamID, out var after) ? after.Count : 0)}");
                }
                microphone.Stop = true;
                Log.LogInfo("TEST done");
            }

            // Both begin to talk at almost the same moment.
            private IEnumerator TalkOver(Component mimic, PlayerAvatar player)
            {
                yield return new WaitForSecondsRealtime(0.6f);
                Log.LogInfo("PLAY   it talks over the player: " + AccessTools.Method(mimic.GetType(), "Speak").Invoke(mimic, new object[] { player, new[] { "smalltalk", "follow", "chat", "reply", "funny", "lure", "loot", "greet" } }));
            }

            // Says when the game replaces or removes the player object, which every scene holds on to.
            private IEnumerator WatchPlayer()
            {
                var known = PlayerAvatar.instance;
                while (true)
                {
                    if (!known || known != PlayerAvatar.instance)
                    {
                        Log.LogWarning($"TEST player object {(known ? "replaced" : "gone")} at {Time.realtimeSinceStartup:0.0}, now {(PlayerAvatar.instance ? PlayerAvatar.instance.GetInstanceID().ToString() : "none")}, level {RunManager.instance.levelCurrent.name}, players {GameDirector.instance.PlayerList.Count}");
                        while (!PlayerAvatar.instance) yield return null;
                        known = PlayerAvatar.instance;
                    }
                    yield return null;
                }
            }

            private static LevelPoint NearestPoint(PlayerAvatar player) =>
                SemiFunc.LevelPointsGetAll().Where(p => p && !p.Truck).OrderBy(p => Vector3.Distance(p.transform.position, player.transform.position)).FirstOrDefault();

            [System.Runtime.InteropServices.DllImport("kernel32")] private static extern IntPtr GetCurrentProcess();
            [System.Runtime.InteropServices.DllImport("psapi")] private static extern bool GetProcessMemoryInfo(IntPtr process, long[] counters, int size);
            private static long PrivateMemory() { var c = new long[10]; c[0] = 80; GetProcessMemoryInfo(GetCurrentProcess(), c, 80); return c[9] / 1000000; }

            /// <summary>Things that go wrong in a match: the voices stop, a mimic is stunned, taken away or doubled, its player goes down.</summary>
            private IEnumerator Stress(PlayerAvatar player)
            {
                yield return Room(player);
                int passed = 0, failed = 0;
                Action<string, bool> check = (what, good) => { if (good) passed++; else failed++; Log.LogInfo($"TEST {(good ? "ok  " : "FAIL")} {what}"); };
                Application.logMessageReceived += (text, trace, kind) => { if (kind == LogType.Exception) { failed++; Log.LogInfo("TEST FAIL exception " + text + " " + trace.Split('\n').FirstOrDefault()); } };
                var mimicType = AccessTools.TypeByName("EchoMimic.Mimic");
                var net = AccessTools.TypeByName("EchoMimic.VoiceNet");
                var clips = (Dictionary<string, Dictionary<string, AudioClip>>)AccessTools.Field(net, "Clips").GetValue(AccessTools.Field(net, "Instance").GetValue(null));
                var engine = AccessTools.Field(AccessTools.TypeByName("EchoMimic.VoiceEngine"), "Instance").GetValue(null);
                Func<int> made = () => clips.TryGetValue(player.steamID, out var l) ? l.Count : 0;
                var setup = REPOLib.Modules.Enemies.AllEnemies.First(e => e.name.Contains("EchoMimic"));
                AccessTools.Method(engine.GetType(), "AddVoice").Invoke(engine, new object[] { player.steamID, ReadWav(Environment.GetEnvironmentVariable("ECHO_TEST_VOICE")).Take(240000).ToArray() });

                var parents = new List<EnemyParent>();
                for (int n = 0; n < 2; n++)
                {
                    // In some levels nothing is that close to the start. The points may also not be there yet.
                    var point = SemiFunc.LevelPointGet(player.transform.position, 5f, 20f);
                    while (!point)
                    {
                        yield return new WaitForSecondsRealtime(0.5f);
                        point = NearestPoint(player);
                    }
                    parents.Add(REPOLib.Modules.Enemies.SpawnEnemy(setup, point.transform.position, Quaternion.identity).First());
                }
                var mimics = parents.Select(p => p.GetComponentInChildren(mimicType, true)).ToList();
                Func<Component, string> state = m => Traverse.Create(m).Field("_body").Property("Now").GetValue().ToString();
                Func<Component, bool> disguised = m => Traverse.Create(m).Property("Disguised").GetValue<bool>();
                Func<int, bool> free = n => parents[n].Spawned && state(mimics[n]) == "Calm" && disguised(mimics[n]);
                float limit = Time.realtimeSinceStartup + 40f; // generous: other programs may use the PC too
                while (!(free(0) && free(1)) && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
                check("two mimics at the same time, both disguised", free(0) && free(1));

                limit = Time.realtimeSinceStartup + 120f;
                while (made() < 1 && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
                check("first line", made() > 0);
                var first = 0L;
                for (int round = 1; round <= 3; round++)
                {
                    // The room is left while a line is being made, and the next one follows at once.
                    AccessTools.Method(engine.GetType(), "Stop").Invoke(engine, null);
                    AccessTools.Method(engine.GetType(), "AddVoice").Invoke(engine, new object[] { player.steamID, ReadWav(Environment.GetEnvironmentVariable("ECHO_TEST_VOICE")).Take(240000).ToArray() });
                    yield return new WaitForSecondsRealtime(1f);
                    int before = made();
                    limit = Time.realtimeSinceStartup + 120f;
                    while (made() <= before && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
                    yield return new WaitForSecondsRealtime(8f);
                    long memory = PrivateMemory();
                    if (round == 1) first = memory;
                    check($"voices stopped and started again, lines go on ({before} -> {made()}), {memory} MB", made() > before);
                    if (round == 3) check($"the old models are freed ({first} -> {memory} MB)", memory < first + 700);
                }

                for (int n = 0; n < 2; n++)
                {
                    bool hunted = !disguised(mimics[n]); // it may have changed already in the minutes before
                    parents[n].Enemy.StateStunned.Set(3f);
                    yield return new WaitForSecondsRealtime(1.5f);
                    check($"stunned: {state(mimics[n])}, carries nothing", state(mimics[n]) == "Stunned" && !Traverse.Create(mimics[n]).Field("_actor").Property("Carried").GetValue<PhysGrabObject>());
                    limit = Time.realtimeSinceStartup + 12f;
                    while (!free(n) && state(mimics[n]) != "Reveal" && !(hunted && state(mimics[n]) != "Stunned") && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
                    check($"after the stun: {state(mimics[n])}", free(n) || state(mimics[n]) == "Reveal" || hunted && state(mimics[n]) != "Stunned");
                }

                player.isDisabled = true;
                yield return new WaitForSecondsRealtime(8f);
                check($"its player is down: {state(mimics[0])} {state(mimics[1])}", mimics.All(m => m));
                player.isDisabled = false;
                yield return new WaitForSecondsRealtime(3f);

                parents[0].Despawn();
                parents[0].DespawnedTimerSet(2f, true);
                limit = Time.realtimeSinceStartup + 40f;
                yield return new WaitForSecondsRealtime(3f);
                while (!free(0) && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
                check("comes back disguised", free(0));

                AccessTools.Method(net, "Drop").Invoke(AccessTools.Field(net, "Instance").GetValue(null), new object[] { player.steamID });
                yield return new WaitForSecondsRealtime(6f);
                check($"goes on without a voice: {state(mimics[0])} {state(mimics[1])}, disguised {disguised(mimics[0])} {disguised(mimics[1])}, lines {made()}", mimics.All(m => m) && disguised(mimics[0]) && made() == 0); // the other one may have transformed

                var last = LevelGenerator.Instance;
                RunManager.instance.ChangeLevel(true, false, RunManager.ChangeLevelType.RunLevel);
                while (!SemiFunc.RunIsLevel() || !LevelGenerator.Instance || LevelGenerator.Instance == last || !LevelGenerator.Instance.Generated || !PlayerAvatar.instance) yield return null;
                yield return new WaitForSecondsRealtime(3f);
                check("next level, the old mimics are gone", mimics.All(m => !m));
                Log.LogInfo($"TEST stress {passed} ok, {failed} failed");
                Log.LogInfo("TEST done");
            }

            private IEnumerator Wire(PlayerAvatar player, Component mimic, Type type)
            {
                yield return Room(player);
                var harmony = new Harmony("EchoMimic.WireTest");
                harmony.Patch(AccessTools.Method(typeof(REPOLib.Modules.NetworkedEvent), "RaiseEvent"), prefix: new HarmonyMethod(AccessTools.Method(typeof(Runner), nameof(Catch))));
                var netType = AccessTools.TypeByName("EchoMimic.VoiceNet");
                var net = AccessTools.Field(netType, "Instance").GetValue(null);
                var clips = (System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, AudioClip>>)AccessTools.Field(netType, "Clips").GetValue(net);
                var engineType = AccessTools.TypeByName("EchoMimic.VoiceEngine");
                var engine = Traverse.Create(AccessTools.Field(engineType, "Instance").GetValue(null));
                var state = Traverse.Create(net);
                int me = Photon.Pun.PhotonNetwork.LocalPlayer.ActorNumber, passed = 0, failed = 0;
                Action<string, bool> check = (what, good) => { if (good) passed++; else failed++; Log.LogInfo($"TEST {(good ? "ok  " : "FAIL")} {what}"); };
                var protocol = (ExitGames.Client.Photon.IProtocol)Activator.CreateInstance(AccessTools.TypeByName("ExitGames.Client.Photon.Protocol18"), true);
                Action<string, object, int> arrive = (handler, content, sender) =>
                {
                    var bytes = protocol.Serialize(content);
                    var e = new ExitGames.Client.Photon.EventData { Code = 1 };
                    e.Parameters[Photon.Realtime.ParameterCode.Data] = protocol.Deserialize(bytes);
                    e.Parameters[Photon.Realtime.ParameterCode.ActorNr] = sender;
                    AccessTools.Method(netType, handler).Invoke(net, new object[] { e });
                };
                Action settle = () =>
                {
                    // Packing runs on other threads; no frame may pass here, so wait for it.
                    var limit = System.Diagnostics.Stopwatch.StartNew();
                    while (limit.ElapsedMilliseconds < 8000 && state.Field("_packing").Property("Count").GetValue<int>() + state.Field("_unpacking").Property("Count").GetValue<int>() > 0)
                    {
                        System.Threading.Thread.Sleep(5);
                        foreach (var (queue, kind) in new[] { ("_packing", typeof(byte[])), ("_unpacking", typeof(short[])) })
                            AccessTools.Method(netType, "Finish").MakeGenericMethod(kind).Invoke(null, new[] { state.Field(queue).GetValue() });
                    }
                };
                Action pump = () => { settle(); for (int n = 0; n < 400; n++) { state.Field("_timer").SetValue(0f); int before = Sent.Count; AccessTools.Method(netType, "Update").Invoke(net, null); if (Sent.Count == before) break; } };
                Func<string, string, bool> has = (who, line) => clips.TryGetValue(who, out var l) && l.TryGetValue(line, out var c) && c && c.samples == 60000;
                var pcm = Enumerable.Range(0, 60000).Select(n => (short)(9000 * Mathf.Sin(n * 0.05f))).ToArray();
                string id = player.steamID;
                yield return new WaitForSecondsRealtime(2f);

                // No yields while _online: the game itself must not notice.
                _online = true;
                GameManager.instance.gameMode = 1;
                try
                {
                    Sent.Clear();
                    AccessTools.Method(netType, "ShareLine").Invoke(net, new object[] { id, "tr/greet:0", pcm });
                    AccessTools.Method(netType, "ShareLine").Invoke(net, new object[] { id, "tr/greet:1", pcm });
                    pump();
                    var lines = Sent.ToList();
                    check($"host sends two lines in pieces ({lines.Count})", lines.Count >= 2 && lines.Count <= 6);
                    clips.Clear();
                    foreach (var piece in lines) arrive("OnData", piece.Key, me + 5);
                    settle();
                    check("a line from somebody who is not the host is refused", !has(id, "tr/greet:0"));
                    foreach (var piece in lines) arrive("OnData", piece.Key, me);
                    settle();
                    check("a client puts both lines together", has(id, "tr/greet:0") && has(id, "tr/greet:1"));

                    Sent.Clear();
                    state.Field("_rollCall").SetValue(99f);
                    var late = (System.Collections.Generic.Dictionary<int, int>)state.Field("_caughtUp").GetValue();
                    late[77] = 0;
                    pump();
                    check($"a late player gets the old lines ({Sent.Count})", Sent.Count == lines.Count && Sent.All(s => s.Value.TargetActors != null && s.Value.TargetActors.Single() == 77));
                    Sent.Clear(); pump();
                    check("and only once", Sent.Count == 0);

                    AccessTools.Method(netType, "SendPose").Invoke(net, new object[] { 5, (byte)7, 2, 0, Vector3.one });
                    AccessTools.Method(netType, "SendDisguise").Invoke(net, new object[] { 5, 6 });
                    AccessTools.Method(netType, "SendSpeak").Invoke(net, new object[] { 5, id, "tr/greet:0" });
                    foreach (var message in Sent.ToList()) { string handler = ((object[])message.Key).Length == 5 ? "OnPose" : ((object[])message.Key).Length == 2 ? "OnDisguise" : "OnSpeak"; arrive(handler, message.Key, me); arrive(handler, message.Key, me + 5); }
                    check("pose, disguise and speech survive the trip", Sent.Count == 3);
                    arrive("OnPose", new object[] { "x", 1 }, me); arrive("OnSpeak", "nonsense", me); arrive("OnDisguise", new object[0], me); arrive("OnTalking", 3, me); arrive("OnData", new object[] { (byte)1 }, me);
                    check($"the host tells the monster's damage ({_rulesSent})", _rulesSent > 0);
                    var received = AccessTools.Field(AccessTools.TypeByName("EchoMimic.Rules"), "_monster");
                    arrive("OnRules", new object[] { 40 }, me + 5);
                    bool refused = (int)received.GetValue(null) == 100;
                    arrive("OnRules", new object[] { 40 }, me);
                    check("a client takes it from the host only", refused && (int)received.GetValue(null) == 40);
                    received.SetValue(null, 100);
                    check("broken messages do no harm", true);
                    try { arrive("OnPose", new object[] { "x", "y", "z", "w", "v" }, me); arrive("OnDisguise", new object[] { "x", "y" }, me); arrive("OnSpeak", new object[] { 1, 2, 3 }, me); check("wrong types do no harm", true); }
                    catch (Exception ex) { check("wrong types do no harm: " + ex.InnerException?.GetType().Name, false); }

                    state.Field("_rollCall").SetValue(0f);
                    late[77] = 0;
                    pump();
                    check("a player who left gets nothing more", !late.ContainsKey(77));
                    var owners = (System.Collections.Generic.Dictionary<string, int>)state.Field("_owners").GetValue();
                    check("knows who owns which voice", owners.TryGetValue(id, out int actor) && actor == me);
                    clips["gone"] = new System.Collections.Generic.Dictionary<string, AudioClip> { ["tr/greet:0"] = AudioClip.Create("x", 10, 1, 24000, false) };
                    owners["gone"] = 88;
                    state.Field("_rollCall").SetValue(0f);
                    pump();
                    check("the voice of a player who left is dropped", !clips.ContainsKey("gone") && clips.ContainsKey(id));
                    Sent.Clear();
                    AccessTools.Method(netType, "SendForgetMe").Invoke(net, null);
                    arrive("OnForget", true, me + 5);
                    check("nobody can drop another player's voice", clips.ContainsKey(id));
                    arrive("OnForget", true, me);
                    check("sharing off drops the voice", !clips.ContainsKey(id));
                    Sent.Clear(); late[77] = 0; state.Field("_rollCall").SetValue(99f); pump();
                    check("a dropped voice is not sent to late players", Sent.Count == 0);
                }
                catch (Exception ex) { check("no exception: " + ex, false); }
                finally { GameManager.instance.gameMode = 0; _online = false; Sent.Clear(); }

                // Forgetting while the model is learning and speaking.
                var wav = ReadWav(Environment.GetEnvironmentVariable("ECHO_TEST_VOICE")).Take(240000).ToArray();
                AccessTools.Method(engineType, "AddVoice").Invoke(AccessTools.Field(engineType, "Instance").GetValue(null), new object[] { id, wav });
                float limit = Time.realtimeSinceStartup + 150f; // other programs may use the PC too
                while (!clips.ContainsKey(id) && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
                check("the model makes a line", clips.ContainsKey(id));
                AccessTools.Method(netType, "Drop").Invoke(net, new object[] { id });
                yield return new WaitForSecondsRealtime(14f);
                check("nothing new after the voice was dropped", !clips.ContainsKey(id));
                AccessTools.Method(engineType, "AddVoice").Invoke(AccessTools.Field(engineType, "Instance").GetValue(null), new object[] { id, wav });
                limit = Time.realtimeSinceStartup + 40f;
                while (!clips.ContainsKey(id) && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
                check("sharing on again works", clips.ContainsKey(id));
                Log.LogInfo($"TEST wire {passed} ok, {failed} failed");
                Log.LogInfo("TEST done");
            }

            /// <summary>Joining a conversation, sending two players the wrong way, calling unseen, the breaking voice.</summary>
            private IEnumerator Voices(PlayerAvatar player, Component mimic, Type type)
            {
                var look = Traverse.Create(mimic);
                var heard = AccessTools.Method(type, "Heard");
                var understood = AccessTools.Method(type, "Understood");
                var engine = AccessTools.TypeByName("EchoMimic.VoiceEngine");
                var net = AccessTools.TypeByName("EchoMimic.VoiceNet");
                var clips = (System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, AudioClip>>)
                    AccessTools.Field(net, "Clips").GetValue(AccessTools.Field(net, "Instance").GetValue(null));
                while (look.Field("_actor").GetValue() == null) yield return new WaitForSecondsRealtime(1f);
                var actor = look.Field("_actor");
                StandIn(player, "Bee", player.transform.position + Vector3.right * 2f, false, 901);
                var bee = _standIns[0];
                mimic.GetComponent<Enemy>().PlayerAdded(901);
                // Every written line as the same short sound, for both players.
                foreach (var who in new[] { player.steamID, bee.steamID })
                {
                    clips[who] = new System.Collections.Generic.Dictionary<string, AudioClip>();
                    foreach (var name in new[] { "tr", "en" })
                        foreach (var line in Traverse.Create(AccessTools.Method(AccessTools.TypeByName("EchoMimic.LineBook"), "Load").Invoke(null, new object[] { name })).Field("Lines").GetValue<IEnumerable>())
                        {
                            var id = Traverse.Create(line).Field("Id").GetValue<string>();
                            var clip = AudioClip.Create("EchoMimic " + id, 36000, 1, 24000, false);
                            clip.SetData(Enumerable.Range(0, 36000).Select(n => 0.3f * Mathf.Sin(n * 0.06f)).ToArray(), 0);
                            clips[who][id] = clip;
                        }
                }
                var listens = Traverse.Create(AccessTools.Field(engine, "Instance")?.GetValue(null) ?? AccessTools.Property(engine, "Instance").GetValue(null)).Property("Listens");
                listens.SetValue(true);
                Func<string> says = () => { var v = look.Field("_copy").Field("_voice").GetValue<AudioSource>(); return v && v.isPlaying ? v.clip.name : "-"; };
                Action<Vector3> put = at => PlayerController.instance.rb.position = PlayerController.instance.transform.position = at;
                Action<PlayerAvatar, string, bool> turn = (who, text, laugh) =>
                {
                    heard.Invoke(null, new object[] { who, true });
                    heard.Invoke(null, new object[] { who, false });
                    understood.Invoke(null, new object[] { who.steamID, text, "tr", laugh });
                    Log.LogInfo($"TEST {(who == bee ? "Bee" : "player")}: {text} aside={look.Field("_aside").GetValue()}");
                };

                Log.LogInfo("TEST scene 1: conversation");
                var talk = new[] { "Burası çok karanlık.", "Neredesin?", "Kapıyı açtım.", "Buraya gel.", "Hava güzel bugün.", "Ne kadar topladık?", "Bu taraf boş.", "Hahaha", "Şurayı da gördüm.", "Bekle beni.", "Çok yorulduk.", "Hahaha" };
                for (int n = 0; n < talk.Length * 2 && Environment.GetEnvironmentVariable("ECHO_TEST_ACT") == "2"; n++)
                {
                    look.Field("_talkTimer").SetValue(30f);
                    actor.Field("_nextUnseen").SetValue(Time.time + 60f);
                    actor.Field("_beside").SetValue(0f);
                    actor.Field("_patience").SetValue(999f);
                    look.Method("IgnoreOriginal", 30f).GetValue();
                    put(mimic.transform.position - mimic.transform.forward * 3f + Vector3.up * 0.3f);
                    bee.transform.position = mimic.transform.position + mimic.transform.right * 3f;
                    string text = talk[n % talk.Length];
                    turn(n % 2 == 0 ? player : bee, text, text == "Hahaha");
                    for (int k = 0; k < 6; k++) { yield return new WaitForSecondsRealtime(0.4f); if (says() != "-") { Log.LogInfo($"TEST   mimic says {says()}"); break; } }
                    yield return new WaitForSecondsRealtime(1.8f);
                }

                Log.LogInfo("TEST scene 2: wrong way");
                int spots = 0, blocked = 0;
                listens.SetValue(false);
                var points = SemiFunc.LevelPointsGetAll().Where(p => p).ToList();
                put(points.OrderBy(p => Mathf.Abs(Vector3.Distance(p.transform.position, mimic.transform.position) - 20f)).First().transform.position + Vector3.up * 0.3f);
                yield return new WaitForSecondsRealtime(1f);
                bee.transform.position = points.OrderByDescending(p => Mathf.Min(Vector3.Distance(p.transform.position, player.transform.position), 45f) + UnityEngine.Random.value).First().transform.position;
                actor.Method("Leave").GetValue();
                look.Field("_actor").Field("_calmUntil").SetValue(Time.time + 20f);
                foreach (var p in points.Where(p => Vector3.Distance(p.transform.position, player.transform.position) > 28f))
                {
                    bee.transform.position = p.transform.position;
                    var found = new object[] { bee, 6f, 16f, null };
                    bool hidden = (bool)AccessTools.Method(actor.GetValueType(), "HiddenPlace").Invoke(actor.GetValue(), found);
                    if (!hidden) blocked++; else spots++;
                    if (hidden && spots % 2 == 0) break;
                }
                Log.LogInfo($"TEST hiding places: {spots} yes, {blocked} no, eyes {Vector3.Distance((Vector3)AccessTools.Method(type, "Eyes").Invoke(null, new object[] { bee }), bee.transform.position):0.0} m from the feet, fog {RenderSettings.fogEndDistance:0} {RenderSettings.fogMode}");
                Log.LogInfo($"TEST plan={actor.Method("PlanWrongWay").GetValue()} start={actor.Method("NextStop").GetValue()} apart={Vector3.Distance(bee.transform.position, player.transform.position):0}");
                yield return Watch(110, "Unseen", player, bee, mimic, look, says);

                Log.LogInfo("TEST scene 3: calling unseen");
                GameDirector.instance.PlayerList.Remove(bee);
                actor.Method("Leave").GetValue();
                for (int n = 0; n < 40 && actor.Property("Now").GetValue().ToString() != "Unseen"; n++)
                {
                    if (n % 8 == 0) put(points.OrderBy(p => Mathf.Abs(Vector3.Distance(p.transform.position, mimic.transform.position) - 16f - n / 4f)).First().transform.position + Vector3.up * 0.3f);
                    actor.Field("_calmUntil").SetValue(Time.time + 5f);
                    actor.Field("_nextErrand").SetValue(Time.time + 50f);
                    actor.Field("_nextUnseen").SetValue(0f);
                    yield return new WaitForSecondsRealtime(1f);
                }
                yield return Watch(35, "Unseen", player, bee, mimic, look, says);
                put(mimic.transform.position + mimic.transform.forward * 3f + Vector3.up * 0.3f);
                Log.LogInfo("TEST scene 4: the player comes to the voice");
                yield return Watch(16, "", player, bee, mimic, look, says);
                Log.LogInfo("TEST done");
            }

            private IEnumerator Watch(int seconds, string phase, PlayerAvatar player, PlayerAvatar bee, Component mimic, Traverse look, Func<string> says)
            {
                string last = "";
                for (float t = 0; t < seconds; t += 0.5f)
                {
                    var actor = look.Field("_actor");
                    var now = actor.Property("Now").GetValue().ToString();
                    var voice = look.Field("_copy").Field("_voice").GetValue<AudioSource>();
                    float mine = Vector3.Distance(player.transform.position, mimic.transform.position), theirs = Vector3.Distance(bee.transform.position, mimic.transform.position);
                    string line = $"phase={now} state={look.Field("_body").Property("Now").GetValue()} looks={(look.Field("_victim").GetValue<PlayerAvatar>() == bee ? "Bee" : "player")} seen={actor.Method("Watched").GetValue()} flags={look.Field("_flags").GetValue()} says={says()}";
                    if (line != last || now == "Breaking" || t % 5 == 0)
                        Log.LogInfo($"TEST {t:0.0} {line} toPlayer={mine:0} toBee={theirs:0} pitch={voice.pitch:0.00} crackle={look.Field("_copy").Field("_crackle").GetValue<AudioDistortionFilter>().distortionLevel:0.00} heardUpTo={voice.maxDistance:0}");
                    last = line;
                    if (phase != "" && t > 3f && now != phase) yield break;
                    yield return new WaitForSecondsRealtime(0.5f);
                }
            }

            private class Recorder : MonoBehaviour
            {
                internal readonly List<float> Data = new List<float>();
                internal double First = -1; internal int Channels = 2;
                private void OnAudioFilterRead(float[] data, int channels)
                {
                    if (First < 0) First = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
                    Channels = channels;
                    lock (Data) Data.AddRange(data);
                    Array.Clear(data, 0, data.Length); // nobody has to listen to the test
                }
            }

            /// <summary>
            /// Pictures and sound for a short film: three other players' looks and voices, each asked two questions by a fake microphone.
            /// ECHO_TEST_MIC: folder with q1a.wav ... and one file per line, voice__book__situation__number.wav.
            /// </summary>
            private IEnumerator Film(PlayerAvatar player, Component mimic)
            {
                string folder = Environment.GetEnvironmentVariable("ECHO_TEST_MIC"), shots = Environment.GetEnvironmentVariable("ECHO_TEST_SHOTS");
                yield return Room(player);
                var delay = AccessTools.Field(AccessTools.TypeByName("EchoMimic.Plugin"), "TransformAfter").GetValue(null);
                delay.GetType().GetProperty("Value").SetValue(delay, 300f); // it stays in disguise
                var look = Traverse.Create(mimic);
                var net = AccessTools.TypeByName("EchoMimic.VoiceNet");
                var clips = (Dictionary<string, Dictionary<string, AudioClip>>)AccessTools.Field(net, "Clips").GetValue(AccessTools.Field(net, "Instance").GetValue(null));
                Func<double> clock = () => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
                LogText = text => Log.LogInfo(text);
                new Harmony("EchoMimic.PlayTest").Patch(AccessTools.Method(mimic.GetType(), "Understood"), prefix: new HarmonyMethod(AccessTools.Method(typeof(Runner), nameof(Text))));
                var microphone = new Microphone();
                microphone.Start();
                var people = new[] { ("Deniz", "f", new Color(0.1f, 0.45f, 0.9f)), ("Can", "m", new Color(0.9f, 0.35f, 0.05f)), ("Emma", "s", new Color(0.55f, 0.15f, 0.75f)) };
                int number = 901;
                foreach (var (name, voice, _) in people)
                {
                    StandIn(player, name, player.transform.position + Vector3.forward * 60f, false, number++);
                    clips[name] = new Dictionary<string, AudioClip>();
                    foreach (var file in Directory.GetFiles(folder, voice + "__*.wav"))
                    {
                        var part = Path.GetFileNameWithoutExtension(file).Split(new[] { "__" }, StringSplitOptions.None);
                        string id = $"{part[1]}/{part[2]}:{part[3]}";
                        var pcm = ReadWav(file).Select(v => v / 32768f).ToArray();
                        clips[name][id] = AudioClip.Create("EchoMimic " + id, pcm.Length, 1, 24000, false);
                        clips[name][id].SetData(pcm, 0);
                    }
                }
                while (look.Field("_actor").GetValue() == null) yield return new WaitForSecondsRealtime(0.5f);
                var actor = look.Field("_actor");
                float limit = Time.realtimeSinceStartup + 220f;
                AccessTools.Field(AccessTools.TypeByName("EchoMimic.Plugin"), "LinesPerPlayer").GetValue(null).GetType().GetProperty("Value").SetValue(AccessTools.Field(AccessTools.TypeByName("EchoMimic.Plugin"), "LinesPerPlayer").GetValue(null), 5);
                var engine = AccessTools.Field(AccessTools.TypeByName("EchoMimic.VoiceEngine"), "Instance").GetValue(null);
                AccessTools.Method(engine.GetType(), "AddVoice").Invoke(engine, new object[] { player.steamID, ReadWav(Environment.GetEnvironmentVariable("ECHO_TEST_VOICE")).Take(240000).ToArray() }); // starts the voice program
                while (!Traverse.Create(engine).Property("Listens").GetValue<bool>() && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(1f);
                Log.LogInfo("TEST listens: " + Traverse.Create(engine).Property("Listens").GetValue<bool>());
                while ((!clips.TryGetValue(player.steamID, out var warm) || warm.Count < 1) && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(1f);
                // Other monsters would spoil the picture.
                foreach (var other in EnemyDirector.instance.enemiesSpawned) if (other && other.Enemy && other.gameObject != mimic.transform.root.gameObject && !mimic.transform.IsChildOf(other.transform)) other.gameObject.SetActive(false);

                var point = SemiFunc.LevelPointsGetAll().Where(p => p && !p.Truck).OrderByDescending(p => Physics.OverlapSphere(p.transform.position + Vector3.up, 2.5f).Length == 0 ? 1 : 0)
                    .ThenBy(p => Physics.OverlapSphere(p.transform.position + Vector3.up * 1.3f, 2f).Length).First();
                mimic.GetComponent<Enemy>().EnemyTeleported(point.transform.position);
                var way = Enumerable.Range(0, 12).Select(n => Quaternion.Euler(0f, n * 30f, 0f) * Vector3.forward)
                    .OrderByDescending(d => Physics.Raycast(point.transform.position + Vector3.up * 1.2f, d, out var hit, 8f, LayerMask.GetMask("Default")) ? hit.distance : 8f).First();
                var recorder = FindObjectOfType<AudioListener>().gameObject.AddComponent<Recorder>();
                AudioListener.volume = 1f;
                bool film = true;
                StartCoroutine(Frames(shots, () => film, clock));
                StartCoroutine(Hold(mimic, look, point.transform.position + way * 2.4f, () => film));
                yield return new WaitForSecondsRealtime(2f);
                for (int n = 0; n < people.Length; n++)
                {
                    var (name, _, color) = people[n];
                    AccessTools.Method(mimic.GetType(), "Wear").Invoke(mimic, new object[] { _standIns[n] });
                    look.Method("IgnoreOriginal", 600f).GetValue();
                    foreach (var material in look.Field("_copy").Field("_materials").GetValue<List<Material>>())
                        if (material && material.HasProperty("_AlbedoColor") && material.name.ToLower().Contains("player")) material.SetColor("_AlbedoColor", color);
                    Log.LogInfo("FILM materials " + string.Join(",", look.Field("_copy").Field("_materials").GetValue<List<Material>>().Select(m => m ? m.name : "-").Distinct()));
                    yield return new WaitForSecondsRealtime(1f);
                    Log.LogInfo($"FILM {clock():0.000} look {name}");
                    yield return new WaitForSecondsRealtime(3.2f); // the real voice is laid under this
                    // The last questions are asked by somebody who speaks English.
                    if (n == 2) AccessTools.Method(engine.GetType(), "NoteLanguage").Invoke(engine, new object[] { player.steamID, "en", 1f, 100f });
                    foreach (var q in new[] { "a", "b" })
                    {
                        string file = $"q{n + 1}{q}";
                        Log.LogInfo($"FILM {clock():0.000} ask {file}");
                        microphone.Say(Path.Combine(folder, file + ".wav"));
                        while (microphone.Busy) yield return null;
                        float until = Time.realtimeSinceStartup + 7f;
                        AudioSource voice = null;
                        while (Time.realtimeSinceStartup < until && !(voice = look.Field("_copy").Field("_voice").GetValue<AudioSource>()).isPlaying) yield return null;
                        if (voice.isPlaying) Log.LogInfo($"FILM {clock():0.000} say {voice.clip.name.Substring(10)}"); else Log.LogInfo($"FILM {clock():0.000} silent");
                        while (voice.isPlaying) yield return null;
                        Log.LogInfo($"FILM {clock():0.000} end");
                        yield return new WaitForSecondsRealtime(0.9f);
                    }
                }
                film = false;
                microphone.Stop = true;
                yield return new WaitForSecondsRealtime(0.5f);
                Log.LogInfo($"FILM {recorder.First:0.000} sound {AudioSettings.outputSampleRate} {recorder.Channels}");
                lock (recorder.Data)
                {
                    var bytes = new byte[recorder.Data.Count * 4];
                    Buffer.BlockCopy(recorder.Data.ToArray(), 0, bytes, 0, bytes.Length);
                    File.WriteAllBytes(Path.Combine(shots, "sound.f32"), bytes);
                }
                AudioListener.volume = 0f;
                Log.LogInfo("TEST done");
            }

            /// <summary>
            /// Pictures and sound for the trailer: every monster once, from the disguise to its attack, seen by a player who backs away.
            /// ECHO_TEST_MIC: folder with "form-before.wav" and "form-after.wav", 24000 Hz.
            /// </summary>
            private IEnumerator Trailer(PlayerAvatar player, EnemyParent parent, EnemySetup setup)
            {
                string folder = Environment.GetEnvironmentVariable("ECHO_TEST_MIC"), shots = Environment.GetEnvironmentVariable("ECHO_TEST_SHOTS"), chosen = Environment.GetEnvironmentVariable("ECHO_TEST_FORMS");
                yield return Room(player);
                LogText = text => Log.LogInfo(text);
                var kind = AccessTools.TypeByName("EchoMimic.MimicEnemy");
                var only = (BepInEx.Configuration.ConfigEntry<string>)AccessTools.Field(AccessTools.TypeByName("EchoMimic.Plugin"), "OnlyForm").GetValue(null);
                var control = PlayerController.instance;
                Func<double> clock = () => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
                var colors = new[] { new Color(0.1f, 0.45f, 0.9f), new Color(0.9f, 0.35f, 0.05f), new Color(0.55f, 0.15f, 0.75f), new Color(0.1f, 0.6f, 0.25f), new Color(0.85f, 0.7f, 0.1f) };
                for (int n = 0; n < colors.Length; n++) StandIn(player, "Friend" + n, player.transform.position + Vector3.forward * 60f, false, 901 + n);
                int walls = LayerMask.GetMask("Default", "PhysGrabObject", "PhysGrabObjectHinge", "PhysGrabObjectCart", "StaticGrabObject");
                Func<Vector3, float, float> free = (p, a) =>
                {
                    var way = Quaternion.Euler(0f, a, 0f) * Vector3.forward;
                    float d = Physics.SphereCast(p + Vector3.up * 0.9f, 0.4f, way, out var end, 20f, walls) ? end.distance : 20f;
                    for (float s = 1f; s < d; s += 0.5f) if (!Physics.Raycast(p + way * s + Vector3.up, Vector3.down, 1.6f, walls)) return s - 0.5f;
                    return d;
                };
                Func<Vector3, float> room = p => Enumerable.Range(0, 24).Min(a => free(p, a * 15f));
                var places = SemiFunc.LevelPointsGetAll().Where(p => p && !p.Truck).Select(p => p.transform.position).OrderByDescending(p => Mathf.Min(room(p), 2f) * 4f + Enumerable.Range(0, 36).Max(a => free(p, a * 10f))).ToList();
                var recorder = FindObjectOfType<AudioListener>().gameObject.AddComponent<Recorder>();
                AudioListener.volume = 1f;
                bool film = true;
                StartCoroutine(Frames(shots, () => film, clock));
                int number = 0;
                var used = new List<Vector3>();
                foreach (var name in ((string[])AccessTools.Property(kind, "Forms").GetValue(null)).Where(f => string.IsNullOrEmpty(chosen) || chosen.Contains(f)))
                {
                    if (parent) { parent.GetComponentInChildren<Enemy>(true).EnemyParent.Despawn(); Destroy(parent.gameObject); }
                    player.playerHealth.godMode = true;
                    player.playerHealth.health = 100;
                    only.Value = name;
                    var place = places.First(p => used.All(u => Vector3.Distance(u, p) > 6f));
                    used.Add(place);
                    float angle = Enumerable.Range(0, 36).Select(a => a * 10f).OrderByDescending(a => free(place, a)).First(), far = free(place, angle) - 0.4f, away = Mathf.Min(2.6f, far);
                    Action put = () =>
                    {
                        control.rb.position = control.transform.position = place + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * away + Vector3.up * 0.05f;
                        control.rb.velocity = Vector3.zero;
                    };
                    put();
                    yield return new WaitForSecondsRealtime(1f);
                    parent = REPOLib.Modules.Enemies.SpawnEnemy(setup, place, Quaternion.Euler(0f, angle, 0f)).First();
                    for (float since = Time.time; Time.time < since + 1.5f;) { put(); if (!parent.Spawned) since = Time.time; yield return null; }
                    foreach (var other in EnemyDirector.instance.enemiesSpawned) if (other && other != parent && other.Spawned) other.Despawn();
                    var body = parent.GetComponentInChildren(kind, true);
                    var t = Traverse.Create(body);
                    var mimic = parent.GetComponentInChildren(AccessTools.TypeByName("EchoMimic.Mimic"), true);
                    var look = Traverse.Create(mimic);
                    Func<string> now = () => t.Property("Now").GetValue().ToString();
                    parent.GetComponentInChildren<Enemy>(true).NavMeshAgent.Warp(place);
                    AccessTools.Method(mimic.GetType(), "Wear").Invoke(mimic, new object[] { _standIns[number] });
                    look.Method("IgnoreOriginal", 600f).GetValue();
                    foreach (var material in look.Field("_copy").Field("_materials").GetValue<List<Material>>())
                        if (material && material.HasProperty("_AlbedoColor") && material.name.ToLower().Contains("player")) material.SetColor("_AlbedoColor", colors[number]);
                    number++;
                    Action hold = () =>
                    {
                        put();
                        look.Field("_talkTimer").SetValue(30f);
                        look.Field("_greet").SetValue(null);
                        look.Field("_quietUntil").SetValue(Time.time + 9f);
                        CameraAim.Instance.AimTargetSet(body.transform.position + Vector3.up * (now() == "Calm" ? 0.9f : 1.2f), 0.2f, 9f, gameObject, 150);
                    };
                    Func<string, float> say = part =>
                    {
                        string file = Path.Combine(folder, name + "-" + part + ".wav");
                        if (!File.Exists(file)) return 0f;
                        var pcm = ReadWav(file).Select(v => v / 32768f).ToArray();
                        var clip = AudioClip.Create("EchoMimic en/trailer:0", pcm.Length, 1, 24000, false);
                        clip.SetData(pcm, 0);
                        look.Method("Say", new[] { typeof(AudioClip) }, new object[] { clip }).GetValue();
                        Log.LogInfo($"FILM {clock():0.000} say {name}-{part} {clip.length:0.00}");
                        return clip.length;
                    };
                    float until = Time.time + 2f;
                    while (Time.time < until) { hold(); yield return null; }
                    Log.LogInfo($"FILM {clock():0.000} scene {name} {far:0.0} m");
                    until = Time.time + 1f;
                    while (Time.time < until) { hold(); yield return null; }
                    until = Time.time + say("before") + 0.5f;
                    while (Time.time < until) { hold(); yield return null; }
                    t.Method("SetTarget", player).GetValue();
                    t.Method("BeginReveal").GetValue();
                    Log.LogInfo($"FILM {clock():0.000} change {name}");
                    while (now() == "Reveal") { hold(); yield return null; }
                    Log.LogInfo($"FILM {clock():0.000} hunt {name}");
                    say("after");
                    until = Time.time + 9f;
                    string was = "";
                    while (Time.time < until)
                    {
                        away = Mathf.Min(away + 1.7f * Time.deltaTime, far);
                        hold();
                        if (now() != was) Log.LogInfo($"FILM {clock():0.000} state {name} {was = now()}");
                        yield return null;
                    }
                    Log.LogInfo($"FILM {clock():0.000} end {name}");
                }
                film = false;
                yield return new WaitForSecondsRealtime(0.5f);
                Log.LogInfo($"FILM {recorder.First:0.000} sound {AudioSettings.outputSampleRate} {recorder.Channels}");
                lock (recorder.Data)
                {
                    var bytes = new byte[recorder.Data.Count * 4];
                    Buffer.BlockCopy(recorder.Data.ToArray(), 0, bytes, 0, bytes.Length);
                    File.WriteAllBytes(Path.Combine(shots, "sound.f32"), bytes);
                }
                AudioListener.volume = 0f;
                Log.LogInfo("TEST done");
            }

            private IEnumerator Frames(string folder, Func<bool> on, Func<double> clock)
            {
                Directory.CreateDirectory(folder);
                var times = new List<string>();
                double next = 0;
                while (on())
                {
                    yield return new WaitForEndOfFrame();
                    if (clock() < next) continue;
                    next = clock() + 0.036;
                    // The window may be covered or hidden, so the picture is taken before it gets there.
                    var main = RenderTextureMain.instance;
                    main.ChangeResolution(1280f, 720f, 1f);
                    var image = new Texture2D(main.renderTexture.width, main.renderTexture.height, TextureFormat.RGB24, false);
                    RenderTexture.active = main.renderTexture;
                    image.ReadPixels(new Rect(0, 0, image.width, image.height), 0, 0);
                    RenderTexture.active = null;
                    string file = $"f{times.Count:00000}.jpg";
                    times.Add($"{file} {clock():0.0000}");
                    var data = image.EncodeToJPG(90);
                    System.Threading.Tasks.Task.Run(() => File.WriteAllBytes(Path.Combine(folder, file), data));
                    Destroy(image);
                }
                File.WriteAllLines(Path.Combine(folder, "frames.txt"), times);
            }

            // The player stands in front of the mimic and looks at it, and it does not get bored.
            private IEnumerator Hold(Component mimic, Traverse look, Vector3 at, Func<bool> on)
            {
                while (on())
                {
                    var actor = look.Field("_actor");
                    actor.Field("_beside").SetValue(0f);
                    if (actor.Property("Now").GetValue().ToString() != "Company") actor.Method("Meet", PlayerAvatar.instance).GetValue();
                    actor.Field("_patience").SetValue(999f);
                    actor.Field("_nextUnder").SetValue(Time.time + 99f);
                    actor.Field("_nextUnseen").SetValue(Time.time + 99f);
                    look.Field("_talkTimer").SetValue(30f);
                    look.Field("_greet").SetValue(null);
                    var body = PlayerController.instance;
                    if (Vector3.Distance(body.transform.position, at) > 0.4f) body.rb.position = body.transform.position = at + Vector3.up * 0.1f;
                    CameraAim.Instance.AimTargetSet(mimic.transform.position + Vector3.up * 1.0f, 0.2f, 6f, mimic.gameObject, 100);
                    yield return null;
                }
            }

            // How the game's own enemies are put together.
            private void Dump()
            {
                foreach (var setup in EnemyDirector.instance.enemiesDifficulty1.Concat(EnemyDirector.instance.enemiesDifficulty2).Concat(EnemyDirector.instance.enemiesDifficulty3))
                    foreach (var part in setup.spawnObjects.Where(p => p != null).Take(1))
                    {
                        var prefab = part.Prefab;
                        var enemy = prefab ? prefab.GetComponentInChildren<Enemy>(true) : null;
                        if (!enemy) continue;
                        var body = prefab.GetComponentInChildren<EnemyRigidbody>(true);
                        var agent = prefab.GetComponentInChildren<UnityEngine.AI.NavMeshAgent>(true);
                        var health = prefab.GetComponentInChildren<EnemyHealth>(true);
                        Log.LogInfo($"DUMP {setup.name} path={part.ResourcePath} bundle={(part.Bundle ? part.Bundle.name : "-")} type={enemy.Type} health={(health ? health.health : 0)} mass={(body ? body.GetComponent<Rigidbody>().mass : 0f)} agent r={(agent ? agent.radius : 0f)} h={(agent ? agent.height : 0f)} v={(agent ? agent.speed : 0f)} on enemy: {string.Join(",", enemy.GetComponents<MonoBehaviour>().Select(c => c.GetType().Name))}");
                        if (body) foreach (var c in body.GetComponentsInChildren<Collider>(true)) Log.LogInfo($"DUMP    collider {c.name} {c.GetType().Name} {(c is CapsuleCollider k ? $"r={k.radius} h={k.height} {k.center}" : c is BoxCollider b ? $"{b.size} {b.center}" : "")} pos={c.transform.localPosition} scale={c.transform.lossyScale} trigger={c.isTrigger} layer={LayerMask.LayerToName(c.gameObject.layer)}");
                    }
                foreach (var name in (Environment.GetEnvironmentVariable("ECHO_TEST_TREE") ?? "Hunter").Split(','))
                {
                    var setup = EnemyDirector.instance.enemiesDifficulty1.Concat(EnemyDirector.instance.enemiesDifficulty2).Concat(EnemyDirector.instance.enemiesDifficulty3).FirstOrDefault(e => e.name.Contains(name));
                    if (setup) Tree(setup.spawnObjects[0].Prefab.transform, 0);
                }
                Log.LogInfo("TEST done");
            }

            private void Tree(Transform at, int depth)
            {
                Log.LogInfo($"TREE {new string(' ', depth * 2)}{at.name} [{string.Join(",", at.GetComponents<Component>().Where(c => c && !(c is Transform)).Select(c => c.GetType().Name))}] {at.localPosition} active={at.gameObject.activeSelf} layer={LayerMask.LayerToName(at.gameObject.layer)}");
                if (depth < 7) foreach (Transform child in at) Tree(child, depth + 1);
            }

            /// <summary>How long it stays next to a player before its voice breaks up.</summary>
            private IEnumerator Clock(PlayerAvatar player, Component mimic)
            {
                var actor = Traverse.Create(mimic).Field("_actor");
                Func<string> phase = () => actor.GetValue() == null ? "-" : actor.Property("Now").GetValue().ToString();
                Action<float> put = distance => PlayerController.instance.rb.position = PlayerController.instance.transform.position = mimic.transform.position + mimic.transform.forward * distance + Vector3.up * 0.3f;
                while (phase() == "-") yield return null;
                foreach (var scene in new[] { "stays", "stays", "goes away after 12 s", "a table", "a friend asks for something all the time" })
                {
                    actor.Method("Reset").GetValue();
                    actor.Field("_nextErrand").SetValue(Time.time + 200f);
                    actor.Field("_nextUnseen").SetValue(Time.time + 200f);
                    string seen = "";
                    float began = -1f, limit = Time.time + 90f;
                    bool left = false;
                    put(3f);
                    while (phase() != "Breaking" && Time.time < limit)
                    {
                        if (seen == "" || !seen.EndsWith(phase())) seen += " " + phase();
                        float distance = Vector3.Distance(player.transform.position, mimic.transform.position);
                        if (began < 0f && phase() != "Free" && distance < 8f) began = Time.time;
                        if (began < 0f && Time.frameCount % 120 == 0) put(3f);
                        float time = began < 0f ? 0f : Time.time - began;
                        if (scene[0] == 'g' && time > 12f && !left) { left = true; var home = mimic.transform.position; while (Time.time < began + 17f) { put(11f); yield return null; } PlayerController.instance.rb.position = PlayerController.instance.transform.position = home + Vector3.up * 0.3f; }
                        if (scene == "a table" && phase() == "Company") actor.Field("_nextUnder").SetValue(0f);
                        if (scene[0] == 'a' && scene[2] == 'f' && Time.frameCount % 200 == 0 && phase() != "Free") actor.Method("Asked", player, "wait").GetValue();
                        yield return null;
                    }
                    Log.LogInfo($"TEST clock, player {scene}: {phase()} after {Time.time - began:0.0} s,{seen}");
                }
                Log.LogInfo("TEST done");
            }

            /// <summary>The flashlight from three sides, then places to hide under.</summary>
            private IEnumerator Hiding(PlayerAvatar player, Component mimic)
            {
                var look = Traverse.Create(mimic);
                string folder = Environment.GetEnvironmentVariable("ECHO_TEST_SHOTS") ?? "";
                Func<string, string> file = name => folder == "" ? "" : Path.Combine(folder, name);
                Func<string> phase = () => look.Field("_actor").GetValue() == null ? "-" : look.Field("_actor").Property("Now").GetValue().ToString();
                Action near = () => PlayerController.instance.rb.position = PlayerController.instance.transform.position = mimic.transform.position + mimic.transform.forward * 3f + Vector3.up * 0.3f;
                while (phase() == "-") yield return null;
                // Copied again while the player holds a lit flashlight: that is where parts of it were left in the air.
                float limit = Time.realtimeSinceStartup + 20f;
                while (!player.flashlightController.LightActive && Time.realtimeSinceStartup < limit) yield return null;
                Log.LogInfo("TEST the player's flashlight is on: " + player.flashlightController.LightActive);
                look.Field("_copy").Method("Destroy").GetValue();
                AccessTools.Method(mimic.GetType(), "SetVictim").Invoke(mimic, new object[] { player });
                yield return new WaitForSecondsRealtime(0.5f);
                var light = look.Field("_copy").Field("_light").GetValue<GameObject>().transform;
                foreach (var part in light.GetComponentsInChildren<Renderer>(true))
                    Log.LogInfo($"TEST flashlight part {part.name} {part.GetType().Name} shadows={part.shadowCastingMode} on={part.enabled} {Vector3.Distance(part.transform.position, light.position):0.000} m from its place, size {part.bounds.size}, scale {part.transform.lossyScale}");
                var real = player.flashlightController;
                Log.LogInfo($"TEST real one: mesh {Vector3.Distance(real.mesh.transform.position, real.transform.position):0.000} m, shadow {Vector3.Distance(real.meshShadows.transform.position, real.transform.position):0.000} m");
                for (int n = 0; n < 3; n++)
                {
                    ShootFrom(light.position + Quaternion.Euler(0f, 60f * n - 60f, 0f) * mimic.transform.forward * 1.6f + Vector3.up * 0.3f, light.position, file($"light{n}.png"));
                    yield return new WaitForSecondsRealtime(0.3f);
                }
                var actor = look.Field("_actor");
                var agent = mimic.GetComponent<Enemy>().NavMeshAgent;
                var find = AccessTools.Method(actor.GetValue().GetType(), "FindUnder");
                int found = 0, all = 0;
                Vector3 good = Vector3.zero;
                var watch = new System.Diagnostics.Stopwatch();
                foreach (var point in SemiFunc.LevelPointsGetAll().Where(p => p && !p.Truck).Take(60))
                {
                    var before = mimic.transform.position;
                    mimic.transform.position = point.transform.position;
                    var result = new object[] { Vector3.zero, Vector3.zero };
                    watch.Start();
                    bool yes = (bool)find.Invoke(actor.GetValue(), result);
                    watch.Stop();
                    mimic.transform.position = before;
                    all++;
                    if (!yes) continue;
                    found++;
                    good = point.transform.position;
                    var at = (Vector3)result[0];
                    var from = (Vector3)result[1];
                    if (found <= 5) ShootFrom(from + (from - at).normalized * 1.5f + Vector3.up, at + Vector3.up * 0.3f, file($"place{found}.png"));
                }
                Log.LogInfo($"TEST places to hide near {found} of {all} points, {watch.ElapsedMilliseconds / (float)Mathf.Max(1, all):0.0} ms each");
                int hid = 0;
                for (int n = 0; n < 150 && hid < 2; n++)
                {
                    if (n == 0 && good != Vector3.zero) { agent.Warp(good); yield return new WaitForSecondsRealtime(1f); }
                    if (n % 6 == 0 && phase() != "Under") near();
                    actor.Field("_beside").SetValue(0f);
                    if (phase() == "Company") actor.Field("_nextUnder").SetValue(0f);
                    if (phase() == "Under")
                    {
                        hid++;
                        for (int t = 0; t < 24 && phase() == "Under"; t++)
                        {
                            var body = look.Field("_copy").Field("_body").GetValue<GameObject>().transform;
                            Log.LogInfo($"TEST hides: picture {Vector3.Distance(body.position, mimic.transform.position):0.0} m from the body, inside {actor.Property("Hidden").GetValue()}, to the place {Vector3.Distance(body.position, actor.Property("HidingPlace").GetValue<Vector3>()):0.0} m");
                            if (t % 2 == 0) ShootFrom(mimic.transform.position + (mimic.transform.position - body.position + Vector3.forward * 0.01f).normalized * 1.6f + Vector3.up * 0.9f, body.position + Vector3.up * 0.3f, file($"hide{hid}_{t:00}.png"));
                            yield return new WaitForSecondsRealtime(1f);
                        }
                        Log.LogInfo("TEST after hiding: " + phase());
                    }
                    yield return new WaitForSecondsRealtime(0.5f);
                }
                Log.LogInfo($"TEST hid {hid} times");
                Log.LogInfo("TEST done");
            }

            /// <summary>Goes through what the disguised mimic can do, with orders as if they had been spoken.</summary>
            private IEnumerator Act(PlayerAvatar player, Component mimic, Type type)
            {
                var look = Traverse.Create(mimic);
                var understood = AccessTools.Method(type, "Understood");
                Action<string> say = text =>
                {
                    look.Field("_replyTo").SetValue(player);
                    Log.LogInfo("TEST player says: " + text);
                    understood.Invoke(null, new object[] { player.steamID, text, "tr", false });
                };
                Action near = () => PlayerController.instance.rb.position = PlayerController.instance.transform.position = mimic.transform.position + mimic.transform.forward * 3f + Vector3.up * 0.3f;
                yield return new WaitForSecondsRealtime(4f);
                if (Environment.GetEnvironmentVariable("ECHO_TEST_STANDINS") == "1")
                {
                    StandIn(player, "Far", player.transform.position + Vector3.forward * 45f, false, 901);
                    StandIn(player, "Dead", player.transform.position + Vector3.right * 5f, true, 902);
                    foreach (var one in _standIns) mimic.GetComponent<Enemy>().PlayerAdded(one.photonView.ViewID);
                    Log.LogInfo("TEST new look: " + AccessTools.Method(type, "ChangeLook").Invoke(mimic, null));
                }
                if (look.Field("_actor").GetValue() != null) look.Field("_actor").Field("_nextErrand").SetValue(0f);
                float reached = 0f;
                string last = "";
                for (int t = 0; t < 110; t++)
                {
                    var actor = look.Field("_actor");
                    if (actor.GetValue() == null) { Log.LogInfo($"TEST no actor yet, state={look.Field("_body").Property("Now").GetValue()} copy={look.Field("_copy").GetValue() != null} victim={look.Field("_victim").GetValue()} active={mimic.gameObject.activeInHierarchy} revealed={look.Field("_revealed").GetValue()}"); yield return new WaitForSecondsRealtime(1f); continue; }
                    if (t == 0) actor.Field("_nextErrand").SetValue(0f);
                    var phase = actor.Property("Now").GetValue().ToString();
                    var carried = actor.Property("Carried").GetValue<PhysGrabObject>();
                    var victim = look.Field("_victim").GetValue<PlayerAvatar>();
                    if (Environment.GetEnvironmentVariable("ECHO_TEST_WAV") is string spoken && spoken != "") { if (t % 6 == 0 && phase != "Call") near(); if (t < 70) actor.Field("_beside").SetValue(0f); }
                    else if (t == 24) { near(); say("Buraya gelsene!"); }
                    else if (t == 30) say("Zıplasana bir!");
                    else if (t == 34) say("Eğil eğil!");
                    else if (t == 40) say("Feneri kapat.");
                    else if (t == 46) say("Neredesin?");
                    else if (t == 50) say("Ne buldun, göstersene?");
                    if (phase == "Call" && reached == 0f) reached = t;
                    if (reached > 0f && t == reached + 14f) near();
                    if (_standIns.Count > 0 && t == 36 && _standIns.Contains(victim)) { victim.isDisabled = false; _standIns[0].isDisabled = false; victim.transform.position = mimic.transform.position + Vector3.forward * 6f; Log.LogInfo("TEST the copied player comes close"); }
                    var body = look.Field("_copy").Field("_animator").GetValue<Animator>();
                    var velocity = mimic.GetComponent<Enemy>().NavMeshAgent.AgentVelocity.magnitude;
                    string line = $"state={look.Field("_body").Property("Now").GetValue()} phase={phase} looks={victim.playerName.Length}/{victim.steamID.Length} crouch={(body ? body.GetBool("Crouching") : false)} jumps={look.Field("_jumpsSeen").GetValue()} " +
                                  $"flags={look.Field("_flags").GetValue()} carried={(carried ? $"{Vector3.Distance(carried.centerPoint, mimic.transform.position):0.0} m away" : "-")}";
                    var voice = look.Field("_copy").Field("_voice").GetValue<AudioSource>();
                    Log.LogInfo($"TEST t={t} {(line == last ? "same" : line)} dist={Vector3.Distance(player.transform.position, mimic.transform.position):0} speed={velocity:0.0} says={(voice && voice.isPlaying ? voice.clip.name : "-")}");
                    last = line;
                    var beam = look.Field("_copy").Field("_beam").GetValue<LineRenderer>();
                    if (carried && beam) Log.LogInfo($"TEST beam on={beam.enabled} active={beam.gameObject.activeInHierarchy} color={beam.sharedMaterial.color} shader={beam.sharedMaterial.shader.name} width={beam.widthMultiplier}/{beam.widthCurve.Evaluate(0.5f)} from={beam.GetPosition(0)} to={beam.GetPosition(15)} gradient={beam.colorGradient.Evaluate(0.5f)}");
                    if (!string.IsNullOrEmpty(_shots) && t % 3 == 1) Shoot(mimic.transform, Path.Combine(_shots, $"act{t:000}.png"));
                    if (look.Field("_body").Property("Now").GetValue().ToString() == "Hunt") break;
                    yield return new WaitForSecondsRealtime(1f);
                }
                Log.LogInfo("TEST done");
            }

            /// <summary>Plays the part of the microphone: hands over 1.5 to 3 second phrases and reports talking.</summary>
            private IEnumerator Talk(PlayerAvatar player, string[] recordings)
            {
                var capture = AccessTools.TypeByName("EchoMimic.VoiceCapture");
                var takeType = AccessTools.Inner(capture, "Take");
                var queue = AccessTools.Field(capture, "Finished").GetValue(null);
                var heard = AccessTools.Method(AccessTools.TypeByName("EchoMimic.Mimic"), "Heard");
                foreach (var recording in recordings)
                {
                    var pcm = ReadWav(recording);
                    int at = 0;
                    for (int n = 0; at + 24000 < pcm.Length; n++)
                    {
                        int length = Math.Min(pcm.Length - at, 24000 * 3 / 2 + n % 3 * 18000);
                        heard.Invoke(null, new object[] { player, true });
                        yield return new WaitForSecondsRealtime(length / 24000f);
                        heard.Invoke(null, new object[] { player, false });
                        var take = Activator.CreateInstance(takeType, true);
                        Traverse.Create(take).Field("Data").SetValue(pcm.Skip(at).Take(length).Select(v => v / 32768f).ToList());
                        Traverse.Create(take).Field("Rate").SetValue(24000);
                        Traverse.Create(take).Field("Speech").SetValue(length / 24000f);
                        Traverse.Create(take).Field("Whole").SetValue(true);
                        AccessTools.Method(queue.GetType(), "Enqueue").Invoke(queue, new[] { take });
                        Log.LogInfo($"TEST said {length / 24000f:0.0} s");
                        at += length;
                        yield return new WaitForSecondsRealtime(2f);
                    }
                }
                Log.LogInfo("TEST finished talking");
            }

            private static void Shoot(Transform target, string path) =>
                ShootFrom(target.position + target.forward * 2.8f + Vector3.up * 1.3f, target.position + Vector3.up * 0.8f, path);

            private static void ShootFrom(Vector3 from, Vector3 to, string path)
            {
                if (string.IsNullOrEmpty(path)) return;
                var texture = new RenderTexture(640, 480, 24);
                var holder = new GameObject("shot");
                var camera = holder.AddComponent<Camera>();
                var lamp = holder.AddComponent<Light>();
                lamp.type = LightType.Point; lamp.range = 8f; lamp.intensity = 2f;
                holder.transform.position = from;
                holder.transform.LookAt(to);
                camera.nearClipPlane = 0.05f;
                camera.targetTexture = texture;
                camera.Render();
                RenderTexture.active = texture;
                var image = new Texture2D(640, 480, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, 640, 480), 0, 0);
                RenderTexture.active = null;
                File.WriteAllBytes(path, image.EncodeToPNG());
                Destroy(image);
                camera.targetTexture = null;
                texture.Release();
                Destroy(holder);
            }

            // Resamples to 24 kHz, first 25 seconds.
            private static short[] ReadWav(string path)
            {
                var bytes = File.ReadAllBytes(path);
                int rate = BitConverter.ToInt32(bytes, 24), at = 12;
                while (System.Text.Encoding.ASCII.GetString(bytes, at, 4) != "data") at += 8 + BitConverter.ToInt32(bytes, at + 4);
                int count = Math.Min(BitConverter.ToInt32(bytes, at + 4), bytes.Length - at - 8) / 2;
                var pcm = new short[Math.Min(600000, (int)((long)count * 24000 / rate))];
                for (int i = 0; i < pcm.Length; i++) pcm[i] = BitConverter.ToInt16(bytes, at + 8 + 2 * (int)((long)i * rate / 24000));
                return pcm;
            }
        }
    }
}
