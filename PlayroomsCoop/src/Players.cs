using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace PlayroomsCoop
{
    public partial class CoopBehaviour
    {
        private static float GlowValue => Mathf.Clamp(Plugin.Glow.Value, 0f, 3f);
        private static Color MyColor => Net.ColorFor(Net.MySlot, Net.MyColor);
        [HideFromIl2Cpp]
        private static Color PeerColor(Net.Peer p) => Net.ColorFor(p.Slot, p.Color);

        // floor under the player's feet, nearest of a few rays around the body so a rim still counts
        private const float FootprintRadius = 0.21f;
        private const float FloorRayLength = 3f;
        private const float TooCloseForFloor = 0.35f;
        private static readonly Vector3[] FootprintOffsets =
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(FootprintRadius, 0f, 0f),
            new Vector3(-FootprintRadius, 0f, 0f),
            new Vector3(0f, 0f, FootprintRadius),
            new Vector3(0f, 0f, -FootprintRadius),
        };

        private static float FloorBelow(Vector3 eye, Transform body)
        {
            Vector3 centre = eye;
            if (body != null) centre = new Vector3(body.position.x, eye.y, body.position.z);

            float nearest = 1.6f;
            bool hitAnything = false;
            foreach (var offset in FootprintOffsets)
            {
                Vector3 from = centre + offset;
                if (!Physics.Raycast(from, Vector3.down, out RaycastHit hit, FloorRayLength, ~0, QueryTriggerInteraction.Ignore)) continue;
                if (hit.distance < TooCloseForFloor) continue;
                if (hitAnything && hit.distance >= nearest) continue;
                nearest = hit.distance;
                hitAnything = true;
            }
            return nearest;
        }

        private void EnsureAvatars()
        {
            if (_local == null || !_local.Alive) _local = new Avatar(Net.Label(Net.MySlot), MyColor, true, GlowValue);
        }

        [HideFromIl2Cpp]
        private Avatar AvatarFor(Net.Peer p)
        {
            if (_avatars.TryGetValue(p.Id, out var av) && av.Alive) return av;
            av = new Avatar(Net.Label(p.Slot), PeerColor(p), false, GlowValue);
            av.SetVisible(false);
            _avatars[p.Id] = av;
            return av;
        }

        private void RefreshAvatarColors()
        {
            if (_local != null && _local.Alive) { _local.SetColor(MyColor, GlowValue); _local.Label = Net.Label(Net.MySlot); }
            foreach (var kv in _avatars)
            {
                var p = Net.Get(kv.Key);
                if (p == null || !kv.Value.Alive) continue;
                kv.Value.SetColor(PeerColor(p), GlowValue); kv.Value.Label = Net.Label(p.Slot);
            }
        }

        private void DestroyAvatars()
        {
            _local?.Destroy(); _local = null;
            foreach (var av in _avatars.Values) av.Destroy();
            _avatars.Clear();
        }

        // bubble around other players, they hide while our camera is inside it
        private const float HideCloserThan = 0.615f;
        private const float ShowFartherThan = 0.835f;

        private const float ShowAgainAfter = 0.185f;
        private Component _lastDrawingCamera;
        private bool _cameraSwapLogged;

        // showed them again the frame the distance looked far, which blinked when the drawing camera jumped for a frame
        // [HideFromIl2Cpp]
        // private void HideIfTooClose(Avatar av, Component myCamera)
        // {
        //     if (myCamera == null || !av.HasPose) { av.SetTooClose(false); return; }
        //
        //     Vector3 between = av.HeadPosition - myCamera.transform.position;
        //     float distance = Mathf.Sqrt(between.sqrMagnitude);
        //     if (distance < HideCloserThan) av.SetTooClose(true);
        //     else if (distance > ShowFartherThan) av.SetTooClose(false);
        // }
        [HideFromIl2Cpp]
        private void HideIfTooClose(Avatar av, Component myCamera, float now)
        {
            // showed them again when there was no camera for a frame, and only looked at the head so bodies still showed
            // if (myCamera == null || !av.HasPose) { av.SetTooClose(false); return; }
            //
            // Vector3 between = av.HeadPosition - myCamera.transform.position;
            // float distance = Mathf.Sqrt(between.sqrMagnitude);
            if (!av.HasPose) { av.SetTooClose(false); return; }
            if (myCamera == null) return;

            float distance = av.DistanceFromBody(myCamera.transform.position);
            if (distance < HideCloserThan)
            {
                av.FarSince = -1f;
                av.SetTooClose(true);
                return;
            }
            if (distance <= ShowFartherThan) return;

            if (av.FarSince < 0f) av.FarSince = now;
            if (now - av.FarSince >= ShowAgainAfter) av.SetTooClose(false);
        }

        [HideFromIl2Cpp]
        private void NoteCameraSwap(Component myCamera)
        {
            if (myCamera == null) return;
            bool swapped = _lastDrawingCamera != null && !R.Same(_lastDrawingCamera, myCamera);
            _lastDrawingCamera = myCamera;
            if (!swapped || _cameraSwapLogged) return;

            _cameraSwapLogged = true;
            Plugin.Log.LogInfo($"[Avatars] the drawing camera changed to '{myCamera.gameObject.name}' (other players stay hidden up close for {ShowAgainAfter:0.00} s after it looks far)");
        }

        [HideFromIl2Cpp]
        private void UpdatePoses(float now, float dt)
        {
            EnsureAvatars();
            bool inWorld = World.InGameWorld();
            // the camera that's drawing right now, hiding spots and catches swap it
            var myCamera = inWorld ? R.GetStatic(R.T("UnityEngine.Camera"), "main") as Component : null;
            NoteCameraSwap(myCamera);
            foreach (var kv in _avatars)
            {
                var p = Net.Get(kv.Key);
                var av = kv.Value;
                if (p == null || !av.Alive) continue;
                av.Tick(dt);
                av.CheckParts();
                // HideIfTooClose(av, myCamera);
                HideIfTooClose(av, myCamera, now);
                p.Head = av.HasPose ? av.HeadPosition : (Vector3?)null;
                if (now - p.LastRecv < 2f && p.StateAt > 0f && now - p.StateAt > 5f && now - p.NoStateLogged > 30f)
                {
                    p.NoStateLogged = now;
                    Plugin.Log.LogWarning($"[Avatars] {p.Name} is connected but no position has arrived for {now - p.StateAt:0} s");
                }
                if (!inWorld || !p.InWorld) av.SetVisible(false);
            }

            if (!inWorld)
            {
                _local.SetVisible(false);
                if (now >= _nextSend)
                {
                    _nextSend = now + 0.5f;
                    var hidden = _lastPose; hidden.InWorld = false; hidden.Seq = ++_seq;
                    Protocol.SendState(hidden);
                }
                return;
            }
            _local.SetVisible(true);

            var cam = FindPlayerCamera(now);
            if (cam == null)
            {
                if (now >= _nextSend) { _nextSend = now + 0.5f; Protocol.SendState(_lastPose); }
                return;
            }

            Transform t = cam.transform;
            Vector3 pos = t.position;
            Vector3 fwd = t.forward;
            float yaw = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
            float pitch = -Mathf.Asin(Mathf.Clamp(fwd.y, -1f, 1f)) * Mathf.Rad2Deg;

            bool detached = false;
            var body = World.PlayerBody();
            if (body != null)
            {
                Vector3 bp = body.position;
                float dx = pos.x - bp.x, dz = pos.z - bp.z;
                detached = dx * dx + dz * dz > 0.35f * 0.35f ||
                           (_hasBodyOffset && Math.Abs(pos.y - bp.y - _bodyEyeOffset) > 0.9f);
                if (!detached)
                {
                    _bodyEyeOffset = pos.y - bp.y; _hasBodyOffset = true;
                    _attachedYaw = yaw; _attachedPitch = pitch;
                }
                else
                {
                    pos = new Vector3(bp.x, bp.y + (_hasBodyOffset ? _bodyEyeOffset : 1.6f), bp.z);
                    yaw = _attachedYaw; pitch = _attachedPitch;
                }
            }

            bool air = false;
            if (!detached)
            {
                // one ray from the camera missed the rim at ledges and desk edges, so the body hung down past them
                // float measured = 1.6f;
                // if (Physics.Raycast(pos, Vector3.down, out RaycastHit hit, 3f, ~0, QueryTriggerInteraction.Ignore))
                //     measured = hit.distance;
                float measured = FloorBelow(pos, body);
                if (_local.StandHeight > 0f && measured > _local.StandHeight + 0.2f) air = true;
                _eyeH = Mathf.Lerp(_eyeH, Mathf.Clamp(measured, 0.45f, 2.4f), 1f - Mathf.Exp(-dt * 10f));
            }

            _local.SetImmediate(pos, yaw, pitch, _eyeH);
            _local.Animate(air, _lastPose.Sliding, _lastPose.Carrying, dt);
            World.LocalHead = pos;

            int rate = Mathf.Clamp(Plugin.SendRate.Value, 10, 60);
            if (now >= _nextSend)
            {
                _nextSend = now + 1f / rate;
                _lastPose = new PoseState { Seq = ++_seq, X = pos.x, Y = pos.y, Z = pos.z, Yaw = yaw, Pitch = pitch, EyeHeight = _eyeH, InWorld = true, Sweeping = World.LocalSweeping(now), Tool = World.LocalTool(now) };
                _lastPose.Air = air;
                World.CapturePlayerAnim(now, t.position, ref _lastPose);
                _lastPose.HasNoise = World.LocalNoiseRadius(out _lastPose.Noise);
                Protocol.SendState(_lastPose);
                World.LogSentTools(_lastPose.Sweeping, _lastPose.Tool, now);
            }
        }

        [HideFromIl2Cpp]
        private Camera FindPlayerCamera(float now)
        {
            if (_cam != null && _cam.isActiveAndEnabled && now - _lastCamSearch < 1f) return _cam;
            _lastCamSearch = now;

            var main = Camera.main;
            if (main != null && main.isActiveAndEnabled) return _cam = main;

            try
            {
                foreach (var bs in R.FindAll(R.T("TwoPixels.Ball.BallService")))
                {
                    if (R.Call(bs, "GetCamera") is Camera c && c != null) return _cam = c;
                }
            }
            catch { /* game not loaded */ }
            return _cam = null;
        }
    }
}
