using System;
using UnityEngine;

namespace PlayroomsCoop
{
    // the host says where each eventity is walking, the copies walk there on their own
    internal static partial class World
    {
        private const string NavAgentT = "UnityEngine.AI.NavMeshAgent";
        private const int ModeCaught = 4, ModeEmerge = 5;
        private const float WalkMoveEnough = 0.335f;
        private const float WalkSpeedEnough = 0.05f;
        private const float CopyNudgeAbove = 0.745f;
        private const float CopyWarpAbove = 4.35f;
        private const float CopyCatchUpRate = 2.35f;
        private const float CopyTurnRate = 9.5f;
        private const float AnimatorSpeedDamp = 0.12f;

        // what the host last told everyone about one eventity
        private struct WalkSent
        {
            public bool Sent;
            public bool Walking;
            public int Mode;
            public int Mood;
            public Vector3 Destination;
            public float Speed;
            public int AnimState;
        }

        private static bool _walkStartLogged, _walkFailLogged, _nightListLogged;
        private static bool _agentReadBroken;
        private const int ModePatrol = 0, ModeInvestigate = 1, ModeSearch = 2, ModeChase = 3;
        private static int _copySpeedHash;
        private static bool _copySpeedHashRead;

        // host: read where an eventity is going and send it when that changed
        private static void SendWalkIfChanged(HostEventity eventity)
        {
            var body = eventity.Eventity;
            var agent = R.Get(body, "_agent");
            bool agentOn = agent != null && R.Get<bool>(agent, "enabled");
            int mode = Convert.ToInt32(R.Get(body, "_mode"));
            bool walking = agentOn && mode != ModeCaught && mode != ModeEmerge;

            var audio = R.Get(body, "enemyAudio");
            int mood = audio == null ? 0 : Convert.ToInt32(R.Get(audio, "_mood"));

            Vector3 at = body.transform.position;
            Vector3 destination = at;
            float speed = 0f;
            if (walking) ReadWhereItWalks(body, agent, mode, ref destination, ref speed);

            int animState = 0;
            if (eventity.Animator != null)
            {
                var info = R.Call(eventity.Animator, "GetCurrentAnimatorStateInfo", 0);
                animState = Convert.ToInt32(R.Get(info, "fullPathHash"));
            }

            eventity.Walking = walking;
            if (!WalkChanged(eventity.LastWalk, walking, mode, mood, destination, speed, animState)) return;

            var sent = new WalkSent();
            sent.Sent = true;
            sent.Walking = walking;
            sent.Mode = mode;
            sent.Mood = mood;
            sent.Destination = destination;
            sent.Speed = speed;
            sent.AnimState = animState;
            eventity.LastWalk = sent;

            var message = Protocol.W.Begin(Msg.EventityWalk);
            message.U16(eventity.Id);
            message.U8(walking ? (byte)1 : (byte)0);
            message.U8((byte)mode);
            message.U8((byte)mood);
            message.F32(destination.x);
            message.F32(destination.y);
            message.F32(destination.z);
            message.F32(speed);
            message.F32(at.x);
            message.F32(at.y);
            message.F32(at.z);
            message.F32(body.transform.eulerAngles.y);
            message.I32(animState);
            message.SendAll(SteamNet.SendReliable);
        }

        // where it walks, from the agent or the eventity's own fields
        private static void ReadWhereItWalks(Component body, object agent, int mode, ref Vector3 destination, ref float speed)
        {
            if (!_agentReadBroken)
            {
                try
                {
                    destination = (Vector3)R.Get(agent, "destination");
                    speed = R.Get<float>(agent, "speed");
                    return;
                }
                catch (Exception e)
                {
                    _agentReadBroken = true;
                    Plugin.Log.LogInfo("[Eventities] can't read where the agent walks (" + e.GetType().Name + "), using the eventity's own target and speeds");
                }
            }

            destination = (Vector3)R.Get(body, "_target");
            speed = SpeedForMode(body, mode);
        }

        private static float SpeedForMode(Component body, int mode)
        {
            if (mode == ModeChase) return R.Get<float>(body, "chaseSpeed");
            if (mode == ModeInvestigate) return R.Get<float>(body, "_investigateSpeed");
            if (mode == ModeSearch) return R.Get<float>(body, "investigateSpeed");
            return R.Get<float>(body, "patrolSpeed");
        }

        private static bool WalkChanged(WalkSent last, bool walking, int mode, int mood, Vector3 destination, float speed, int animState)
        {
            if (!last.Sent) return true;
            if (last.Walking != walking || last.Mode != mode || last.Mood != mood) return true;
            if (last.AnimState != animState) return true;
            if (!walking) return false;

            if (Dist(last.Destination, destination) > WalkMoveEnough) return true;
            if (Math.Abs(last.Speed - speed) > WalkSpeedEnough) return true;
            return false;
        }

        // everyone else: start, steer or stop the copy
        private static void OnEventityWalk(byte[] buf, int len)
        {
            if (!InEventRun()) return;
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            ushort id = reader.U16();
            bool walking = reader.U8() == 1;
            int mode = reader.U8();
            int mood = reader.U8();
            var destination = new Vector3(reader.F32(), reader.F32(), reader.F32());
            float speed = reader.F32();
            var at = new Vector3(reader.F32(), reader.F32(), reader.F32());
            float yaw = reader.F32();
            int animState = reader.I32();

            var copy = EventityCopyFor(id, at, yaw);
            if (copy == null || copy.Body == null) return;

            copy.LastHeard = Time.realtimeSinceStartup;
            copy.HostAt = at;
            copy.Target = at;
            copy.Yaw = yaw;
            SetCopyMode(copy, mode, mood);

            if (animState != 0 && animState != copy.State && copy.Animator != null)
            {
                copy.State = animState;
                R.Call(copy.Animator, "Play", animState, 0, 0f);
            }

            if (!walking)
            {
                StopWalking(copy);
                return;
            }
            if (!StartWalking(copy, id, at)) return;

            R.Set(copy.Agent, "speed", speed);
            R.Call(copy.Agent, "SetDestination", destination);
        }

        private static void SetCopyMode(EventityCopy copy, int mode, int mood)
        {
            if (copy.Script != null) R.Set(copy.Script, "_mode", mode);
            if (copy.Audio == null) copy.Audio = CoopBehaviour.GenericCall(copy.Body, "GetComponentInChildren", R.T(EnemyAudioT), true);
            if (copy.Audio != null) R.Set(copy.Audio, "_mood", mood);
        }

        private static bool StartWalking(EventityCopy copy, ushort id, Vector3 at)
        {
            if (copy.Walking) return true;

            if (copy.Agent == null) copy.Agent = CoopBehaviour.GenericCall(copy.Body, "GetComponent", R.T(NavAgentT));
            if (copy.Agent == null) return false;

            R.Set(copy.Agent, "enabled", true);
            if (!R.Get<bool>(copy.Agent, "isOnNavMesh")) R.Call(copy.Agent, "Warp", at);
            if (!R.Get<bool>(copy.Agent, "isOnNavMesh"))
            {
                R.Set(copy.Agent, "enabled", false);
                if (!_walkFailLogged) Plugin.Log.LogInfo($"[Eventities] couldn't put eventity {id} on the walkable map here, it follows the host's positions instead");
                _walkFailLogged = true;
                return false;
            }

            R.Set(copy.Agent, "updateRotation", false);
            copy.Walking = true;
            copy.Correction = Vector3.zero;
            if (!_walkStartLogged) Plugin.Log.LogInfo($"[Eventities] the host's eventities walk on their own here (eventity {id} started)");
            _walkStartLogged = true;
            return true;
        }

        private static void StopWalking(EventityCopy copy)
        {
            if (!copy.Walking) return;
            copy.Walking = false;
            copy.Correction = Vector3.zero;
            if (copy.Agent != null) R.Set(copy.Agent, "enabled", false);
        }

        // the host's real position, the copy eases back when it drifted
        private static void CorrectWalkingCopy(EventityCopy copy, Vector3 hostAt)
        {
            copy.HostAt = hostAt;
            Vector3 off = hostAt - copy.Body.transform.position;
            float distance = off.magnitude;

            if (distance > CopyWarpAbove)
            {
                R.Call(copy.Agent, "Warp", hostAt);
                copy.Correction = Vector3.zero;
                return;
            }
            if (distance > CopyNudgeAbove) copy.Correction = off;
            else copy.Correction = Vector3.zero;
        }

        // stuff that runs every frame for a walking copy
        private static void WalkingCopyTick(EventityCopy copy, float dt)
        {
            var velocity = (Vector3)R.Get(copy.Agent, "velocity");

            // pushing the drift back through the walking speed
            if (copy.Correction.sqrMagnitude > 0f)
            {
                float share = Mathf.Min(1f, dt * CopyCatchUpRate);
                Vector3 step = copy.Correction * share;
                copy.Correction -= step;
                if (copy.Correction.sqrMagnitude < 0.0025f) copy.Correction = Vector3.zero;
                if (dt > 0f)
                {
                    velocity += step * (1f / dt);
                    R.Set(copy.Agent, "velocity", velocity);
                }
            }

            float speed = velocity.magnitude;
            TurnCopyToward(copy, velocity, dt);
            AnimateWalkingCopy(copy, speed, dt);
        }

        private static void TurnCopyToward(EventityCopy copy, Vector3 velocity, float dt)
        {
            var flat = new Vector3(velocity.x, 0f, velocity.z);
            if (flat.sqrMagnitude < 0.01f) return;

            var t = copy.Body.transform;
            var facing = Quaternion.LookRotation(flat);
            float share = 1f - Mathf.Exp(-dt * CopyTurnRate);
            t.rotation = Quaternion.Slerp(t.rotation, facing, share);
        }

        // same as the eventity does for itself, walk speed into the animator
        private static void AnimateWalkingCopy(EventityCopy copy, float speed, float dt)
        {
            if (copy.Animator == null || copy.Script == null) return;
            if (!_copySpeedHashRead)
            {
                _copySpeedHashRead = true;
                _copySpeedHash = Convert.ToInt32(R.GetStatic(R.T(EventityT), "SpeedParameter"));
            }
            if (_copySpeedHash == 0) return;

            R.Call(copy.Animator, "SetFloat", _copySpeedHash, speed, AnimatorSpeedDamp, dt);

            float sprintSpeed = R.Get<float>(copy.Script, "sprintClipGroundSpeed");
            float fastest = R.Get<float>(copy.Script, "maxAnimatorSpeed");
            float playSpeed = 1f;
            if (sprintSpeed > 0f) playSpeed = Mathf.Max(1f, speed / sprintSpeed);
            if (fastest > 0f) playSpeed = Mathf.Min(playSpeed, fastest);
            R.Set(copy.Animator, "speed", playSpeed);
        }

        // the night keeps a list of its eventities, the heartbeat reads it
        private static void AddCopyToNight(EventityCopy copy, object night)
        {
            copy.Script = CoopBehaviour.GenericCall(copy.Body, "GetComponent", R.T(EventityT));
            if (copy.Script == null) return;
            _copyScripts.Add(R.Ptr(copy.Script));

            var list = R.Get(night, EventGameNames.EventityList);
            if (list == null) return;
            R.Call(list, "Add", copy.Script);

            if (_nightListLogged) return;
            _nightListLogged = true;
            Plugin.Log.LogInfo("[Eventities] the host's eventities count for the heartbeat here");
        }

        private static void TakeCopyFromNight(EventityCopy copy)
        {
            if (copy.Script == null) return;
            _copyScripts.Remove(R.Ptr(copy.Script));

            var night = EventNight();
            if (night == null) return;
            var list = R.Get(night, EventGameNames.EventityList);
            if (list != null) R.Call(list, "Remove", copy.Script);
        }
    }
}
