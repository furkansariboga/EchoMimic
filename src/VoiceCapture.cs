using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace EchoMimic
{
    /// <summary>
    /// Runs on every player's PC and listens only to that player's own microphone, after the game's noise
    /// suppression and only while the game itself would transmit it (muted means not recorded).
    /// Sends the host a voice sample made of the cleanest phrases, and now and then a short phrase to repeat later.
    /// </summary>
    internal class VoiceCapture : MonoBehaviour
    {
        private const float SampleSeconds = 10f;  // length of the voice sample
        private const float BetterAfter = 45f;    // speech heard before the improved sample is sent
        private const float LoudEnough = 0.012f;
        private const float MaxPhrase = 6f;
        private const float PhraseInterval = 15f;

        /// <summary>One uninterrupted piece of speech as the microphone delivered it.</summary>
        internal class Take
        {
            internal List<float> Data;
            internal int Rate;
            internal float Speech; // seconds of actual sound
            internal bool Whole;   // ended with a pause, not cut by the length limit
        }

        private class Rated { internal short[] Pcm; internal float Score; }

        private static readonly object Gate = new object();
        private static List<float> _phrase = new List<float>();
        private static float _phraseSpeech, _silence;
        private static volatile bool _enabled, _talking;
        private static int _lastFrame, _rate; // milliseconds; the game stops sending frames when the microphone closes
        internal static readonly ConcurrentQueue<Take> Finished = new ConcurrentQueue<Take>();

        private readonly List<Rated> _best = new List<Rated>();
        private float _heard, _nextPhrase;
        private int _samplesSent;
        private bool _toldTalking;
        private float _tellAgain;
        private string _room;

        [HarmonyPatch]
        internal static class MicPatch
        {
            [HarmonyPatch(typeof(PlayerVoiceChat.LocalVoicePlaybackProcessor), "ProcessedFrame", typeof(short[]), typeof(bool))]
            [HarmonyPostfix]
            private static void Shorts(short[] _samples, bool _active, bool ___captureEnabled, int ___samplingRate, int ___channels)
            {
                if (_enabled) Feed(_samples.Length, i => _samples[i] / 32768f, _active && ___captureEnabled, ___samplingRate, ___channels);
            }

            [HarmonyPatch(typeof(PlayerVoiceChat.LocalVoicePlaybackProcessor), "ProcessedFrame", typeof(float[]), typeof(bool))]
            [HarmonyPostfix]
            private static void Floats(float[] _samples, bool _active, bool ___captureEnabled, int ___samplingRate, int ___channels)
            {
                if (_enabled) Feed(_samples.Length, i => _samples[i], _active && ___captureEnabled, ___samplingRate, ___channels);
            }
        }

        // Audio thread.
        private static void Feed(int length, Func<int, float> sample, bool open, int rate, int channels)
        {
            try
            {
                lock (Gate)
                {
                    int frames = length / Math.Max(1, channels);
                    if (frames == 0 || rate <= 0) return;
                    _lastFrame = Environment.TickCount;
                    _rate = rate;
                    float energy = 0f;
                    for (int i = 0; i < frames; i++)
                    {
                        float v = sample(i * channels);
                        energy += v * v;
                        if (open) _phrase.Add(v);
                    }
                    float seconds = (float)frames / rate;
                    bool speech = open && Math.Sqrt(energy / frames) > LoudEnough;
                    if (speech) { _phraseSpeech += seconds; _silence = 0f; }
                    else
                    {
                        _silence += seconds;
                        // Nothing said yet: keep only a short lead-in.
                        if (_phraseSpeech <= 0f && _phrase.Count > rate / 5) _phrase.RemoveRange(0, _phrase.Count - rate / 5);
                    }
                    if (_phraseSpeech > 0.25f) _talking = true;
                    if (_silence > 0.35f) _talking = false;
                    if (_phraseSpeech > 0f && (_silence > 0.35f || _phrase.Count > MaxPhrase * rate)) EndPhrase(rate);
                }
            }
            catch (Exception)
            {
                // Never let a problem here reach the game's voice thread.
                _enabled = false;
            }
        }

        // No frames, so nobody else ends the phrase.
        private static void CloseWhenSilent()
        {
            lock (Gate)
            {
                if ((!_talking && _phraseSpeech <= 0f) || Environment.TickCount - _lastFrame < 400) return;
                _talking = false;
                _silence = 1f;
                if (_rate > 0) EndPhrase(_rate);
            }
        }

        private static void EndPhrase(int rate)
        {
            if (_phraseSpeech >= 0.4f)
                Finished.Enqueue(new Take { Data = _phrase, Rate = rate, Speech = _phraseSpeech, Whole = _silence > 0.35f });
            _phrase = new List<float>();
            _phraseSpeech = _silence = 0f;
        }

        private void Clear()
        {
            lock (Gate)
            {
                _phrase = new List<float>();
                _phraseSpeech = _silence = 0f;
                _talking = false;
            }
            while (Finished.TryDequeue(out _)) { }
            _mimicVoice.Clear();
            _best.Clear();
            _heard = 0f;
            _samplesSent = 0;
        }

        private void Update()
        {
            string room = Photon.Pun.PhotonNetwork.InRoom ? Photon.Pun.PhotonNetwork.CurrentRoom.Name : null;
            if (room != _room)
            {
                _room = room;
                Clear();
            }
            bool allowed = Plugin.ShareMyVoice.Value && Plugin.NoticeAnswered.Value;
            if (!allowed && _enabled)
            {
                Clear();
                VoiceNet.Instance.SendForgetMe();
            }
            _enabled = room != null && allowed;

            var me = PlayerAvatar.instance;
            if (!me || string.IsNullOrEmpty(me.steamID)) return;
            Moment.WatchHealth(me);
            Listen(me);
            CloseWhenSilent();
            bool talking = _enabled && _talking && !me.isDisabled;
            // The host forgets after 8 seconds, so a long story needs a reminder.
            if (talking != _toldTalking || (talking && Time.time > _tellAgain))
            {
                _toldTalking = talking;
                _tellAgain = Time.time + 4f;
                VoiceNet.Instance.SendTalking(me, talking);
            }
            if (Finished.TryDequeue(out var take) && allowed) Consider(me, take);
        }

        // When a mimic could be heard here. Without headphones the microphone picks it up, and its phrase would come back as a new one of this player.
        private readonly List<Vector2> _mimicVoice = new List<Vector2>();

        private void Listen(PlayerAvatar me)
        {
            if (!Mimic.AnyVoiceNear(me.transform.position, 25f)) return;
            int last = _mimicVoice.Count - 1;
            if (last >= 0 && Time.time - _mimicVoice[last].y < 0.3f) _mimicVoice[last] = new Vector2(_mimicVoice[last].x, Time.time);
            else _mimicVoice.Add(new Vector2(Time.time, Time.time));
            if (_mimicVoice.Count > 20) _mimicVoice.RemoveAt(0);
        }

        /// <summary>How much of this phrase a mimic was talking, 0 to 1. The microphone is up to 0.4 seconds late.</summary>
        private float Echo(float from, float to)
        {
            float both = 0f;
            foreach (var voice in _mimicVoice) both += Mathf.Max(0f, Mathf.Min(to, voice.y + 0.4f) - Mathf.Max(from, voice.x));
            return Mathf.Clamp01(both / Mathf.Max(0.1f, to - from));
        }

        private void Consider(PlayerAvatar me, Take take)
        {
            var pcm = Audio.Resample(take.Data, take.Rate);
            float score = Audio.Quality(pcm);

            // Somebody else's copied voice must not become part of this player's, and a mimic must not answer itself.
            float echo = Echo(Time.time - (float)take.Data.Count / take.Rate, Time.time);
            if (echo > 0.8f) { Plugin.Log.LogDebug("Phrase dropped: it may be a mimic from the loudspeakers"); return; }
            bool clean = echo <= 0.33f;

            if (clean && _samplesSent < 2 && take.Speech >= 0.8f)
            {
                _heard += take.Speech;
                _best.Add(new Rated { Pcm = pcm, Score = score });
                _best.Sort((a, b) => b.Score.CompareTo(a.Score));
                // Keep a bit more than one sample needs.
                while (_best.Count > 1 && _best.Take(_best.Count - 1).Sum(r => r.Pcm.Length) > SampleSeconds * 1.5f * Audio.Rate) _best.RemoveAt(_best.Count - 1);
                bool enough = _best.Sum(r => r.Pcm.Length) >= SampleSeconds * Audio.Rate;
                if (enough && _heard >= (_samplesSent == 0 ? SampleSeconds : BetterAfter)) SendSample(me);
            }

            // A complete, short and clean phrase can be repeated later. Dead players talk about other things.
            if (me.isDisabled || !SemiFunc.RunIsLevel()) return;
            bool keep = clean && take.Whole && take.Speech <= 3.5f && score >= 12f && Time.time >= _nextPhrase;
            if (keep) _nextPhrase = Time.time + PhraseInterval;
            else if (!Mimic.DisguisedNear(me.transform.position, 10f)) return;
            // The end of a long sentence says the most about the answer it expects.
            int longest = 5 * Audio.Rate;
            if (pcm.Length > longest) pcm = pcm.Skip(pcm.Length - longest).ToArray();
            VoiceNet.Instance.SendPhrase(me.steamID, Moment.Of(me), pcm, keep);
        }

        // Best phrase first: the voice model pays the most attention to the beginning.
        private void SendSample(PlayerAvatar me)
        {
            var all = new List<short>();
            foreach (var rated in _best)
            {
                all.AddRange(rated.Pcm);
                all.AddRange(new short[Audio.Rate / 10]);
            }
            int length = Math.Min(all.Count, (int)(SampleSeconds * Audio.Rate));
            _samplesSent++;
            Plugin.Log.LogInfo($"Voice sample {_samplesSent} complete ({_best.Count} phrases, best score {_best[0].Score:0}), sending it to the host.");
            VoiceNet.Instance.SendReference(me.steamID, all.GetRange(0, length).ToArray());
        }
    }
}
