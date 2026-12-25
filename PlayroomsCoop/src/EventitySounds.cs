using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    internal static partial class World
    {
        // eventity sounds on the copies, so guests can hear them coming
        private const string EnemyAudioT = "TwoPixels.Enemy.EnemyAudio";
        private const byte VoiceSource = 0, CallSource = 1;
        private const float CopyStepGain = 1f;
        private const float CopyPresenceScale = 1f;

        private static readonly string[] VoiceClipLists = { "idleClips", "heardClips", "spottedClips", "lostClips", "callClips", "answerClips" };

        private static readonly Feature EventitySounds = new Feature("Eventity sounds", true);
        private static bool _copySoundsLogged, _missingClipLogged, _copyAudioLogged, _voicePlaceLogged;
        private const float CopySoundCheckEvery = 0.105f;
        private const float CopyAudioLogAfter = 2.45f;

        private static void EventitySoundHooks()
        {
            var eventityType = R.T(EventityT);
            if (eventityType == null) return;
            R.Patch(eventityType, "Speak", 2, typeof(Hooks), null, nameof(Hooks.EventitySpeakPostfix));
        }

        // host: tell everyone which line an eventity just said
        internal static void EventitySpoke(object eventity, object source, object clip)
        {
            EventitySounds.Try(() => SendEventitySound(eventity, source, clip), "send voice line");
        }

        private static void SendEventitySound(object eventity, object source, object clip)
        {
            if (!_isHost || !EventitiesShared()) return;
            if (eventity == null || clip == null) return;

            var known = KnownHostEventity(eventity);
            if (known == null) return;

            byte which = VoiceSource;
            var callSource = R.Get(eventity, "callSource");
            if (callSource != null && R.Same(source, callSource)) which = CallSource;

            string clipName = R.Get<string>(clip, "name");
            if (string.IsNullOrEmpty(clipName)) return;

            var message = Protocol.W.Begin(Msg.EventitySound);
            message.U16(known.Id);
            message.U8(which);
            message.Str(clipName);
            message.SendAll(SteamNet.SendReliable);
        }

        // everyone else: play that line from the copy
        private static void OnEventitySound(byte[] buf, int len)
        {
            EventitySounds.Try(() => PlayEventitySound(buf, len), "play voice line");
        }

        private static void PlayEventitySound(byte[] buf, int len)
        {
            if (_isHost || !InEventRun()) return;
            if (Net.Sender != Net.HostId) return;

            var reader = new Reader(buf, len, Protocol.HeaderSize);
            ushort id = reader.U16();
            byte which = reader.U8();
            string clipName = reader.Str();

            if (!_eventityCopies.TryGetValue(id, out var copy) || copy.Body == null) return;
            if (copy.Script == null) copy.Script = CoopBehaviour.GenericCall(copy.Body, "GetComponent", R.T(EventityT));
            if (copy.Script == null) return;

            string sourceName = which == CallSource ? "callSource" : "voiceSource";
            var source = R.Get(copy.Script, sourceName);
            if (source == null) return;

            var clip = FindVoiceClip(copy.Script, clipName);
            if (clip == null)
            {
                if (!_missingClipLogged) Plugin.Log.LogInfo("[Eventities] a voice line from the host isn't on the copy here");
                _missingClipLogged = true;
                return;
            }

            R.Set(source, "clip", clip);
            R.Call(source, "Play");
            LogVoicePlaceOnce(copy, source);
        }

        // the groans seemed to come from the wrong place, so say where it played once
        private static void LogVoicePlaceOnce(EventityCopy copy, object source)
        {
            if (_voicePlaceLogged) return;
            _voicePlaceLogged = true;

            var sourceBody = source as Component;
            Vector3 copyAt = copy.Body.transform.position;
            Vector3 sourceAt = sourceBody == null ? copyAt : sourceBody.transform.position;
            float spatial = FloatOrMissing(source, "spatialBlend");
            float volume = FloatOrMissing(source, "volume");
            Plugin.Log.LogInfo($"[Eventities] voice line played {Dist(sourceAt, copyAt):0.0} m from the copy (3d {spatial:0.00}, volume {volume:0.00})");
        }

        private static object FindVoiceClip(object script, string clipName)
        {
            foreach (var listName in VoiceClipLists)
            {
                if (!R.Has(script, listName)) continue;
                var clips = R.Get(script, listName);
                if (clips == null) continue;

                foreach (var clip in R.Items(clips))
                {
                    if (clip == null) continue;
                    if (R.Get<string>(clip, "name") == clipName) return clip;
                }
            }
            return null;
        }

        // footsteps and the presence sound run by themselves on the copy, they only need their volume
        private static void WakeCopySounds(EventityCopy copy)
        {
            EventitySounds.Try(() => TurnUpCopySounds(copy), "copy footsteps");
        }

        private static void TurnUpCopySounds(EventityCopy copy)
        {
            var audio = CoopBehaviour.GenericCall(copy.Body, "GetComponentInChildren", R.T(EnemyAudioT), true);
            if (audio == null) return;

            copy.Audio = audio;
            if (!R.Get<bool>(audio, "enabled"))
            {
                R.Set(audio, "enabled", true);
                Plugin.Log.LogInfo("[Eventities] the copy's sound part was switched off, switched it on");
            }
            R.Set(audio, "StepGain", CopyStepGain);
            R.Set(audio, "_presenceScale", CopyPresenceScale);

            if (_copySoundsLogged) return;
            _copySoundsLogged = true;
            Plugin.Log.LogInfo("[Eventities] footsteps and presence sound switched on for the host's eventities");
        }

        // the eventity turns its own sounds down across floors and mixes its calls by distance, the copy does it the same way
        private static void CopySoundsTick(EventityCopy copy, float now)
        {
            if (copy.Script == null || now < copy.NextSound) return;
            copy.NextSound = now + CopySoundCheckEvery;
            EventitySounds.Try(() => R.Call(copy.Script, "DampAcrossStoreys"), "copy sound mix");
            if (!_copyAudioLogged && now - copy.Born > CopyAudioLogAfter) EventitySounds.Try(() => LogCopyAudio(copy), "copy sound check");
        }

        // some audio settings may be stripped from the game, -1 means we couldn't read it
        private static float FloatOrMissing(object thing, string name)
        {
            try
            {
                return R.Get<float>(thing, name);
            }
            catch (Exception)
            {
                return -1f;
            }
        }

        // one line about the copy's footsteps, to see why they're quiet
        private static void LogCopyAudio(EventityCopy copy)
        {
            _copyAudioLogged = true;
            var audio = copy.Audio;
            if (audio == null)
            {
                Plugin.Log.LogInfo("[Eventities] the copy has no sound part");
                return;
            }

            bool running = R.Get<bool>(audio, "isActiveAndEnabled");
            bool fromAnimation = R.Get<bool>(audio, "footstepsFromAnimationEvents");
            float stride = R.Get<float>(audio, "strideLength");
            float gain = R.Get<float>(audio, "StepGain");
            int mood = Convert.ToInt32(R.Get(audio, "_mood"));
            float speed = R.Get<float>(audio, "_speed");

            var steps = R.Get(audio, "footstepSource");
            string stepsText = "none";
            if (steps != null)
            {
                bool stepsOn = R.Get<bool>(steps, "enabled");
                float spatial = FloatOrMissing(steps, "spatialBlend");
                float farthest = FloatOrMissing(steps, "maxDistance");
                float volume = FloatOrMissing(steps, "volume");
                stepsText = $"on {stepsOn}, 3d {spatial:0.00}, reach {farthest:0} m, volume {volume:0.00}";
            }
            Plugin.Log.LogInfo($"[Eventities] copy sound check: running {running}, steps from animation {fromAnimation}, stride {stride:0.00}, gain {gain:0.00}, mood {mood}, speed {speed:0.0}, step source {stepsText}, walking {copy.Walking}");
        }
    }
}
