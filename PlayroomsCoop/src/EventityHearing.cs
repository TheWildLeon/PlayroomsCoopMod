using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    internal static partial class World
    {
        // our own noise, sent with our position so the hosts eventities can hear us
        private const string PlayerNoiseT = "TwoPixels.Player.PlayerNoise";
        private static object _localNoise;
        private static bool _noiseReadFailed;

        internal static bool LocalNoiseRadius(out float radius)
        {
            radius = 0f;
            if (!_connected || _noiseReadFailed || !InEventRun()) return false;

            try
            {
                if (!Alive(_localNoise))
                {
                    _localNoise = null;
                    foreach (var noise in R.FindAll(R.T(PlayerNoiseT))) { _localNoise = noise; break; }
                }
                if (_localNoise != null) radius = R.Get<float>(_localNoise, "NoiseRadius");

                var voiceType = R.T(EventGameNames.EventVoiceNoise);
                var voice = voiceType != null ? R.GetStatic(voiceType, "_instance") : null;
                bool talking = voice != null && R.Get<bool>(voice, "_registered");
                if (talking) radius = Math.Max(radius, R.Get<float>(voice, "NoiseRadius"));
                radius = Math.Max(radius, TwitchNoiseRadius());
                return true;
            }
            catch (Exception e)
            {
                _noiseReadFailed = true;
                Plugin.Log.LogWarning("[Eventities] can't read your own noise, eventities on the host won't hear you: " + e.Message);
                return false;
            }
        }

        // other players noise on the host, from what they sent or from how fast they move
        private const float NoiseFreshFor = 1.5f;
        private const float StandingStill = 0.35f;
        private const float SprintingFrom = 4.15f;
        private static readonly Dictionary<ulong, Vector3> _lastGuestSpot = new Dictionary<ulong, Vector3>();
        private static readonly Dictionary<ulong, float> _lastGuestSpotAt = new Dictionary<ulong, float>();
        private static readonly Dictionary<ulong, float> _guestSpeed = new Dictionary<ulong, float>();
        private static float _idleNoise = -1f, _walkNoise, _sprintNoise;

        private static void TrackGuestSpeed(Net.Peer peer, float now)
        {
            Vector3 head = peer.Head.Value;
            if (_lastGuestSpot.TryGetValue(peer.Id, out Vector3 before) && _lastGuestSpotAt.TryGetValue(peer.Id, out float beforeAt))
            {
                float seconds = now - beforeAt;
                if (seconds < 0.2f) return;

                Vector3 moved = head - before;
                moved.y = 0f;
                _guestSpeed[peer.Id] = moved.magnitude / seconds;
            }
            _lastGuestSpot[peer.Id] = head;
            _lastGuestSpotAt[peer.Id] = now;
        }

        private static float GuestNoiseRadius(Net.Peer peer, float now)
        {
            if (now - peer.NoiseAt < NoiseFreshFor) return peer.Noise;

            if (_idleNoise < 0f)
            {
                if (!Alive(_localNoise)) LocalNoiseRadius(out _);
                if (_localNoise == null) return 0f;
                _idleNoise = R.Get<float>(_localNoise, "idleRadius");
                _walkNoise = R.Get<float>(_localNoise, "walkRadius");
                _sprintNoise = R.Get<float>(_localNoise, "sprintRadius");
            }

            _guestSpeed.TryGetValue(peer.Id, out float speed);
            if (speed < StandingStill) return _idleNoise;
            if (speed < SprintingFrom) return _walkNoise;
            return _sprintNoise;
        }

        // the eventity heard nothing from the host, maybe it hears someone else
        private const float HeardLogGap = 5.15f;
        private static readonly Dictionary<ulong, float> _heardLoggedAt = new Dictionary<ulong, float>();
        private static bool _hearingLogged;

        internal static void HearOtherPlayers(object eventityObject, ref Vector3 position, ref bool loud, ref float distance, ref bool fromPlayer, ref bool heard)
        {
            if (heard || !EventitiesShared() || !_isHost) return;

            var known = KnownHostEventity(eventityObject);
            if (known == null || !Alive(known.Eventity)) return;
            var eventity = known.Eventity;

            float sensitivity = R.Get<float>(eventityObject, "hearingSensitivity");
            float quietest = R.Get<float>(eventityObject, "minNoiseRadius");
            float loudFrom = R.Get<float>(eventityObject, "loudNoiseRadius");
            if (!_hearingLogged)
            {
                _hearingLogged = true;
                Plugin.Log.LogInfo($"[Eventities] eventities can hear other players here (sensitivity {sensitivity:0.##}, quiet under {quietest:0.#} m, loud from {loudFrom:0.#} m)");
            }

            float now = Time.realtimeSinceStartup;
            Vector3 eventityAt = eventity.transform.position;
            Net.Peer best = null;
            float bestDistance = float.MaxValue;
            float bestRadius = 0f;
            Vector3 bestAt = position;

            foreach (var peer in Net.Peers.Values)
            {
                if (!PlayerIsOut(peer, now)) continue;
                TrackGuestSpeed(peer, now);

                float radius = GuestNoiseRadius(peer, now);
                if (radius < quietest) continue;

                Vector3 feet = peer.Head.Value - Vector3.up * GuestFeetBelowHead;
                float away = Dist(eventityAt, feet);
                if (away > radius * sensitivity) continue;
                if (away >= bestDistance) continue;

                best = peer;
                bestDistance = away;
                bestRadius = radius;
                bestAt = feet;
            }
            if (best == null) return;

            position = bestAt;
            loud = bestRadius >= loudFrom;
            distance = bestDistance;
            fromPlayer = true;
            heard = true;

            _heardLoggedAt.TryGetValue(best.Id, out float loggedAt);
            if (now - loggedAt < HeardLogGap) return;
            _heardLoggedAt[best.Id] = now;
            Plugin.Log.LogInfo($"[Eventities] eventity {known.Id} heard {SteamNet.Plain(best.Name)} ({bestRadius:0.#} m of noise, {bestDistance:0.#} m away{(loud ? ", loud" : "")})");
        }
    }
}
