using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace EchoMimic.AutoTest
{
    /// <summary>Act 16: how often it comes, how it leaves, that it runs from two players, blows, orbs and the wait at the truck.</summary>
    public partial class AutoTest
    {
        private partial class Runner
        {
            private int _failed;
            private void Check(string what, bool good) { if (!good) _failed++; Log.LogInfo($"TEST {(good ? "ok  " : "FAIL")} {what}"); }

            private IEnumerator Rounds(PlayerAvatar player, EnemyParent parent)
            {
                yield return Room(player);
                Draw();
                var mimic = parent.GetComponentInChildren<Mimic>(true);
                StartCoroutine(Only(parent));
                string parts = Environment.GetEnvironmentVariable("ECHO_TEST_PARTS") ?? "leaves";
                if (parts.Contains("leaves")) yield return Leaves(player, mimic);
                if (parts.Contains("knock")) yield return Lying(player, mimic);
                yield return Pair(player, mimic);
                yield return Flights(player, mimic);
                yield return Blow(player, mimic);
                yield return Knock(player, mimic);
                yield return Killed(player, mimic);
                for (int i = 0; i < 3; i++) yield return HomeOnce(mimic);
                var capture = Resources.FindObjectsOfTypeAll<VoiceCapture>()[0];
                capture._mimicVoice.Clear();
                capture._mimicVoice.Add(new Vector2(Time.time - 2f, Time.time - 1f));
                Check($"a mimic from the loudspeakers is noticed ({capture.Echo(Time.time - 2f, Time.time - 1f):0.0}, {capture.Echo(Time.time - 50f, Time.time - 49f):0.0})", capture.Echo(Time.time - 2f, Time.time - 1f) > 0.9f && capture.Echo(Time.time - 50f, Time.time - 49f) == 0f);
                Log.LogInfo($"TEST {_failed} failed");
                Log.LogInfo("TEST done");
                yield return new WaitForSecondsRealtime(2f);
            }

            private IEnumerator Pair(PlayerAvatar player, Mimic mimic)
            {
                Appear(mimic.Body);
                yield return new WaitForSecondsRealtime(1f);
                Plugin.TransformAfter.Value = 300f;
                float end;
                // Not behind a wall.
                var eyes = Mimic.Eyes(player);
                var side = new[] { player.transform.right, -player.transform.right, player.transform.forward, -player.transform.forward }.OrderByDescending(d => Physics.Raycast(eyes, d, out var wall, 4f, LayerMask.GetMask("Default")) ? wall.distance : 4f).First() * 1.5f;
                var far1 = Double(player, "bee", player.transform.position + Vector3.up * 200f, false, 904);
                var cat = Double(player, "cat", player.transform.position + side, false, 902);
                Check("it has not run from anybody yet", !mimic._actor._fled);
                // It looks like one of the two: it still runs, and does not just walk off.
                var near1 = SemiFunc.LevelPointsGetAll().Where(p => p && Vector3.Distance(p.transform.position, player.transform.position) < 14f && !Physics.Linecast(p.transform.position + Vector3.up * 1.2f, eyes, LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore) && !Physics.Linecast(p.transform.position + Vector3.up * 1.2f, eyes + side, LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore))
                    .OrderByDescending(p => Vector3.Distance(p.transform.position, player.transform.position)).FirstOrDefault();
                if (near1)
                {
                    mimic.Wear(cat);
                    mimic.Body.Enemy.EnemyTeleported(near1.transform.position);
                    end = Time.time + 20f;
                    while (!mimic._actor._fled && Time.time < end) { cat.transform.position = player.transform.position + side; yield return null; }
                    Check($"it also runs when it looks like one of the two (after {Time.time - end + 20f:0.0} s, {mimic.DistanceTo(player):0} m)", mimic._actor._fled && mimic._actor.Now == Actor.Phase.Flee);
                    Appear(mimic.Body);
                    yield return new WaitForSecondsRealtime(1f);
                    mimic._actor._fled = false;
                }
                // Two players side by side, and it looks like somebody else: it runs the first time only.
                mimic.Wear(far1);
                var place1 = NearestPoint(player);
                mimic.Body.Enemy.EnemyTeleported(place1.transform.position);
                mimic._actor._beside = 0f; // the time next to the player so far, or it transforms before it sees them
                mimic._actor.Drop();
                end = Time.time + 40f;
                while (mimic._actor.Now != Actor.Phase.Flee && Time.time < end) { cat.transform.position = player.transform.position + side; Send(mimic, player); yield return null; }
                float near = mimic.DistanceTo(player), far = near;
                Check($"two players together: it runs away (from {near:0} m)", mimic._actor.Now == Actor.Phase.Flee);
                end = Time.time + 35f;
                float ran = Time.time;
                while (mimic._actor.Now == Actor.Phase.Flee && Time.time < end) { far = Mathf.Max(far, mimic.DistanceTo(player)); yield return null; }
                Check($"and stops after {Time.time - ran:0} s, {far:0} m away", mimic._actor.Now != Actor.Phase.Flee && far > near + 5f);
                Check("after that the others do not matter", mimic._actor.Alone());
                Check("it looks like one of the two", mimic.Copies(player) || mimic.Copies(cat));
                Check("and does not avoid that one", !mimic.OriginalIsClose(1000f));
                bool again = false;

                Plugin.TransformAfter.Value = 5f;
                end = Time.time + 90f;
                while (!mimic.Body.Revealed && Time.time < end) { again |= mimic._actor.Now == Actor.Phase.Flee; Send(mimic, player); yield return null; }
                Check($"it transforms next to both players, {Vector3.Distance(cat.transform.position, player.transform.position):0.0} m apart", mimic.Body.Revealed && !again);
                Plugin.TransformAfter.Value = 20f;
                GameDirector.instance.PlayerList.Remove(cat);
                GameDirector.instance.PlayerList.Remove(far1);
                Destroy(cat.transform.parent.gameObject);
                Destroy(far1.transform.parent.gameObject);
            }

            /// <summary>Which enemies the game picks: a mimic for sure on the first level, later like any other big monster.</summary>
            private void Draw()
            {
                var director = EnemyDirector.instance;
                var run = RunManager.instance;
                Check($"the first level has a mimic ({director.enemyList.Count} enemies, level {run.levelsCompleted + 1})", run.levelsCompleted == 0 && director.enemyList.Count(e => e == EnemyBuilder.Setup) == 1);
                Check("it is in the draw once", director.enemiesDifficulty3.Count(e => e == EnemyBuilder.Setup) == 1 && !director.enemiesDifficulty1.Contains(EnemyBuilder.Setup) && !director.enemiesDifficulty2.Contains(EnemyBuilder.Setup));
                var list = director.enemyList.ToList();
                var spawned = run.enemiesSpawned.ToList();
                int level = run.levelsCompleted, total = director.totalAmount;
                float despawn = director.despawnedTimeMultiplier;
                const int rounds = 2000;
                foreach (int n in new[] { 0, 1, 4, 9 })
                {
                    run.levelsCompleted = n;
                    int with = 0;
                    var big = new Dictionary<string, int>();
                    for (int i = 0; i < rounds; i++)
                    {
                        director.enemyList.Clear();
                        run.enemiesSpawned.Clear();
                        director.AmountSetup();
                        if (director.enemyList.Contains(EnemyBuilder.Setup)) with++;
                        foreach (var enemy in director.enemyList.Where(e => e && director.enemiesDifficulty3.Contains(e))) big[enemy.name] = (big.TryGetValue(enemy.name, out int count) ? count : 0) + 1;
                    }
                    int mine = big.TryGetValue(EnemyBuilder.Setup.name, out int own) ? own : 0;
                    var others = big.Where(b => b.Key != EnemyBuilder.Setup.name).Select(b => b.Value).ToList();
                    Log.LogInfo($"TEST level {n + 1}: mimic in {100f * with / rounds:0} % of the levels; big ones: {string.Join(", ", big.OrderByDescending(b => b.Value).Select(b => b.Key + " " + b.Value))}");
                    if (n == 0) Check("every first level has one", with == rounds);
                    else Check($"level {n + 1}: as often as another big monster ({mine}, others {(others.Count == 0 ? 0 : others.Average()):0})", with < rounds && (others.Count == 0 ? mine == 0 : mine > others.Min() * 0.8f && mine < others.Max() * 1.2f));
                }
                run.levelsCompleted = 4;
                var share = new Dictionary<int, float>();
                foreach (int rate in new[] { 0, 50, 100, 200 })
                {
                    Plugin.SpawnRate.Value = rate;
                    int mimics = 0, all = 0;
                    for (int i = 0; i < rounds * 2; i++)
                    {
                        director.enemyList.Clear();
                        run.enemiesSpawned.Clear();
                        director.AmountSetup();
                        mimics += director.enemyList.Count(e => e == EnemyBuilder.Setup);
                        all += director.enemyList.Count(e => director.enemiesDifficulty3.Contains(e));
                    }
                    share[rate] = 100f * mimics / Mathf.Max(1, all);
                }
                Plugin.SpawnRate.Value = 100;
                Check($"SpawnRate 0, 50, 100, 200: {share[0]:0.0}, {share[50]:0.0}, {share[100]:0.0}, {share[200]:0.0} % of the big ones", share[0] == 0f && Mathf.Abs(share[50] / share[100] - 0.5f) < 0.15f && Mathf.Abs(share[200] / share[100] - 2f) < 0.4f);
                run.levelsCompleted = level;
                run.enemiesSpawned.Clear();
                run.enemiesSpawned.AddRange(spawned);
                director.enemyList.Clear();
                director.enemyList.AddRange(list);
                director.totalAmount = total;
                director.despawnedTimeMultiplier = despawn;
            }

            /// <summary>
            /// When the game takes a monster away, nothing of it stays: no body, no sound, no blow. Next to a door, as host and,
            /// with only the messages that a joined player gets, as one of the others.
            /// </summary>
            private IEnumerator Leaves(PlayerAvatar player, Mimic mimic)
            {
                var body = mimic.Body;
                var parent = body.Enemy.EnemyParent;
                string chosen = Plugin.OnlyForm.Value;
                var door = FindObjectsByType<PhysGrabHinge>(FindObjectsSortMode.None).OrderBy(d => Vector3.Distance(d.transform.position, player.transform.position)).FirstOrDefault();
                foreach (var form in MimicEnemy.Forms)
                {
                    Plugin.OnlyForm.Value = form;
                    foreach (bool host in new[] { true, false })
                    {
                        Appear(body);
                        parent.SpawnedTimer = 600f;
                        yield return new WaitForSecondsRealtime(0.5f);
                        if (door) body.Enemy.EnemyTeleported(door.transform.position);
                        yield return new WaitForSecondsRealtime(0.5f);
                        if (host) body.Enter(MimicEnemy.State.Reveal);
                        else body.Receive((byte)MimicEnemy.State.Reveal, body.Form, 4, player, 0f);
                        yield return new WaitForSecondsRealtime(2f);
                        var monster = body._monster;
                        bool there = Shown(monster);
                        if (host) { body.Enemy.CurrentState = EnemyState.Despawn; body._goneAt = Time.time - 1f; }
                        else AccessTools.Method(typeof(EnemyParent), "DespawnRPC").Invoke(parent, new object[] { default(Photon.Pun.PhotonMessageInfo) });
                        yield return new WaitForSecondsRealtime(1f);
                        bool sound = monster.GetComponentsInChildren<AudioSource>(true).Any(a => a.isPlaying);
                        Check($"{form}, {(host ? "host" : "joined")}: there {there}, gone {!parent.Spawned}, still visible {Shown(monster)}, still heard {sound}", there && !parent.Spawned && !Shown(monster) && !sound);
                        monster.Hide();
                    }
                }
                Plugin.OnlyForm.Value = chosen;
                Appear(body);
                Check("it can come back", parent.Spawned && !body.Revealed && body.Now == MimicEnemy.State.Calm);
            }

            // As the game's SpawnRPC and OnSpawn do it, without the search for a free place, which often fails here.
            private static void Appear(MimicEnemy body)
            {
                var parent = body.Enemy.EnemyParent;
                parent.EnableObject.SetActive(false);
                body.Enemy.Health.OnSpawn();
                parent.Spawned = true;
                parent.SpawnedTimer = 600f;
                parent.EnableObject.SetActive(true);
                body.Enemy.CurrentState = EnemyState.Roaming;
                body.Revealed = false;
                body.Now = MimicEnemy.State.Calm;
                body.Form = (byte)Mathf.Max(0, Array.IndexOf(MimicEnemy.Forms, Plugin.OnlyForm.Value));
                body._mimic.OnSpawn();
            }

            private static string InTheWay(Mimic mimic)
            {
                var at = mimic.Body.Anchor.position;
                var own = mimic.GetComponent<Enemy>().EnemyParent.transform;
                return string.Join(", ", Physics.OverlapCapsule(at + Vector3.up * 0.1f, at + Vector3.up * 1.2f, 0.55f, ~0, QueryTriggerInteraction.Ignore).Where(c => !c.transform.IsChildOf(own))
                    .Select(c => (c.transform.parent ? c.transform.parent.name + "/" : "") + c.name + ":" + LayerMask.LayerToName(c.gameObject.layer)).Distinct().Take(6));
            }

            /// <summary>From many places: it gets out of sight and changes its look.</summary>
            private IEnumerator Flights(PlayerAvatar player, Mimic mimic)
            {
                var cat = Double(player, "cat", player.transform.position + player.transform.right * 1.5f, false, 902);
                var far = Double(player, "far", player.transform.position + Vector3.up * 200f, false, 903);
                for (int i = 0; i < 8; i++)
                {
                    Appear(mimic.Body);
                    yield return new WaitForSecondsRealtime(0.5f);
                    var points = SemiFunc.LevelPointGetWithinDistance(player.transform.position, 2f, 9f);
                    if (points != null && points.Count > 0) mimic.Body.Enemy.EnemyTeleported(points[UnityEngine.Random.Range(0, points.Count)].transform.position);
                    mimic.Wear(far);
                    mimic._actor._fled = false;
                    mimic._actor._witnesses.Clear();
                    mimic._actor._witnesses.AddRange(new[] { player, cat });
                    mimic._actor.Run();
                    float began = Time.time;
                    float note = 0f;
                    while ((mimic._actor.Now == Actor.Phase.Flee || mimic._actor._changeLater) && Time.time < began + 60f)
                    {
                        if (Time.time > note) { note = Time.time + 2f; Log.LogInfo($"TEST way {mimic._actor.Now}, at {mimic.transform.position}, body {mimic.Body.Anchor.position}, to {mimic._actor._spot}, {mimic.DistanceTo(player):0} m, seen {mimic.SomebodySees(22f)}, speed {mimic.Body.Enemy.NavMeshAgent.Agent.velocity.magnitude:0.0}, player {player.transform.position}, in the way: {InTheWay(mimic)}"); }
                        yield return null;
                    }
                    Check($"flight {i}: another look after {Time.time - began:0} s, {mimic.DistanceTo(player):0} m away", mimic.Copies(player) || mimic.Copies(cat));
                }
                GameDirector.instance.PlayerList.Remove(cat);
                GameDirector.instance.PlayerList.Remove(far);
                Destroy(cat.transform.parent.gameObject);
                Destroy(far.transform.parent.gameObject);
            }

            /// <summary>What a dead one leaves, and what the game's orbs are worth.</summary>
            private IEnumerator Killed(PlayerAvatar player, Mimic mimic)
            {
                var assets = AssetManager.instance;
                foreach (var (name, orb) in new[] { ("small", assets.enemyValuableSmall), ("medium", assets.enemyValuableMedium), ("big", assets.enemyValuableBig) })
                {
                    var value = orb.GetComponent<ValuableObject>().valuePreset;
                    Log.LogInfo($"TEST orb {name}: {orb.name}, {value.valueMin} to {value.valueMax}");
                }
                Appear(mimic.Body);
                var parent = mimic.Body.Enemy.EnemyParent;
                yield return new WaitForSecondsRealtime(1f);
                AccessTools.Field(typeof(EnemyParent), "valuableSpawnTimer").SetValue(parent, 10f);
                var before = FindObjectsByType<ValuableObject>(FindObjectsSortMode.None).ToList();
                mimic.Body.Enemy.Health.Hurt(99999, Vector3.up);
                yield return new WaitForSecondsRealtime(3f);
                var left = FindObjectsByType<ValuableObject>(FindObjectsSortMode.None).Where(v => !before.Contains(v)).ToList();
                Check($"it leaves two orbs: {string.Join(", ", left.Select(v => v.name + " " + v.dollarValueOriginal))}", !parent.Spawned && left.Count == 2 && left.Count(v => v.name.StartsWith(assets.enemyValuableMedium.name)) == 1 && left.Count(v => v.name.StartsWith(assets.enemyValuableSmall.name)) == 1);
                Check("it is still one of the big monsters", parent.difficulty == EnemyParent.Difficulty.Difficulty3);
            }

            /// <summary>Everything is collected: it goes to the truck and waits there.</summary>
            private IEnumerator HomeOnce(Mimic mimic)
            {
                Appear(mimic.Body);
                var places = SemiFunc.LevelPointsGetAll().Where(p => p && !p.Truck).ToList();
                mimic.Body.Enemy.EnemyTeleported(places[UnityEngine.Random.Range(0, places.Count)].transform.position);
                yield return new WaitForSecondsRealtime(1f);
                int chance = Plugin.TruckChance.Value;
                Plugin.TruckChance.Value = 100;
                mimic._actor._truck = mimic._actor._waiting = false;
                RoundDirector.instance.allExtractionPointsCompleted = true;
                float end = Time.time + 170f;
                float note = 0f;
                while (!mimic._actor._waiting && Time.time < end)
                {
                    if (Time.time > note) { note = Time.time + 5f; Log.LogInfo($"TEST way {mimic._actor.Now}, at {mimic.transform.position}, body {mimic.Body.Anchor.position}, agent {mimic.Body.Enemy.NavMeshAgent.Agent.nextPosition}, speed {mimic.Body.Enemy.NavMeshAgent.Agent.velocity.magnitude:0.0}, stunned {mimic.Body.Enemy.IsStunned()}, {mimic.Body.Now}"); }
                    yield return null;
                }
                var truck = LevelGenerator.Instance.LevelPathTruck.transform.position;
                Log.LogInfo($"TEST truck {truck}, spot {mimic._actor._spot}, mimic {mimic.transform.position}, body {mimic.Body.Anchor.position}, waiting after {Time.time - end + 170f:0} s");
                // Now and then its body hangs on the edge of the ramp too far away. Then it has to give up instead of walking on the spot.
                bool there = mimic._actor.Now == Actor.Phase.Truck && mimic._actor._waiting;
                Check($"it waits at the truck or gives up ({(there ? "waits" : "gave up")}, {mimic._actor.Now}, {Vector3.Distance(truck, mimic.transform.position):0.0} m)", (there || mimic._actor.Now != Actor.Phase.Truck) && !mimic.Body.Revealed);
                RoundDirector.instance.allExtractionPointsCompleted = false;
                Plugin.TruckChance.Value = chance;
            }

            private static bool Shown(Component monster) => monster && monster.GetComponentsInChildren<Renderer>().Any(r => r.enabled && !(r is ParticleSystemRenderer));

            /// <summary>Medium and heavy objects knock it down, light ones do not. In disguise it falls first and changes after that.</summary>
            private IEnumerator Knock(PlayerAvatar player, Mimic mimic)
            {
                var things = FindObjectsOfType<ValuableObject>().Where(v => v.physAttributePreset && v.GetComponent<PhysGrabObject>() && !v.name.Contains("Potion")).ToList(); // potions have effects of their own
                Log.LogInfo("TEST weights " + string.Join(", ", things.GroupBy(v => v.volumeType + " " + v.physAttributePreset.mass).OrderBy(g => g.Key).Select(g => g.Key + " x" + g.Count())));
                foreach (bool revealed in new[] { false, true })
                    foreach (bool heavy in new[] { false, true })
                    {
                        var thing = things.Where(v => v && heavy == v.physAttributePreset.mass >= 2f && v.volumeType <= ValuableVolume.Type.Big).OrderByDescending(v => heavy ? -v.physAttributePreset.mass : v.physAttributePreset.mass).FirstOrDefault();
                        if (!thing) { Log.LogInfo($"TEST no {(heavy ? "heavy" : "light")} object here"); continue; }
                        things.Remove(thing);
                        float mass = thing.physAttributePreset.mass;
                        string what = $"{(revealed ? "monster" : "disguise")}, {thing.name} {mass}";
                        Appear(mimic.Body);
                        yield return new WaitForSecondsRealtime(1f);
                        if (revealed)
                        {
                            mimic.Body.Struck(player);
                            float limit = Time.time + 25f;
                            while (mimic.Body.Now != MimicEnemy.State.Hunt && Time.time < limit) yield return null;
                        }
                        var body = mimic.Body.Enemy.Rigidbody.physGrabObject;
                        var grab = thing.GetComponent<PhysGrabObject>();
                        bool down = false, hit = false;
                        float tilt = 0f;
                        int health = mimic.Body.Enemy.Health.healthCurrent;
                        for (int go = 0; go < 6 && !hit; go++)
                        {
                            var side = mimic.Body.Anchor.forward;
                            if (Physics.Raycast(body.centerPoint, side, 2.2f, LayerMask.GetMask("Default"))) side = -side;
                            grab.Teleport(body.centerPoint + side * 2f + Vector3.up * 0.3f, thing.transform.rotation);
                            yield return new WaitForSecondsRealtime(0.4f);
                            if (!thing) break;
                            grab.lastPlayerGrabbing = player;
                            grab.grabbedTimer = 3f;
                            grab.rb.position = body.centerPoint + side * 1.8f + Vector3.up * 0.3f;
                            grab.rb.linearVelocity = -side * 11f;
                            float until = Time.time + 1.2f;
                            while (Time.time < until && !hit) { hit = mimic.Body.Enemy.Health.healthCurrent < health; yield return null; }
                        }
                        bool early = false;
                        float end = Time.time + 1.6f, picture = Time.time + 1f;
                        while (hit && Time.time < end)
                        {
                            down |= mimic.Body.Enemy.IsStunned();
                            early |= !revealed && down && mimic.Body.Enemy.IsStunned() && mimic.Body.Revealed;
                            tilt = Mathf.Max(tilt, Vector3.Angle(Vector3.up, mimic.Body.Anchor.up));
                            if (Time.time > picture && down && Environment.GetEnvironmentVariable("ECHO_TEST_SHOTS") is string where)
                            {
                                picture = float.MaxValue;
                                var from = Enumerable.Range(0, 12).Select(n => Quaternion.Euler(0f, n * 30f, 0f) * new Vector3(0f, 1.4f, 2.4f)).OrderBy(v => Physics.SphereCastAll(body.centerPoint, 0.3f, v, 2.8f).Count(h => !h.collider.isTrigger && h.rigidbody != body.rb)).First();
                                ShootClose(body.centerPoint + from, body.centerPoint, System.IO.Path.Combine(where, $"knock-{(revealed ? mimic.Body.Form.ToString() : "disguise")}.png"));
                            }
                            yield return null;
                        }
                        Check($"an object hits it ({what})", hit);
                        if (!hit) continue;
                        Check($"{(heavy ? "it falls" : "it does not fall")} ({what}, {tilt:0} degrees)", down == heavy && (!heavy || tilt > 35f));
                        if (revealed) continue;
                        Check("it does not change while it lies there", !early);
                        end = Time.time + 8f;
                        while (!mimic.Body.Revealed && Time.time < end) yield return null;
                        Check("it changes after that", mimic.Body.Revealed);
                    }
            }

            /// <summary>Pictures of every monster while it is knocked down.</summary>
            private IEnumerator Lying(PlayerAvatar player, Mimic mimic)
            {
                foreach (var form in MimicEnemy.Forms)
                {
                    Plugin.OnlyForm.Value = form;
                    Appear(mimic.Body);
                    yield return new WaitForSecondsRealtime(0.5f);
                    mimic.Body.Struck(player);
                    float limit = Time.time + 25f;
                    while (mimic.Body.Now != MimicEnemy.State.Hunt && Time.time < limit) yield return null;
                    var body = mimic.Body.Enemy.Rigidbody.physGrabObject;
                    yield return new WaitForSecondsRealtime(0.6f);
                    Log.LogInfo($"TEST before: timer {mimic.Body.Enemy.StateStunned.stunTimer}, off {mimic.Body.Enemy.StateStunned.overrideDisableTimer}, teleported {mimic.Body.Enemy.TeleportedTimer}, waited {Time.time - limit + 25f:0.0}, {mimic.Body.Now}");
                    mimic.Body.Enemy.StateStunned.Set(3f);
                    yield return new WaitForSecondsRealtime(0.1f);
                    body.rb.AddTorque(mimic.Body.Anchor.right * 6f, ForceMode.VelocityChange);
                    yield return new WaitForSecondsRealtime(1.5f);
                    Log.LogInfo($"TEST stun {form}: timer {mimic.Body.Enemy.StateStunned.stunTimer}, off {mimic.Body.Enemy.StateStunned.overrideDisableTimer}, teleported {mimic.Body.Enemy.TeleportedTimer}, waited {Time.time - limit + 25f:0.0}, state {mimic.Body.Enemy.CurrentState}");
                    Check($"{form} lies ({Vector3.Angle(Vector3.up, mimic.Body.Anchor.up):0} degrees, {mimic.Body.Now})", mimic.Body.Now == MimicEnemy.State.Stunned);
                    if (!(Environment.GetEnvironmentVariable("ECHO_TEST_SHOTS") is string where)) continue;
                    yield return new WaitForEndOfFrame();
                    var from = Enumerable.Range(0, 12).Select(n => Quaternion.Euler(0f, n * 30f, 0f) * new Vector3(0f, 1.6f, 3f)).OrderBy(v => Physics.SphereCastAll(body.centerPoint, 0.3f, v, 3.4f).Count(h => !h.collider.isTrigger && h.rigidbody != body.rb)).First();
                    ShootClose(body.centerPoint + from, body.centerPoint, System.IO.Path.Combine(where, $"{form}-a.png"));
                    mimic.Body._monster.transform.rotation = Quaternion.Euler(0f, mimic.Body.Anchor.eulerAngles.y, 0f);
                    ShootClose(body.centerPoint + from, body.centerPoint, System.IO.Path.Combine(where, $"{form}-b.png"));
                }
                Plugin.OnlyForm.Value = "random";
            }

            private static void ShootClose(Vector3 from, Vector3 to, string path)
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
                System.IO.File.WriteAllBytes(path, image.EncodeToPNG());
                Destroy(image);
                camera.targetTexture = null;
                texture.Release();
                Destroy(holder);
            }

            /// <summary>Who hits it finds out. A trap or another monster does not.</summary>
            private IEnumerator Blow(PlayerAvatar player, Mimic mimic)
            {
                Appear(mimic.Body);
                yield return new WaitForSecondsRealtime(1f);
                var holder = new GameObject("hit");
                holder.SetActive(false);
                var hit = holder.AddComponent<HurtCollider>();
                hit.enemyDamage = 1;
                hit.enemyKill = false;
                var strike = AccessTools.Method(typeof(HurtCollider), "EnemyHurt");
                strike.Invoke(hit, new object[] { mimic.Body.Enemy });
                yield return new WaitForSecondsRealtime(1f);
                Check("a blow that is not a player's does not expose it", !mimic.Body.Revealed);
                hit.playerCausingHurt = player;
                strike.Invoke(hit, new object[] { mimic.Body.Enemy });
                float end = Time.time + 6f;
                while (!mimic.Body.Revealed && Time.time < end) yield return null;
                Check($"a player's blow exposes it ({Time.time - end + 6f:0.0} s)", mimic.Body.Revealed && mimic.Body.Target == player);
                Destroy(holder);

                var weapon = new GameObject("weapon");
                weapon.SetActive(false);
                var melee = weapon.AddComponent<ItemMelee>();
                var edge = weapon.AddComponent<HurtCollider>();
                edge.playerDamage = 0;
                AccessTools.Field(typeof(ItemMelee), "hurtCollider").SetValue(melee, edge);
                melee.swingLogicOnly = true;
                melee.ActivateHitbox();
                Check($"the mod changes nothing about a blow to a friend ({edge.playerDamage})", edge.playerDamage == 0);
                Destroy(weapon);

                int before = Plugin.MonsterDamage.Value;
                Plugin.MonsterDamage.Value = 50;
                Check("half the damage", Rules.Scaled(30) == 15 && Rules.Scaled(1) == 1);
                Plugin.MonsterDamage.Value = 0;
                Check("no damage", Rules.Scaled(30) == 0);
                Plugin.MonsterDamage.Value = before;
                Check("the usual damage", Rules.Scaled(30) == 30);
            }

            /// <summary>The level's own enemies, among them a second mimic, would mix up the results. The one that is tested stays.</summary>
            private IEnumerator Only(EnemyParent parent)
            {
                while (parent)
                {
                    foreach (var other in EnemyDirector.instance.enemiesSpawned.ToList()) if (other && other != parent && other.Spawned) other.Despawn();
                    parent.SpawnedTimer = 600f;
                    yield return new WaitForSecondsRealtime(0.5f);
                }
            }

            private PlayerAvatar Double(PlayerAvatar player, string name, Vector3 at, bool dead, int view)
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
                return copy;
            }

            private static void Send(Mimic mimic, PlayerAvatar player)
            {
                if (mimic._actor != null && (mimic._actor.Now == Actor.Phase.Free || mimic._actor.Now == Actor.Phase.Errand)) mimic._actor.Meet(player);
            }
        }
    }
}
