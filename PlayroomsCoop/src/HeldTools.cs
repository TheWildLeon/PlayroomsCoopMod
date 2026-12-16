using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    internal static partial class World
    {
        // private static object _localHandVac, _localHandVacWorld;
        private static object _localHandVac;
        private static IntPtr _handVacWorld;
        private static float _nextHandVacFind, _nextHandVacCapture;
        private static object _handVacVisual;
        private static Vector3 _handVacHoldPos;
        private static Quaternion _handVacHoldRot;
        private static bool _handVacHoldKnown;

        // what's actually in the hand, the broom behaviour can stay switched on with nothing held (like in the eventarea)
        // private static object _localToolBelt, _localToolBeltWorld;
        private static object _localToolBelt;
        private static IntPtr _toolBeltWorld;
        private static float _nextToolBeltFind;
        private static string _lastEquippedTool = "";

        // tried this first, only checked for an empty hand, but the eventarea still said the broom was out
        // private static bool HoldingNothing(float now)
        // {
        //     object world = Alive(_ballService) ? _ballService : null;
        //     bool known = _localToolBelt != null && Alive(_localToolBelt) && R.Same(world, _localToolBeltWorld);
        //     if (!known && now >= _nextToolBeltFind)
        //     {
        //         _nextToolBeltFind = now + 2.3f;
        //         _localToolBelt = MenuInput.FindPlayerBehaviour("ToolBehaviour");
        //         _localToolBeltWorld = _localToolBelt != null ? world : null;
        //         known = _localToolBelt != null;
        //     }
        //     if (!known) return false;
        //
        //     string equipped = R.Get<string>(_localToolBelt, "EquippedToolId") ?? "";
        //     if (equipped != _lastEquippedTool)
        //     {
        //         _lastEquippedTool = equipped;
        //         Plugin.Log.LogInfo($"[Tools] holding: {(equipped.Length == 0 ? "nothing" : equipped)}");
        //     }
        //     return equipped.Length == 0;
        // }
        private static bool HoldingNothing(float now)
        {
            string equipped = EquippedTool(now);
            if (equipped == null) return false;
            return equipped.Length == 0;
        }

        // no tool belt meant broom, but the broom behaviour is always on so everyone had one
        // if (equipped == null) return true;
        internal static bool HoldingBroom(float now)
        {
            string equipped = EquippedTool(now);
            if (equipped == null) return false;
            return equipped.IndexOf("shovel", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool HoldingHandVac(float now)
        {
            string equipped = EquippedTool(now);
            if (equipped == null) return true;
            return equipped.IndexOf("handvac", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // null when the tool belt isn't found, then the old checks decide
        // didnt say when the tool belt went missing, and holding only logged once for every world
        // private static string EquippedTool(float now)
        // {
        //     object world = Alive(_ballService) ? _ballService : null;
        //     bool known = _localToolBelt != null && Alive(_localToolBelt) && R.Same(world, _localToolBeltWorld);
        //     if (!known && now >= _nextToolBeltFind)
        //     {
        //         _nextToolBeltFind = now + 2.3f;
        //         _localToolBelt = MenuInput.FindPlayerBehaviour("ToolBehaviour");
        //         _localToolBeltWorld = _localToolBelt != null ? world : null;
        //         known = _localToolBelt != null;
        //     }
        //     if (!known) return null;
        private static bool _toolBeltMissingLogged;

        // the tool belt isnt a unity object, so Alive said no every time and it was forgotten right after each search
        // object world = Alive(_ballService) ? _ballService : null;
        // bool known = _localToolBelt != null && Alive(_localToolBelt) && R.Same(world, _localToolBeltWorld);
        private static string EquippedTool(float now)
        {
            IntPtr world = Alive(_ballService) ? R.Ptr(_ballService) : IntPtr.Zero;
            bool known = _localToolBelt != null && world == _toolBeltWorld;
            if (!known && now >= _nextToolBeltFind)
            {
                _nextToolBeltFind = now + 2.3f;
                _localToolBelt = MenuInput.FindPlayerBehaviour("ToolBehaviour");
                _toolBeltWorld = _localToolBelt != null ? world : IntPtr.Zero;
                known = _localToolBelt != null;
                LogToolBeltSearch(known);
            }
            if (!known) return null;

            string equipped = R.Get<string>(_localToolBelt, "EquippedToolId") ?? "";
            if (equipped != _lastEquippedTool)
            {
                _lastEquippedTool = equipped;
                Plugin.Log.LogInfo($"[Tools] holding: {(equipped.Length == 0 ? "nothing" : equipped)}");
            }
            return equipped;
        }

        // Local tool
        internal static byte LocalTool(float now)
        {
            if (!_connected) return 0;
            try
            {
                if (HoldingNothing(now)) return 0;
                var shovel = FindShovel();
                // if (shovel != null && Convert.ToBoolean(R.Get(shovel, "IsBehaviourActive"))) return Protocol.HeldBroom;
                if (shovel != null && Convert.ToBoolean(R.Get(shovel, "IsBehaviourActive")) && HoldingBroom(now)) return Protocol.HeldBroom;
                var vac = FindHandVac(now);
                // if (vac != null && Convert.ToBoolean(R.Get(vac, "IsBehaviourActive"))) return Protocol.HeldHandVac;
                if (vac != null && Convert.ToBoolean(R.Get(vac, "IsBehaviourActive")) && HoldingHandVac(now)) return Protocol.HeldHandVac;
            }
            catch { }
            return 0;
        }

        // log lines for what each player holds and sends
        private const float ToolLogGap = 3.35f;

        private static string _lastSentTools = "", _sentToolsNow = "";
        private static float _lastSentToolsAt = -99f;
        private static int _sentToolChanges;

        private static readonly Dictionary<ulong, string> _lastSeenTools = new Dictionary<ulong, string>();
        private static readonly Dictionary<ulong, float> _lastSeenToolsAt = new Dictionary<ulong, float>();

        private static void LogToolBeltSearch(bool found)
        {
            if (found)
            {
                _lastEquippedTool = null;
                _toolBeltMissingLogged = false;
                return;
            }

            if (_toolBeltMissingLogged) return;
            _toolBeltMissingLogged = true;
            Plugin.Log.LogInfo("[Tools] tool belt not found here; sending no broom");
        }

        private static string ToolFlagsText(bool sweeping, byte tool)
        {
            string held = "nothing";
            if (tool == Protocol.HeldBroom) held = "broom";
            if (tool == Protocol.HeldHandVac) held = "hand vacuum";
            return $"holding {held}, sweeping {(sweeping ? "yes" : "no")}";
        }

        private static string BroomReasonText(float now)
        {
            string equipped = EquippedTool(now);
            string belt = equipped == null ? "not found" : (equipped.Length == 0 ? "nothing" : equipped);

            string broomOn = "not found";
            var shovel = FindShovel();
            if (shovel != null) broomOn = Convert.ToBoolean(R.Get(shovel, "IsBehaviourActive")) ? "on" : "off";

            bool swept = now - _lastLocalSweep < 0.4f;
            return $"tool belt {belt}, broom behaviour {broomOn}, swept just now {(swept ? "yes" : "no")}";
        }

        internal static void LogSentTools(bool sweeping, byte tool, float now)
        {
            string flags = ToolFlagsText(sweeping, tool);
            if (flags != _sentToolsNow)
            {
                _sentToolsNow = flags;
                _sentToolChanges++;
            }

            if (flags == _lastSentTools) return;
            if (now - _lastSentToolsAt < ToolLogGap) return;

            string reason;
            try { reason = BroomReasonText(now); }
            catch (Exception e) { reason = "couldn't read why: " + e.Message; }
            Plugin.Log.LogInfo($"[Tools] sending: {flags} ({reason}; {_sentToolChanges} changes since the last line)");

            _lastSentTools = flags;
            _lastSentToolsAt = now;
            _sentToolChanges = 0;
        }

        internal static void LogSeenTools(Net.Peer peer, bool sweeping, byte tool, bool broomShown, float now)
        {
            string line = ToolFlagsText(sweeping, tool) + $", broom shown {(broomShown ? "yes" : "no")}";

            _lastSeenTools.TryGetValue(peer.Id, out string last);
            if (line == last) return;

            _lastSeenToolsAt.TryGetValue(peer.Id, out float lastAt);
            if (last != null && now - lastAt < ToolLogGap) return;

            _lastSeenTools[peer.Id] = line;
            _lastSeenToolsAt[peer.Id] = now;
            Plugin.Log.LogInfo($"[Tools] {peer.Name} sends: {line}");
        }

        // same as the tool belt, the hand vacuum behaviour isnt a unity object so it was searched for again and again
        // object world = Alive(_ballService) ? _ballService : null;
        // if (_localHandVac != null && Alive(_localHandVac) && R.Same(world, _localHandVacWorld)) return _localHandVac;
        private static object FindHandVac(float now)
        {
            IntPtr world = Alive(_ballService) ? R.Ptr(_ballService) : IntPtr.Zero;
            if (_localHandVac != null && world == _handVacWorld) return _localHandVac;
            if (now < _nextHandVacFind) return null;
            _nextHandVacFind = now + 2.3f;
            _localHandVac = MenuInput.FindPlayerBehaviour("HandVacuumBehaviour");
            _handVacWorld = _localHandVac != null ? world : IntPtr.Zero;
            return _localHandVac;
        }

        // Hold capture
        private static void CaptureHandVacHold(float now)
        {
            if (now < _nextHandVacCapture) return;
            _nextHandVacCapture = now + 1.13f;
            var vac = FindHandVac(now);
            if (vac == null || !Convert.ToBoolean(R.Get(vac, "IsBehaviourActive"))) return;
            var data = R.Get(vac, "HandVacuumBehaviourData");
            var vis = data != null ? R.Get(data, "ToolVisualTransform") as Transform : null;
            if (vis == null || !Convert.ToBoolean(R.Get(vis.gameObject, "activeInHierarchy"))) return;
            var cam = R.GetStatic(R.T("UnityEngine.Camera"), "main") as Component;
            if (cam == null) return;
            var ct = cam.transform; var fwd = ct.forward;
            var pivot = new GameObject("PlayroomsCoop_HandVacPivot").transform;
            pivot.position = ct.position;
            pivot.rotation = Quaternion.Euler(0f, Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg, 0f);
            var probe = new GameObject("PlayroomsCoop_HandVacProbe").transform;
            try
            {
                probe.position = vis.position; probe.rotation = vis.rotation;
                probe.SetParent(pivot, true);
                _handVacHoldPos = R.Get<Vector3>(probe, "localPosition");
                _handVacHoldRot = R.Get<Quaternion>(probe, "localRotation");
                bool first = !_handVacHoldKnown;
                _handVacVisual = vis.gameObject; _handVacHoldKnown = true;
                if (first) Plugin.Log.LogInfo($"[Tools] hand vacuum model found: held at {_handVacHoldPos} from the camera");
            }
            finally { UnityEngine.Object.Destroy(probe.gameObject); UnityEngine.Object.Destroy(pivot.gameObject); }
        }

        // before malionaro's changes
        // internal static bool BuildGameHandVac(Transform parent, out Transform root)
        internal static bool BuildGameHandVac(Transform parent, out Transform root, out HandVacFx fx)
        {
            // before malionaro's changes
            // root = null;
            // if (!_handVacHoldKnown || !Alive(_handVacVisual)) return false;
            // if (!CopyModel(_handVacVisual, parent, _handVacHoldPos, _handVacHoldRot, "PlayroomsCoop_GameHandVac", out root, out int parts)) return false;
            // Plugin.Log.LogInfo($"[Tools] showing the hand vacuum on the other player ({parts} parts)");
            root = null; fx = null;
            var vac = FindHandVac(Time.realtimeSinceStartup);
            var data = vac != null ? R.Get(vac, "HandVacuumBehaviourData") : null;
            // model is there even if never held, just switched off
            var vis = _handVacHoldKnown && Alive(_handVacVisual) ? ((GameObject)_handVacVisual).transform : data != null ? R.Get(data, "ToolVisualTransform") as Transform : null;
            if (vis == null) return false;
            var hold = _handVacHoldKnown ? _handVacHoldPos : new Vector3(0.22f, -0.32f, 0.45f);
            var cyclone = data != null ? R.Get(data, "CycloneRoot") as Transform : null;
            var nozzle = data != null ? R.Get(data, "Nozzle") as Transform : null;
            if (!CopyModel(vis.gameObject, parent, hold, _handVacHoldKnown ? _handVacHoldRot : Quaternion.identity, "PlayroomsCoop_GameHandVac", out root, out int parts, cyclone)) return false;
            if (cyclone != null && nozzle != null && Plugin.ShowHandVacEffects.Value)
                fx = HandVacFx.Create(vac, root, Marker(root, vis, cyclone), Marker(root, vis, nozzle));
            Plugin.Log.LogInfo($"[Tools] showing the hand vacuum on the other player ({parts} parts{(fx != null ? ", with its effects" : "")})");
            return true;
        }

        // empty marker in the copy
        private static Transform Marker(Transform copy, Transform vis, Transform original)
        {
            var m = new GameObject(original.name).transform;
            m.SetParent(copy, false);
            var inv = Quaternion.Inverse(vis.rotation);
            m.localPosition = inv * (original.position - vis.position);
            m.localRotation = inv * original.rotation;
            return m;
        }
    }
}
