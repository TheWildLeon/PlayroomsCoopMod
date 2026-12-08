using System;
using UnityEngine;

namespace PlayroomsCoop
{
    // Splashes and wading ripples are only drawn for the local player by the game. Show the other players' too.
    internal static partial class World
    {
        private const string WaterSplashT = "TwoPixels.Player.WaterSplashBehaviour";
        private const byte WaterSplash = 0, WaterWade = 1;
        public static readonly Feature Water = new Feature("Water", true);
        private static bool _showingWater;
        private static object _localWater, _waterWorld;
        private static float _nextWaterFind;

        private static void WaterHooks()
        {
            var t = R.T(WaterSplashT);
            R.Patch(t, "SpawnEffect", 2, typeof(Hooks), null, nameof(Hooks.WaterSplashPostfix));
            R.Patch(t, "TryWadeRipple", 2, typeof(Hooks), nameof(Hooks.WadePrefix), nameof(Hooks.WadePostfix));
        }

        internal static float WadeTime(object behaviour) { try { return R.Get<float>(behaviour, "_lastWadeTime"); } catch { return 0f; } }

        internal static void OnLocalWater(byte kind, Vector3 at, float strength)
        {
            if (!_connected || _showingWater || !Water.Enabled) return;
            var w = Protocol.W.Begin(Msg.WaterFx);
            w.U8(kind); w.F32(at.x); w.F32(at.y); w.F32(at.z); w.F32(strength);
            w.SendAll(SteamNet.SendUnreliable);
        }

        private static object LocalWater()
        {
            if (Alive(_ballService) && R.Same(_waterWorld, _ballService) && _localWater != null) return _localWater;
            float now = Time.realtimeSinceStartup;
            if (now < _nextWaterFind) return null;
            _nextWaterFind = now + 2.3f;
            _localWater = MenuInput.FindPlayerBehaviour("WaterSplashBehaviour");
            _waterWorld = _localWater != null ? _ballService : null;
            return _localWater;
        }

        private static void OnWaterMessage(byte[] buf, int len)
        {
            var r = new Reader(buf, len, Protocol.HeaderSize);
            byte kind = r.U8();
            var at = new Vector3(r.F32(), r.F32(), r.F32());
            float strength = Mathf.Clamp(r.F32(), 0f, 10f);
            if (LocalHead.HasValue && Dist(at, LocalHead.Value) > 40f) return;
            var water = LocalWater();
            if (water == null) return;
            _showingWater = true;
            try
            {
                if (kind == WaterSplash) { R.Call(water, "SpawnEffect", at, strength); return; }
                var data = R.Get(water, "WaterSplashBehaviourData");
                var prefab = R.Get(data, "WadeRipplePrefab") as GameObject;
                if (prefab == null) return;
                // the ripple removes itself when it has played
                var go = UnityEngine.Object.Instantiate(prefab, at, Quaternion.identity);
                var type = R.T("TwoPixels.Water.WaterSplashEffect");
                var c = go.GetComponent(Il2CppInterop.Runtime.Il2CppType.From(type));
                if (c == null) { UnityEngine.Object.Destroy(go); return; }
                var fx = Activator.CreateInstance(type, R.Ptr(c));
                R.Call(fx, "Play", strength, Vector3.zero, R.Get<float>(data, "SplashRadius"));
            }
            finally { _showingWater = false; }
        }
    }
}
