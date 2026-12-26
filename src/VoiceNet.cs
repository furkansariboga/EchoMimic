using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using REPOLib.Modules;
using UnityEngine;

namespace EchoMimic
{
    /// <summary>
    /// Network messages. Voice samples travel player to host, finished lines travel host to everyone,
    /// both in small pieces so they do not disturb the game's own traffic.
    /// </summary>
    internal class VoiceNet : MonoBehaviour
    {
        private const int PieceSize = 6000;
        private const int MaxPieces = 64;
        private const float PieceInterval = 0.5f; // 12 KB per second at most
        private const float AnswerInterval = 0.1f; // a player waits for an answer
        private const int LineBits = 24000, SampleBits = 48000; // per second; the voice sample is what the copy is made from
        private const byte Reference = 0, Line = 1, Phrase = 2, Question = 3;

        internal static VoiceNet Instance;

        /// <summary>Finished lines and real phrases, by player and line id.</summary>
        internal readonly Dictionary<string, Dictionary<string, AudioClip>> Clips = new Dictionary<string, Dictionary<string, AudioClip>>();

        private class Incoming { internal byte[][] Pieces; internal int Missing; }

        private struct Piece { internal object[] Content; internal RaiseEventOptions To; }

        private readonly Dictionary<string, Incoming> _incoming = new Dictionary<string, Incoming>();
        private readonly Queue<Piece> _outgoing = new Queue<Piece>(), _urgent = new Queue<Piece>();
        private NetworkedEvent _data, _disguise, _speak, _talking, _pose, _state, _forget;
        // Packing and unpacking take some milliseconds, so other threads do them. Update takes the results in the order of the requests.
        private readonly Queue<(Task<byte[]> Work, Action<byte[]> Then)> _packing = new Queue<(Task<byte[]>, Action<byte[]>)>();
        private readonly Queue<(Task<short[]> Work, Action<short[]> Then)> _unpacking = new Queue<(Task<short[]>, Action<short[]>)>();
        private float _timer;
        private string _room;

        // Host only: every finished line as it was sent, for players who join later.
        private struct Made { internal string Player, Line; internal byte[] Bytes; }
        private readonly List<Made> _made = new List<Made>();
        private readonly Dictionary<int, int> _caughtUp = new Dictionary<int, int>(); // actor number, lines of _made they were sent

        private readonly Dictionary<string, int> _owners = new Dictionary<string, int>(); // steam id, actor number
        private float _rollCall;

        private void Awake()
        {
            Instance = this;
            _data = new NetworkedEvent("EchoMimic.Data", OnData);
            _disguise = new NetworkedEvent("EchoMimic.Disguise", OnDisguise);
            _speak = new NetworkedEvent("EchoMimic.Speak", OnSpeak);
            _talking = new NetworkedEvent("EchoMimic.Talking", OnTalking);
            _pose = new NetworkedEvent("EchoMimic.Pose", OnPose);
            _state = new NetworkedEvent("EchoMimic.State", OnState);
            _forget = new NetworkedEvent("EchoMimic.Forget", OnForget);
            _rules = new NetworkedEvent("EchoMimic.Rules", OnRules);
        }

        private void Update()
        {
            string room = PhotonNetwork.InRoom ? PhotonNetwork.CurrentRoom.Name : null;
            if (room != _room)
            {
                _room = room;
                Forget();
            }
            if (room != null) RollCall();
            Finish(_packing);
            Finish(_unpacking);
            _timer -= Time.unscaledDeltaTime;
            if (_timer > 0f) return;
            if (_outgoing.Count + _urgent.Count == 0) CatchUp();
            if (_outgoing.Count + _urgent.Count == 0) return;
            _timer = _urgent.Count > 0 ? AnswerInterval : PieceInterval;
            var piece = _urgent.Count > 0 ? _urgent.Dequeue() : _outgoing.Dequeue();
            _data.RaiseEvent(piece.Content, piece.To, SendOptions.SendReliable);
        }

        private static void Finish<T>(Queue<(Task<T> Work, Action<T> Then)> queue)
        {
            while (queue.Count > 0 && queue.Peek().Work.IsCompleted)
            {
                var (work, then) = queue.Dequeue();
                if (work.IsFaulted) Plugin.Log.LogWarning("Dropped a bad voice packet: " + work.Exception.InnerException?.Message);
                else then(work.Result);
            }
        }

        private void Forget()
        {
            _packing.Clear();
            _unpacking.Clear();
            foreach (var lines in Clips.Values)
                foreach (var clip in lines.Values) Destroy(clip);
            Clips.Clear();
            _incoming.Clear();
            _outgoing.Clear();
            _urgent.Clear();
            _made.Clear();
            _caughtUp.Clear();
            _owners.Clear();
            LinePicker.Forget();
            VoiceEngine.Instance?.Stop();
        }

        private NetworkedEvent _rules;
        private float _nextRules;

        /// <summary>Host only: now and then, so that players who join later know it, too.</summary>
        private void SendRules()
        {
            if (!PhotonNetwork.IsMasterClient || Time.unscaledTime < _nextRules) return;
            _nextRules = Time.unscaledTime + 10f;
            _rules.RaiseEvent(new object[] { Rules.MonsterDamage }, NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        private void OnRules(EventData e)
        {
            if (FromHost(e) && e.CustomData is object[] c && c.Length == 1 && c[0] is int monster) Rules.Receive(monster);
        }

        /// <summary>Learns who is in the room, and drops the voice of everybody who has left.</summary>
        private void RollCall()
        {
            _rollCall -= Time.unscaledDeltaTime;
            if (_rollCall > 0f) return;
            _rollCall = 1f;
            if (!GameDirector.instance) return;
            foreach (var player in SemiFunc.PlayerGetAll())
                if (player && !string.IsNullOrEmpty(player.steamID) && player.photonView && player.photonView.Owner != null) _owners[player.steamID] = player.photonView.OwnerActorNr;
            if (!SemiFunc.IsMultiplayer()) return;
            SendRules();
            var here = new HashSet<int>();
            foreach (var one in PhotonNetwork.PlayerList) here.Add(one.ActorNumber);
            foreach (var gone in _owners.Where(o => !here.Contains(o.Value)).Select(o => o.Key).ToList())
            {
                _owners.Remove(gone);
                Drop(gone);
            }
            if (!PhotonNetwork.IsMasterClient) return;
            foreach (int actor in _caughtUp.Keys.Where(a => !here.Contains(a)).ToList()) _caughtUp.Remove(actor);
            foreach (int actor in here)
                if (actor != PhotonNetwork.LocalPlayer.ActorNumber && !_caughtUp.ContainsKey(actor)) _caughtUp[actor] = _made.Count > 0 ? 0 : int.MaxValue;
        }

        // Host only: one old line for one late player, whenever nothing newer waits.
        private void CatchUp()
        {
            foreach (int actor in _caughtUp.Keys.ToList())
            {
                int next = _caughtUp[actor];
                if (next == int.MaxValue) continue;
                if (next >= _made.Count) { _caughtUp[actor] = int.MaxValue; continue; }
                _caughtUp[actor] = next + 1;
                QueueBytes(Line, _made[next].Player, _made[next].Line, _made[next].Bytes, new RaiseEventOptions { TargetActors = new[] { actor } });
                return;
            }
        }

        private void Drop(string player)
        {
            if (Clips.TryGetValue(player, out var lines))
            {
                foreach (var clip in lines.Values) Destroy(clip);
                Clips.Remove(player);
            }
            // Counters point into the list, so entries are emptied and not removed.
            for (int i = 0; i < _made.Count; i++) if (_made[i].Player == player) _made[i] = default;
            foreach (var key in _incoming.Keys.Where(k => k.Contains("|" + player + "|")).ToList()) _incoming.Remove(key);
            foreach (var queue in new[] { _outgoing, _urgent })
            {
                var rest = queue.Where(p => (string)p.Content[1] != player).ToList();
                queue.Clear();
                foreach (var piece in rest) queue.Enqueue(piece);
            }
            VoiceEngine.Instance.Forget(player);
            Plugin.Log.LogInfo("One player's voice was dropped.");
        }

        /// <summary>This player has turned sharing off: every PC drops the voice.</summary>
        internal void SendForgetMe() => _forget.RaiseEvent(true, NetworkingEvents.RaiseAll, SendOptions.SendReliable);

        private void OnForget(EventData e)
        {
            var player = SemiFunc.IsMultiplayer() ? _owners.FirstOrDefault(o => o.Value == e.Sender).Key : PlayerAvatar.instance ? PlayerAvatar.instance.steamID : null;
            if (player != null) Drop(player);
        }

        internal void SendReference(string player, short[] pcm)
        {
            if (SemiFunc.IsMasterClientOrSingleplayer()) VoiceEngine.Instance.AddVoice(player, pcm);
            else Queue(Reference, player, "", pcm, NetworkingEvents.RaiseMasterClient);
        }

        /// <summary>
        /// A real phrase with the situation it was said in. keep: it may be repeated later. Otherwise the host only
        /// finds out what was said, so a mimic can answer, and drops it.
        /// </summary>
        internal void SendPhrase(string player, string situation, short[] pcm, bool keep)
        {
            if (SemiFunc.IsMasterClientOrSingleplayer()) VoiceEngine.Instance.AddPhrase(player, situation, pcm, keep);
            else Queue(keep ? Phrase : Question, player, situation, pcm, NetworkingEvents.RaiseMasterClient);
        }

        /// <summary>
        /// The host needs to hear this from the speaker: the game sends voice only to players in range,
        /// so the host's own copy of a distant player may look silent.
        /// </summary>
        internal void SendTalking(PlayerAvatar me, bool talking)
        {
            if (SemiFunc.IsMasterClientOrSingleplayer()) Mimic.Heard(me, talking);
            else _talking.RaiseEvent(talking, NetworkingEvents.RaiseMasterClient, SendOptions.SendReliable);
        }

        /// <summary>Host only.</summary>
        internal void ShareLine(string player, string line, short[] pcm)
        {
            Store(player, line, pcm);
            if (!SemiFunc.IsMultiplayer()) return;
            _packing.Enqueue((Task.Run(() => Audio.Pack(pcm, LineBits)), bytes =>
            {
                if (!Clips.ContainsKey(player)) return; // dropped in the meantime
                _made.Add(new Made { Player = player, Line = line, Bytes = bytes });
                QueueBytes(Line, player, line, bytes, NetworkingEvents.RaiseOthers);
            }));
        }

        private void Store(string player, string line, short[] pcm)
        {
            if (!Clips.TryGetValue(player, out var lines)) Clips[player] = lines = new Dictionary<string, AudioClip>();
            if (lines.TryGetValue(line, out var old)) Destroy(old);
            lines[line] = Audio.ToClip(pcm, "EchoMimic " + line);
        }

        private void Queue(byte kind, string player, string line, short[] pcm, RaiseEventOptions to) =>
            _packing.Enqueue((Task.Run(() => Audio.Pack(pcm, kind == Reference ? SampleBits : LineBits)), bytes =>
            {
                if (Plugin.ShareMyVoice.Value) QueueBytes(kind, player, line, bytes, to);
            }));

        private void QueueBytes(byte kind, string player, string line, byte[] bytes, RaiseEventOptions to)
        {
            if (player == null) return; // dropped in the meantime
            int count = (bytes.Length + PieceSize - 1) / PieceSize;
            if (count > MaxPieces) return;
            for (int i = 0; i < count; i++)
            {
                var part = new byte[Math.Min(PieceSize, bytes.Length - i * PieceSize)];
                Buffer.BlockCopy(bytes, i * PieceSize, part, 0, part.Length);
                (kind == Phrase || kind == Question ? _urgent : _outgoing).Enqueue(new Piece { Content = new object[] { kind, player, line, i, count, part }, To = to });
            }
        }

        private static bool FromHost(EventData e) =>
            !SemiFunc.IsMultiplayer() || (PhotonNetwork.MasterClient != null && e.Sender == PhotonNetwork.MasterClient.ActorNumber);

        private void OnData(EventData e)
        {
            try
            {
                var c = (object[])e.CustomData;
                byte kind = (byte)c[0];
                string player = (string)c[1], line = (string)c[2];
                int index = (int)c[3], count = (int)c[4];
                var part = (byte[])c[5];
                if (count < 1 || count > MaxPieces || index < 0 || index >= count || part.Length > PieceSize) return;

                if (kind == Reference || kind == Phrase || kind == Question)
                {
                    // A player can only hand in their own voice.
                    var avatar = SemiFunc.PlayerAvatarGetFromSteamID(player);
                    if (!PhotonNetwork.IsMasterClient || !avatar || avatar.photonView.OwnerActorNr != e.Sender) return;
                }
                else if (kind != Line || !FromHost(e)) return;

                string key = e.Sender + "|" + kind + "|" + player + "|" + line;
                if (!_incoming.TryGetValue(key, out var item) || item.Pieces.Length != count)
                    _incoming[key] = item = new Incoming { Pieces = new byte[count][], Missing = count };
                if (item.Pieces[index] == null) item.Missing--;
                item.Pieces[index] = part;
                if (item.Missing > 0) return;
                _incoming.Remove(key);

                var all = new List<byte>(count * PieceSize);
                foreach (var p in item.Pieces) all.AddRange(p);
                var packed = all.ToArray();
                _unpacking.Enqueue((Task.Run(() => Audio.Unpack(packed)), pcm =>
                {
                    if (SemiFunc.IsMultiplayer() && !_owners.ContainsKey(player)) return; // has left in the meantime
                    if (kind == Reference) VoiceEngine.Instance.AddVoice(player, pcm);
                    else if (kind != Line) VoiceEngine.Instance.AddPhrase(player, line, pcm, kind == Phrase);
                    else Store(player, line, pcm);
                }));
            }
            catch (Exception ex) { Plugin.Log.LogWarning("Dropped a bad voice packet: " + ex.Message); }
        }

        // The host shows everything on its own mimic at once. Only the others need a message, and in singleplayer all view numbers are 0.
        internal void SendDisguise(int enemyView, int avatarView)
        {
            if (SemiFunc.IsMultiplayer()) _disguise.RaiseEvent(new object[] { enemyView, avatarView }, NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        internal void SendSpeak(int enemyView, string player, string line)
        {
            if (SemiFunc.IsMultiplayer()) _speak.RaiseEvent(new object[] { enemyView, player, line }, NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        private void OnDisguise(EventData e)
        {
            if (!FromHost(e) || !(e.CustomData is object[] c) || c.Length != 2 || !(c[0] is int enemy) || !(c[1] is int avatar)) return;
            Mimic.Find(enemy)?.SetVictim(SemiFunc.PlayerGetAll().FirstOrDefault(p => p && p.photonView.ViewID == avatar));
        }

        internal void SendPose(int enemyView, byte flags, int jumps, int carriedView, Vector3 under)
        {
            if (SemiFunc.IsMultiplayer()) _pose.RaiseEvent(new object[] { enemyView, flags, jumps, carriedView, under }, NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        internal void SendState(int enemyView, byte state, byte form, byte motion, int targetView, float late)
        {
            if (SemiFunc.IsMultiplayer()) _state.RaiseEvent(new object[] { enemyView, state, form, motion, targetView, late }, NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        private void OnState(EventData e)
        {
            if (!FromHost(e) || !(e.CustomData is object[] c) || c.Length != 6 || !(c[0] is int enemy) || !(c[1] is byte state) || !(c[2] is byte form) ||
                !(c[3] is byte motion) || !(c[4] is int target) || !(c[5] is float late)) return;
            Mimic.Find(enemy)?.Body.Receive(state, form, motion, target > 0 ? SemiFunc.PlayerGetAll().FirstOrDefault(p => p && p.photonView.ViewID == target) : null, late);
        }

        private void OnPose(EventData e)
        {
            if (!FromHost(e) || !(e.CustomData is object[] c) || c.Length != 5 ||
                !(c[0] is int enemy) || !(c[1] is byte flags) || !(c[2] is int jumps) || !(c[3] is int thing) || !(c[4] is Vector3 under)) return;
            var carried = thing > 0 ? PhotonView.Find(thing) : null;
            Mimic.Find(enemy)?.SetPose(flags, jumps, carried ? carried.GetComponent<PhysGrabObject>() : null, under);
        }

        private void OnTalking(EventData e)
        {
            if (!PhotonNetwork.IsMasterClient || !(e.CustomData is bool talking)) return;
            foreach (var player in SemiFunc.PlayerGetAll())
                if (player && player.photonView.OwnerActorNr == e.Sender) Mimic.Heard(player, talking);
        }

        private void OnSpeak(EventData e)
        {
            if (!FromHost(e) || !(e.CustomData is object[] c) || c.Length != 3 || !(c[0] is int enemy) || !(c[1] is string player) || !(c[2] is string line)) return;
            if (Clips.TryGetValue(player, out var lines) && lines.TryGetValue(line, out var clip)) Mimic.Find(enemy)?.Say(clip);
        }
    }
}
