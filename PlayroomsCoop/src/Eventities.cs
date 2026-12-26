using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    // event eventities, the host runs them and picks who they go after, everyone else sees copies
    internal static partial class World
    {
        private const string EventityT = EventGameNames.Eventity;
        private const string AnimatorT = "UnityEngine.Animator";
        private const float EventitySendEvery = 0.115f;
        private const float EventityCheckEvery = 0.965f;
        private const float EventityListRefresh = 1.25f;
        private const float EventityCopyTimeout = 2.6f;
        private const float GuestFeetBelowHead = 1.55f;
        private const float SwitchTargetCloser = 0.75f;
        private const int FloatParameterType = 1;
        private const float EventityComesBackAfter = 8.35f;
        private const float CaughtIgnoredFor = 11.4f;
        private const string EventityCopyName = "PlayroomsCoop_EventityCopy";

        // the host's real eventities
        private sealed class HostEventity
        {
            public Component Eventity;
            public object Animator;
            public ushort Id;
            public ulong Target;
            public readonly List<int> FloatHashes = new List<int>();
            public bool Walking;
            public WalkSent LastWalk;
            public ulong KnowsHidingOf;
            public Vector3 HidingAt;
        }

        private static readonly Dictionary<IntPtr, HostEventity> _hostEventities = new Dictionary<IntPtr, HostEventity>();
        private static ushort _nextEventityId = 1;
        private static float _nextEventitySend, _nextEventityListRefresh, _nextEventityCheck;
        private static int _lastEventityCountSent;
        private static object _eventityInUpdate;

        // eventities that caught someone else, a new one comes out to take their place
        private static int _eventitiesToReplace;
        private static float _eventityReplaceAt;
        private static readonly Dictionary<ulong, float> _caughtUntil = new Dictionary<ulong, float>();
        private static float _nextOwnEventityCheck;

        // copies of the host's eventities on everyone else's screen
        private sealed class EventityCopy
        {
            public GameObject Body;
            public object Animator;
            public Vector3 Target;
            public float Yaw;
            public int State;
            public float LastHeard;
            public bool Catching;
            public object Script;
            public bool Walking;
            public object Agent;
            public object Audio;
            public Vector3 HostAt;
            public Vector3 Correction;
            public float Born;
            public float NextSound;
        }

        // the copies' own eventity scripts, they sit in the night's list but never think for themselves
        private static readonly HashSet<IntPtr> _copyScripts = new HashSet<IntPtr>();

        private static readonly Dictionary<ushort, EventityCopy> _eventityCopies = new Dictionary<ushort, EventityCopy>();

        private static void EventityHooks()
        {
            var eventityType = R.T(EventityT);
            var nightType = R.T(EventNightT);
            if (eventityType == null || nightType == null) return;

            R.Patch(eventityType, "Update", 0, typeof(Hooks), nameof(Hooks.EventityUpdatePrefix), nameof(Hooks.EventityUpdatePostfix));
            R.Patch(eventityType, "Catch", 1, typeof(Hooks), nameof(Hooks.EventityCatchPrefix), null);
            R.Patch(eventityType, "TryHear", 6, typeof(Hooks), null, nameof(Hooks.EventityHearPostfix));
            EventitySoundHooks();
            R.Patch(nightType, "TryGetPlayerPosition", 1, typeof(Hooks), null, nameof(Hooks.EventityTargetPostfix));
            R.Patch(nightType, EventGameNames.EventitySpawnAll, 1, typeof(Hooks), nameof(Hooks.EventitySpawnPrefix), null);
            R.Patch(nightType, EventGameNames.EventitySpawnOne, 1, typeof(Hooks), nameof(Hooks.EventitySpawnPrefix), null);

            // the night starts its spawn routine straight from the day change, so SpawnEventities never runs there
            var spawnRoutine = FindNestedType(nightType, "_SpawnRoutine_d__");
            R.Patch(spawnRoutine, "MoveNext", 0, typeof(Hooks), nameof(Hooks.EventitySpawnRoutinePrefix), null);
        }

        private static Type FindNestedType(Type outer, string namePrefix)
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            foreach (var nested in outer.GetNestedTypes(flags))
            {
                if (nested.Name.StartsWith(namePrefix, StringComparison.Ordinal)) return nested;
            }
            return null;
        }

        internal static bool AllowEventitySpawnRoutine(ref bool keepGoing)
        {
            if (AllowEventitySpawn()) return true;
            keepGoing = false;
            return false;
        }

        private static bool EventitiesShared() => _connected && InEventRun();

        // guests don't spawn their own eventities
        internal static bool AllowEventitySpawn()
        {
            if (!EventitiesShared() || _isHost) return true;
            return false;
        }

        // tried this first, the copies had no script on at all so the heartbeat never saw them
        // internal static void EventityUpdateStarting(object eventity)
        // {
        //     if (!EventitiesShared() || !_isHost) return;
        //     _eventityInUpdate = eventity;
        // }
        internal static bool EventityUpdateStarting(object eventity)
        {
            if (_copyScripts.Count > 0 && _copyScripts.Contains(R.Ptr(eventity))) return false;
            if (!EventitiesShared() || !_isHost) return true;
            _eventityInUpdate = eventity;
            return true;
        }

        internal static void EventityUpdateFinished()
        {
            _eventityInUpdate = null;
        }

        // the eventity asks where the player is, answer with whoever it's after
        internal static void ChooseEventityTarget(ref Vector3 position, ref bool found)
        {
            if (_eventityInUpdate == null || !EventitiesShared() || !_isHost) return;

            var eventity = KnownHostEventity(_eventityInUpdate);
            if (eventity == null) return;
            if (GoesToHidingSpot(eventity, ref position, ref found)) return;

            Vector3 eventityAt = eventity.Eventity.transform.position;
            float now = Time.realtimeSinceStartup;
            if (!HostIsOut(now)) found = false;

            ulong bestId = 0;
            Vector3 bestAt = position;
            float bestDistance = found ? Dist(eventityAt, position) : float.MaxValue;
            float currentDistance = eventity.Target == 0 ? bestDistance : float.MaxValue;

            foreach (var peer in Net.Peers.Values)
            {
                // went after players in the start room too
                // if (!peer.InWorld || peer.Dead || !peer.Head.HasValue) continue;
                if (!PlayerIsOut(peer, now)) continue;
                if (JustCaught(peer.Id, now)) continue;

                Vector3 feet = peer.Head.Value - new Vector3(0f, GuestFeetBelowHead, 0f);
                float distance = Dist(eventityAt, feet);
                if (peer.Id == eventity.Target) currentDistance = distance;
                if (distance >= bestDistance) continue;

                bestDistance = distance;
                bestId = peer.Id;
                bestAt = feet;
            }

            if (bestId == 0 && !found)
            {
                if (eventity.Target != 0) Plugin.Log.LogInfo($"[Eventities] eventity {eventity.Id} has nobody out to go after");
                eventity.Target = 0;
                return;
            }

            if (bestId != eventity.Target && bestDistance > currentDistance * SwitchTargetCloser)
            {
                bestId = eventity.Target;
                bestAt = TargetPosition(eventity.Target, position);
            }

            if (bestId != eventity.Target)
            {
                eventity.Target = bestId;
                Plugin.Log.LogInfo($"[Eventities] eventity {eventity.Id} now goes after {(bestId == 0 ? "you" : Net.NameOf(bestId))}");
            }

            if (bestId == 0 && !found) return;
            position = bestAt;
            found = true;
        }

        private static bool JustCaught(ulong id, float now)
        {
            if (!_caughtUntil.TryGetValue(id, out float until)) return false;
            return now < until;
        }

        private static Vector3 TargetPosition(ulong target, Vector3 mine)
        {
            if (target == 0) return mine;
            var peer = Net.Get(target);
            if (peer == null || !peer.Head.HasValue) return mine;
            return peer.Head.Value - new Vector3(0f, GuestFeetBelowHead, 0f);
        }

        // an eventity caught someone, if it's another player their game plays it out
        internal static bool EventityCatching(object eventityObject)
        {
            if (!EventitiesShared() || !_isHost) return true;

            var eventity = KnownHostEventity(eventityObject);
            if (eventity == null || eventity.Target == 0) return true;

            var message = Protocol.W.Begin(Msg.EventityCaught);
            message.U16(eventity.Id);
            message.SendTo(eventity.Target, SteamNet.SendReliable);
            Plugin.Log.LogInfo($"[Eventities] eventity {eventity.Id} caught {Net.NameOf(eventity.Target)}");

            _hostEventities.Remove(R.Ptr(eventityObject));
            UnityEngine.Object.Destroy(eventity.Eventity.gameObject);

            float now = Time.realtimeSinceStartup;
            _caughtUntil[eventity.Target] = now + CaughtIgnoredFor;
            _eventitiesToReplace++;
            _eventityReplaceAt = now + EventityComesBackAfter;
            return false;
        }

        // send a new eventity out for each one that caught another player, while the night is still on
        private static void ReplaceCaughtEventities(float now)
        {
            if (_eventitiesToReplace == 0 || now < _eventityReplaceAt) return;

            var night = EventNight();
            bool nightStillOn = night != null && Convert.ToBoolean(R.Get(night, "IsNight")) && !Convert.ToBoolean(R.Get(night, "IsEnding"));
            if (!nightStillOn)
            {
                _eventitiesToReplace = 0;
                return;
            }

            _eventitiesToReplace--;
            _eventityReplaceAt = now + EventityComesBackAfter;
            var newEventity = R.Call(night, EventGameNames.EventitySpawnOne, false);
            if (newEventity == null)
            {
                Plugin.Log.LogInfo("[Eventities] couldn't send a new eventity out after a catch");
                return;
            }
            Plugin.Log.LogInfo("[Eventities] a new eventity comes out to replace the one that caught someone");
        }

        // guests get rid of any eventity their own game spawned, they only show the host's
        private static void RemoveOwnEventities(float now)
        {
            if (!EventitiesShared() || _isHost) return;
            if (now < _nextOwnEventityCheck) return;
            _nextOwnEventityCheck = now + EventityListRefresh;

            int removed = 0;
            foreach (var found in R.FindAll(R.T(EventityT)))
            {
                var eventity = found as Component;
                if (eventity == null || eventity.gameObject.name == EventityCopyName) continue;
                UnityEngine.Object.Destroy(eventity.gameObject);
                removed++;
            }
            if (removed > 0) Plugin.Log.LogInfo($"[Eventities] removed {removed} eventities this game spawned on its own, showing the host's instead");
        }

        private static void OnEventityCaught(byte[] buf, int len)
        {
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            ushort id = reader.U16();
            Plugin.Log.LogInfo($"[Eventities] the host's eventity {id} caught you");
            LeaveHidingSpotForCatch();

            // played no catch here, the real eventity is on the host's game
            // bool result = false;
            // bool everyoneElseDown = OnEventDeath(null, ref result);
            var scare = CopyCatchScare(id);
            bool result = false;
            bool everyoneElseDown = OnEventDeath(null, scare, ref result);
            if (!everyoneElseDown) return;

            var enemyService = EnemyService();
            if (enemyService != null) R.Call(enemyService, "TriggerDeathFlow", null, EventGameNames.EventityDeathSource);
        }

        // the catch animation on our copy of the eventity, the copy stays until the catch is done
        private static object CopyCatchScare(ushort id)
        {
            if (!_eventityCopies.TryGetValue(id, out var copy) || copy.Body == null) return null;

            var eventity = CoopBehaviour.GenericCall(copy.Body, "GetComponent", R.T(EventityT));
            if (eventity == null) return null;

            var scare = R.Get(eventity, "jumpscare");
            if (scare == null) return null;

            copy.Catching = true;
            StopWalking(copy);
            return scare;
        }

        private static void QueueEventityReplacement(float now)
        {
            _eventitiesToReplace++;
            _eventityReplaceAt = now + EventityComesBackAfter;
        }

        private static HostEventity KnownHostEventity(object eventityObject)
        {
            IntPtr key = R.Ptr(eventityObject);
            if (_hostEventities.TryGetValue(key, out var known)) return known;

            var component = eventityObject as Component;
            if (component == null) return null;

            var eventity = new HostEventity();
            eventity.Eventity = component;
            eventity.Id = _nextEventityId++;
            eventity.Animator = R.Get(eventityObject, "animator");
            ReadFloatParameters(eventity.Animator, eventity.FloatHashes);
            _hostEventities[key] = eventity;
            return eventity;
        }

        private static void ReadFloatParameters(object animator, List<int> hashes)
        {
            if (animator == null) return;
            int count = Convert.ToInt32(R.Get(animator, "parameterCount"));
            for (int i = 0; i < count; i++)
            {
                var parameter = R.Call(animator, "GetParameter", i);
                if (parameter == null) continue;
                if (Convert.ToInt32(R.Get(parameter, "type")) != FloatParameterType) continue;
                hashes.Add(Convert.ToInt32(R.Get(parameter, "nameHash")));
            }
        }

        // host sends where its eventities are
        private static void EventityHostTick(float now)
        {
            if (!EventitiesShared() || !_isHost) return;
            ReplaceCaughtEventities(now);
            if (now < _nextEventitySend) return;
            _nextEventitySend = now + EventitySendEvery;

            if (now >= _nextEventityListRefresh)
            {
                _nextEventityListRefresh = now + EventityListRefresh;
                foreach (var found in R.FindAll(R.T(EventityT))) KnownHostEventity(found);
            }

            var gone = new List<IntPtr>();
            foreach (var pair in _hostEventities)
            {
                if (!Alive(pair.Value.Eventity)) gone.Add(pair.Key);
            }
            foreach (var key in gone) _hostEventities.Remove(key);

            foreach (var eventity in _hostEventities.Values) SendWalkIfChanged(eventity);

            // sent everything every time, now walking ones only get a check now and then
            // if (_hostEventities.Count == 0 && _lastEventityCountSent == 0) return;
            // _lastEventityCountSent = _hostEventities.Count;
            //
            // var message = Protocol.W.Begin(Msg.EventityState);
            // message.U8((byte)Math.Min(_hostEventities.Count, 255));
            // int written = 0;
            // foreach (var eventity in _hostEventities.Values)
            // {
            //     if (written == 255) break;
            //     WriteEventity(message, eventity);
            //     written++;
            // }
            // message.SendAll(SteamNet.SendUnreliable);
            bool everything = now >= _nextEventityCheck;
            if (everything) _nextEventityCheck = now + EventityCheckEvery;
            if (_hostEventities.Count == 0 && _lastEventityCountSent == 0) return;

            var sending = new List<HostEventity>();
            foreach (var eventity in _hostEventities.Values)
            {
                if (sending.Count == 255) break;
                if (everything || !eventity.Walking) sending.Add(eventity);
            }
            if (!everything && sending.Count == 0) return;
            if (everything) _lastEventityCountSent = _hostEventities.Count;

            var message = Protocol.W.Begin(Msg.EventityState);
            message.U8(everything ? (byte)1 : (byte)0);
            message.U8((byte)sending.Count);
            foreach (var eventity in sending) WriteEventity(message, eventity);
            message.SendAll(SteamNet.SendUnreliable);
        }

        private static void WriteEventity(Writer message, HostEventity eventity)
        {
            var at = eventity.Eventity.transform.position;
            message.U16(eventity.Id);
            message.F32(at.x);
            message.F32(at.y);
            message.F32(at.z);
            message.F32(eventity.Eventity.transform.eulerAngles.y);

            int state = 0;
            if (eventity.Animator != null)
            {
                var info = R.Call(eventity.Animator, "GetCurrentAnimatorStateInfo", 0);
                state = Convert.ToInt32(R.Get(info, "fullPathHash"));
            }
            message.I32(state);

            message.U8((byte)eventity.FloatHashes.Count);
            foreach (int hash in eventity.FloatHashes)
            {
                message.I32(hash);
                message.F32(Convert.ToSingle(R.Call(eventity.Animator, "GetFloat", hash)));
            }
        }

        // everyone else shows the host's eventities
        private static void OnEventityState(byte[] buf, int len)
        {
            if (!InEventRun()) return;
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            float now = Time.realtimeSinceStartup;
            bool everything = reader.U8() == 1;
            int count = reader.U8();

            var seen = new HashSet<ushort>();
            for (int i = 0; i < count; i++)
            {
                ushort id = reader.U16();
                var at = new Vector3(reader.F32(), reader.F32(), reader.F32());
                float yaw = reader.F32();
                int state = reader.I32();
                seen.Add(id);

                var copy = EventityCopyFor(id, at, yaw);
                int floats = reader.U8();
                for (int f = 0; f < floats; f++)
                {
                    int hash = reader.I32();
                    float value = reader.F32();
                    if (copy?.Animator != null) R.Call(copy.Animator, "SetFloat", hash, value);
                }
                if (copy == null) continue;

                copy.Target = at;
                copy.Yaw = yaw;
                copy.LastHeard = now;
                if (copy.Walking) CorrectWalkingCopy(copy, at);
                if (state != 0 && state != copy.State && copy.Animator != null)
                {
                    copy.State = state;
                    R.Call(copy.Animator, "Play", state, 0, 0f);
                }
            }

            if (!everything) return;
            foreach (ushort id in new List<ushort>(_eventityCopies.Keys))
            {
                // if (!seen.Contains(id)) RemoveEventityCopy(id);
                if (seen.Contains(id) || _eventityCopies[id].Catching) continue;
                RemoveEventityCopy(id);
            }
        }

        private static EventityCopy EventityCopyFor(ushort id, Vector3 at, float yaw)
        {
            if (_eventityCopies.TryGetValue(id, out var known)) return known;

            var night = EventNight();
            var prefab = night == null ? null : R.Get(night, EventGameNames.EventityPrefab) as Component;
            if (prefab == null) return null;

            var prefabBody = prefab.gameObject;
            bool wasActive = prefabBody.activeSelf;
            prefabBody.SetActive(false);
            GameObject body;
            try
            {
                body = AsGameObjectFrom(R.CallStatic(typeof(UnityEngine.Object), "Instantiate", prefabBody));
            }
            finally { prefabBody.SetActive(wasActive); }
            if (body == null) return null;

            body.name = EventityCopyName;
            body.transform.position = at;
            body.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            // the script stays on now so the heartbeat counts the copy, its Update is skipped instead
            // SwitchOff(body, EventityT);
            SwitchOff(body, "UnityEngine.AI.NavMeshAgent");
            SwitchOffAll(body, "UnityEngine.Collider");
            int shownParts = ShowAllParts(body);
            body.SetActive(true);

            var copy = new EventityCopy();
            copy.Body = body;
            copy.Animator = CoopBehaviour.GenericCall(body, "GetComponentInChildren", R.T(AnimatorT));
            copy.Target = at;
            copy.Yaw = yaw;
            copy.Born = Time.realtimeSinceStartup;
            _eventityCopies[id] = copy;
            AddCopyToNight(copy, night);
            WakeCopySounds(copy);
            // Plugin.Log.LogInfo($"[Eventities] showing the host's eventity {id}");
            Plugin.Log.LogInfo($"[Eventities] showing the host's eventity {id} ({shownParts} hidden parts switched on)");
            return copy;
        }

        internal static GameObject AsGameObjectFrom(object thing)
        {
            if (thing == null) return null;
            return thing as GameObject ?? (GameObject)Activator.CreateInstance(typeof(GameObject), R.Ptr(thing));
        }

        // the eventity starts hidden and only shows itself when it crawls out, the copy never does that
        private static int ShowAllParts(GameObject body)
        {
            int switchedOn = 0;
            var parts = CoopBehaviour.GenericCall(body, "GetComponentsInChildren", R.T("UnityEngine.Renderer"), true);
            foreach (var part in R.Items(parts))
            {
                if (part == null || R.Get<bool>(part, "enabled")) continue;
                R.Set(part, "enabled", true);
                switchedOn++;
            }
            return switchedOn;
        }

        private static void SwitchOff(GameObject body, string typeName)
        {
            var type = R.T(typeName);
            if (type == null) return;
            var part = CoopBehaviour.GenericCall(body, "GetComponent", type);
            if (part != null) R.Set(part, "enabled", false);
        }

        private static void SwitchOffAll(GameObject body, string typeName)
        {
            var type = R.T(typeName);
            if (type == null) return;
            var parts = CoopBehaviour.GenericCall(body, "GetComponentsInChildren", type, true);
            foreach (var part in R.Items(parts))
            {
                if (part != null) R.Set(part, "enabled", false);
            }
        }

        private static void RemoveEventityCopy(ushort id)
        {
            if (!_eventityCopies.TryGetValue(id, out var copy)) return;
            _eventityCopies.Remove(id);
            TakeCopyFromNight(copy);
            if (copy.Body != null) UnityEngine.Object.Destroy(copy.Body);
        }

        private static void EventityCopiesTick(float now, float dt)
        {
            if (_eventityCopies.Count == 0) return;

            bool keep = EventitiesShared() && !_isHost;
            float smoothing = 1f - Mathf.Exp(-dt * 12f);
            foreach (ushort id in new List<ushort>(_eventityCopies.Keys))
            {
                var copy = _eventityCopies[id];
                if (copy.Body != null && copy.Catching) continue;
                if (!keep || copy.Body == null || now - copy.LastHeard > EventityCopyTimeout)
                {
                    RemoveEventityCopy(id);
                    continue;
                }

                CopySoundsTick(copy, now);
                if (copy.Walking)
                {
                    WalkingCopyTick(copy, dt);
                    continue;
                }

                var t = copy.Body.transform;
                t.position = Vector3.Lerp(t.position, copy.Target, smoothing);
                t.rotation = Quaternion.Lerp(t.rotation, Quaternion.Euler(0f, copy.Yaw, 0f), smoothing);
            }
        }

        private static void EventityReset()
        {
            foreach (ushort id in new List<ushort>(_eventityCopies.Keys)) RemoveEventityCopy(id);
            _hostEventities.Clear();
            _lastEventityCountSent = 0;
            _eventityInUpdate = null;
            _eventitiesToReplace = 0;
            _caughtUntil.Clear();
            _copyScripts.Clear();
        }
    }
}
