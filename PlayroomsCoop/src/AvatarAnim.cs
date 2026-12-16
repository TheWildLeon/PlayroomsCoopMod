using System;
using UnityEngine;

namespace PlayroomsCoop
{
    internal partial class Avatar
    {
        private bool _air, _sliding, _carrying, _sucking, _hasToolPose, _toolShown, _animStarted, _flashOn;
        private Transform _flashPivot;
        private Behaviour _flash;
        private float _nextFlashTry;
        private byte _tool;
        private Vector3 _toolPos, _toolTarget, _animPos;
        private Quaternion _toolRot, _toolTargetRot;
        private float _speed, _forward, _side, _phase, _airBlend, _slideBlend;

        public float StandHeight => _standH;

        public void SetAnim(in PoseState s)
        {
            _flashOn = s.FlashOn;
            _air = s.Air; _sliding = s.Sliding; _carrying = s.Carrying; _sucking = s.Sucking;
            if (_tool != s.Tool) _toolShown = false;
            _tool = s.Tool;
            _hasToolPose = s.HasToolPose;
            _toolTarget = s.ToolPos; _toolTargetRot = s.ToolRot;
        }

        public void Animate(bool air, bool sliding, bool carrying, float dt)
        {
            if (_root == null || dt <= 0f) return;
            float dx = _pos.x - _animPos.x, dz = _pos.z - _animPos.z;
            _animPos = _pos;
            // a teleport is not a step
            if (!_animStarted || dx * dx + dz * dz > 4f) { _animStarted = true; dx = dz = 0f; }

            float yaw = _yaw * Mathf.Deg2Rad, sin = Mathf.Sin(yaw), cos = (float)Math.Cos(yaw);
            float k = 1f - Mathf.Exp(-dt * 12f);
            _forward += ((dx * sin + dz * cos) / dt - _forward) * k;
            _side += ((dx * cos - dz * sin) / dt - _side) * k;
            _speed = Mathf.Sqrt(_forward * _forward + _side * _side);
            _airBlend += ((air && !sliding ? 1f : 0f) - _airBlend) * k;
            _slideBlend += ((sliding ? 1f : 0f) - _slideBlend) * k;

            float eye = Mathf.Clamp(_standH > 0f ? Mathf.Min(_eyeH, _standH) : _eyeH, 0.45f, 2.4f);
            float walk = Mathf.Clamp01(_speed / 2.5f) * (1f - _airBlend) * (1f - _slideBlend);
            _phase = (_phase + _speed * dt * 3.2f) % ((float)Math.PI * 2f);
            float stride = Mathf.Min(0.12f + _speed * 0.045f, 0.4f) * walk;
            float dirF = _speed > 0.05f ? _forward / _speed : 1f, dirS = _speed > 0.05f ? _side / _speed : 0f;

            for (int i = 0; i < 2; i++)
            {
                float side = i == 0 ? -1f : 1f;
                float p = _phase + i * (float)Math.PI, swing = Mathf.Sin(p), lift = Mathf.Max(0f, (float)Math.Cos(p));
                _feet[i].localPosition = new Vector3(
                    side * 0.13f + swing * stride * dirS,
                    -eye + 0.06f + lift * 0.14f * walk + _airBlend * 0.16f + _slideBlend * 0.1f,
                    0.06f + swing * stride * dirF - _airBlend * side * 0.12f + _slideBlend * 0.45f);
                _feet[i].localRotation = Quaternion.Euler(_airBlend * 30f - _slideBlend * 60f - swing * 20f * walk, 0f, 0f);

                var hand = new Vector3(
                    side * (Radius + 0.06f + _airBlend * 0.1f + _slideBlend * 0.08f),
                    -eye * 0.42f + _airBlend * 0.3f + Mathf.Abs(swing) * 0.05f * walk,
                    0.08f - swing * stride * 0.8f * dirF - _slideBlend * 0.15f);
                if (carrying) hand = new Vector3(side * 0.2f, -eye * 0.32f, 0.42f);
                // both hands sat at the broom model's pivot, down by the head
                // else if (_toolShown) hand = new Vector3(_toolPos.x + side * 0.05f, _toolPos.y - i * 0.06f, _toolPos.z);
                else if (_toolShown && _tool == Protocol.HeldBroom && _hasBroomGrips) hand = BroomGrip(i);
                else if (_toolShown) hand = new Vector3(_toolPos.x + side * 0.05f, _toolPos.y - i * 0.06f, _toolPos.z);
                _hands[i].localPosition = Vector3.Lerp(_hands[i].localPosition, hand, 1f - Mathf.Exp(-dt * 24f));
            }

            // body hangs from the head and swings with the lean
            float bob = Mathf.Abs(Mathf.Sin(_phase)) * 0.035f * walk;
            float lean = Mathf.Clamp(_forward * 1.6f, -8f, 10f) * (1f - _slideBlend) - _slideBlend * 35f;
            float roll = Mathf.Clamp(-_side * 1.4f, -7f, 7f);
            float half = _top.localPosition.y - _mid.localPosition.y;
            float lx = Mathf.Sin(roll * Mathf.Deg2Rad) * half, lz = -Mathf.Sin(lean * Mathf.Deg2Rad) * half;
            var top = _top.localPosition + new Vector3(0f, -bob, 0f);
            _top.localPosition = top;
            _eyes.localPosition = top;
            _mid.localRotation = Quaternion.Euler(lean, 0f, roll);
            _mid.localPosition = new Vector3(lx, _mid.localPosition.y - bob * 0.5f, lz);
            _bottom.localPosition = new Vector3(lx * 2f, _bottom.localPosition.y, lz * 2f);
        }

        // one hand at the top of the handle, the other halfway down
        private Vector3 BroomGrip(int hand)
        {
            Vector3 grip = hand == 0 ? _broomTopGrip : _broomLowerGrip;
            return _toolPos + _toolRot * grip;
        }

        private void TickToolPose(float k)
        {
            var model = _tool == Protocol.HeldBroom ? _gameBroom : _tool == Protocol.HeldHandVac ? _handVac : null;
            if (model == null || !_hasToolPose) { _toolShown = false; return; }
            if (!_toolShown) { _toolPos = _toolTarget; _toolRot = _toolTargetRot; _toolShown = true; }
            _toolPos = Vector3.Lerp(_toolPos, _toolTarget, k);
            _toolRot = Nlerp(_toolRot, _toolTargetRot, k);
            var shown = _toolPos;
            // suction shake, made up here
            if (_sucking)
            {
                float t = Time.realtimeSinceStartup * 55f;
                shown += new Vector3(Mathf.Sin(t), Mathf.Sin(t * 1.3f + 1f), 0f) * 0.004f;
            }
            model.localPosition = shown;
            model.localRotation = _toolRot;
        }

        private void TickFlash()
        {
            if (_flash == null && _flashOn && Time.realtimeSinceStartup >= _nextFlashTry)
            {
                _nextFlashTry = Time.realtimeSinceStartup + 3.1f;
                _flashPivot = new GameObject("Flashlight").transform;
                _flashPivot.SetParent(_root.transform, false);
                _flash = World.BuildFlashlight(_flashPivot);
                if (_flash == null) { UnityEngine.Object.Destroy(_flashPivot.gameObject); _flashPivot = null; }
            }
            if (_flash == null) return;
            _flashPivot.localRotation = Quaternion.Euler(Mathf.Clamp(_pitch, -89f, 89f), 0f, 0f);
            if (_flash.enabled != _flashOn) _flash.enabled = _flashOn;
        }

        private static Quaternion Nlerp(Quaternion a, Quaternion b, float k)
        {
            float s = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0f ? -k : k, j = 1f - k;
            float x = a.x * j + b.x * s, y = a.y * j + b.y * s, z = a.z * j + b.z * s, w = a.w * j + b.w * s;
            float n = Mathf.Sqrt(x * x + y * y + z * z + w * w);
            return n < 1e-5f ? new Quaternion(0f, 0f, 0f, 1f) : new Quaternion(x / n, y / n, z / n, w / n);
        }
    }

    internal static partial class World
    {
        // copy of the game's flashlight, no sounds
        internal static Behaviour BuildFlashlight(Transform parent)
        {
            if (_localFlash == null) return null;
            try
            {
                var go = UnityEngine.Object.Instantiate(_localFlash.gameObject);
                go.transform.SetParent(parent, false);
                go.name = "PlayroomsCoop_Flashlight";
                foreach (var c in go.GetComponents<Component>())
                {
                    string n = R.Get<string>(R.Call(c, "GetIl2CppType"), "Name");
                    if (n.StartsWith("AudioSourceOutput")) UnityEngine.Object.DestroyImmediate(c);
                }
                var sounds = CoopBehaviour.GenericCall(go, "GetComponents", R.T("UnityEngine.AudioSource"));
                foreach (var sound in R.Items(sounds))
                {
                    UnityEngine.Object.DestroyImmediate(sound as UnityEngine.Object);
                }
                go.transform.localPosition = new Vector3(0.18f, -0.12f, 0.35f);
                go.transform.localRotation = Quaternion.identity;
                var light = CoopBehaviour.GenericCall(go, "GetComponent", R.T("UnityEngine.Light")) as Behaviour;
                light.enabled = false;
                Plugin.Log.LogInfo("[Avatars] showing another player's flashlight");
                return light;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Avatars] flashlight copy failed: " + e.Message);
                return null;
            }
        }

        private static object _slideB, _carryB, _flashB, _animWorld;
        private static Behaviour _localFlash;
        private static float _nextAnimFind;
        private static bool _animWarned;

        // what we're doing and where our tool is, for the pose packet
        internal static void CapturePlayerAnim(float now, Vector3 cam, ref PoseState s)
        {
            if (!_connected) return;
            try
            {
                if (!R.Same(_animWorld, _ballService) && now >= _nextAnimFind)
                {
                    _nextAnimFind = now + 2.3f;
                    _slideB = MenuInput.FindPlayerBehaviour("SlideBehaviour");
                    _carryB = MenuInput.FindPlayerBehaviour("CarryBehaviour");
                    _flashB = MenuInput.FindPlayerBehaviour("FlashlightBehaviour");
                    _localFlash = _flashB == null ? null : R.Get(R.Get(_flashB, "FlashlightBehaviourData"), "LightSource") as Behaviour;
                    _animWorld = _slideB != null && _carryB != null ? _ballService : null;
                }
                if (R.Same(_animWorld, _ballService))
                {
                    s.Sliding = Convert.ToBoolean(R.Get(_slideB, "IsSliding"));
                    s.Carrying = Convert.ToBoolean(R.Get(R.Get(_carryB, "CarryBehaviourState"), "IsCarrying"));
                    // is the light actually on
                    s.FlashOn = _localFlash != null && _localFlash.enabled;
                }

                object held = null;
                if (s.Tool == Protocol.HeldHandVac)
                {
                    var vac = FindHandVac(now);
                    s.Sucking = vac != null && Convert.ToBoolean(R.Get(vac, "IsSucking"));
                    if (_handVacHoldKnown) held = _handVacVisual;
                }
                else if (s.Tool == Protocol.HeldBroom && _broomHoldKnown) held = _broomVisual;
                if (!Alive(held)) return;

                var vis = ((GameObject)held).transform;
                Vector3 d = vis.position - cam;
                if (d.sqrMagnitude > 9f) return;
                Quaternion q = vis.rotation;
                float yaw = s.Yaw * Mathf.Deg2Rad, sin = Mathf.Sin(yaw), cos = (float)Math.Cos(yaw);
                float qs = -Mathf.Sin(yaw * 0.5f), qc = (float)Math.Cos(yaw * 0.5f);
                s.ToolPos = new Vector3(d.x * cos - d.z * sin, d.y, d.x * sin + d.z * cos);
                s.ToolRot = new Quaternion(qc * q.x + qs * q.z, qc * q.y + qs * q.w, qc * q.z - qs * q.x, qc * q.w - qs * q.y);
                s.HasToolPose = true;
            }
            catch (Exception e)
            {
                if (_animWarned) return;
                _animWarned = true;
                Plugin.Log.LogWarning("[Avatars] reading the player's animation failed: " + ((e as System.Reflection.TargetInvocationException)?.InnerException ?? e).Message);
            }
        }
    }
}
