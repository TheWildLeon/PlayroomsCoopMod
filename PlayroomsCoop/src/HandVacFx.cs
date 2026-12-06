using System;
using TwoPixels.Player;
using UnityEngine;

namespace PlayroomsCoop
{
    // The spinning balls in the tank, the air lines and the dust of another player's hand vacuum, run by the game's own effect classes.
    internal sealed class HandVacFx
    {
        public static float Upgrade;
        public static bool Dark = true, Ticking;
        private static bool _broken;

        private HandVacuumCyclone _cyclone;
        private HandVacuumAirLines _air;
        private HandVacuumDust _dust;
        private Transform _nozzle;
        private float _range, _angle, _rate, _idle;

        public static HandVacFx Create(object localHandVac, Transform holder, Transform cyclone, Transform nozzle)
        {
            if (_broken || localHandVac == null) return null;
            try { return Build(localHandVac, holder, cyclone, nozzle); }
            catch (Exception e)
            {
                _broken = true;
                Plugin.Log.LogWarning("[Tools] hand vacuum effects are off: " + ((e as System.Reflection.TargetInvocationException)?.InnerException ?? e).Message);
                return null;
            }
        }

        private static HandVacFx Build(object local, Transform holder, Transform cyclone, Transform nozzle)
        {
            var hv = new HandVacuumBehaviour(R.Ptr(local));
            var src = hv.HandVacuumBehaviourData;
            var data = new HandVacuumBehaviourData();
            foreach (var p in typeof(HandVacuumBehaviourData).GetProperties())
                if (p.DeclaringType == typeof(HandVacuumBehaviourData) && p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
                    p.SetValue(data, p.GetValue(src));
            data.CycloneRoot = cyclone; data.Nozzle = nozzle; data.ToolVisualTransform = holder;

            var fx = new HandVacFx { _nozzle = nozzle, _range = hv.Range, _angle = hv.ConeAngle, _rate = hv.SuctionRate };
            fx._cyclone = new HandVacuumCyclone(data, hv._ballService);
            if (fx._cyclone._balls == null || fx._cyclone._balls.Count == 0) fx._cyclone.Build();
            fx._air = new HandVacuumAirLines(data);
            fx._dust = new HandVacuumDust(data, hv._dust._mesh);
            // the local tool may sit on a first-person layer
            foreach (var t in cyclone.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = holder.gameObject.layer;
            return fx;
        }

        public void Tick(float dt, bool sucking, Vector3 look)
        {
            _idle = sucking ? 0f : _idle + dt;
            Ticking = true;
            try
            {
                _cyclone.Tick(dt, sucking, _rate);
                if (_idle > 2f) return; // lines and dust have faded out
                var n = _nozzle.position;
                var cone = HandVacuumFlow.Build(n, n + look * _range, _range, _angle);
                var cam = Camera.main;
                _air.Tick(dt, sucking, Upgrade, ref cone, Dark, cam != null ? cam.transform.position : n);
                _dust.Tick(dt, sucking, Upgrade, ref cone, Dark);
            }
            finally { Ticking = false; }
        }

        public void Dispose()
        {
            try { _air?.Dispose(); _cyclone?.Dispose(); } catch { }
        }
    }
}
