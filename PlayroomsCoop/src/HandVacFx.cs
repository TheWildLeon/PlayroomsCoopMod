using System;
using UnityEngine;

namespace PlayroomsCoop
{
    // other players' hand vacuum, the spinning tank balls, air lines and dust, run by the game's own effect code
    internal sealed class HandVacFx
    {
        private const string PlayerNs = "TwoPixels.Player.";
        private const float LinesFadeAfter = 2.05f;

        public static float Upgrade;
        public static bool Dark = true;
        public static bool Ticking;
        private static bool _broken;

        private object _cyclone;
        private object _air;
        private object _dust;
        private Transform _nozzle;
        private float _range;
        private float _angle;
        private float _rate;
        private float _idle;

        public static HandVacFx Create(object localHandVac, Transform holder, Transform cyclone, Transform nozzle)
        {
            if (_broken || localHandVac == null) return null;
            try
            {
                return Build(localHandVac, holder, cyclone, nozzle);
            }
            catch (Exception e)
            {
                _broken = true;
                var inner = (e as System.Reflection.TargetInvocationException)?.InnerException ?? e;
                Plugin.Log.LogWarning("[Tools] hand vacuum effects are off: " + inner.Message);
                return null;
            }
        }

        private static HandVacFx Build(object local, Transform holder, Transform cyclone, Transform nozzle)
        {
            var handVac = Activator.CreateInstance(R.T(PlayerNs + "HandVacuumBehaviour"), R.Ptr(local));
            var data = CopyOfToolData(R.Get(handVac, "HandVacuumBehaviourData"));
            R.Set(data, "CycloneRoot", cyclone);
            R.Set(data, "Nozzle", nozzle);
            R.Set(data, "ToolVisualTransform", holder);

            var fx = new HandVacFx();
            fx._nozzle = nozzle;
            fx._range = Convert.ToSingle(R.Get(handVac, "Range"));
            fx._angle = Convert.ToSingle(R.Get(handVac, "ConeAngle"));
            fx._rate = Convert.ToSingle(R.Get(handVac, "SuctionRate"));

            var ballService = R.Get(handVac, "_ballService");
            fx._cyclone = Activator.CreateInstance(R.T(PlayerNs + "HandVacuumCyclone"), data, ballService);
            var tankBalls = R.Get(fx._cyclone, "_balls");
            if (tankBalls == null || Convert.ToInt32(R.Get(tankBalls, "Count")) == 0) R.Call(fx._cyclone, "Build");

            fx._air = Activator.CreateInstance(R.T(PlayerNs + "HandVacuumAirLines"), data);
            var dustMesh = R.Get(R.Get(handVac, "_dust"), "_mesh");
            fx._dust = Activator.CreateInstance(R.T(PlayerNs + "HandVacuumDust"), data, dustMesh);

            // the local tool sits on a first person layer
            foreach (var part in cyclone.GetComponentsInChildren<Transform>(true))
            {
                part.gameObject.layer = holder.gameObject.layer;
            }
            return fx;
        }

        private static object CopyOfToolData(object original)
        {
            var dataType = R.T(PlayerNs + "HandVacuumBehaviourData");
            var copy = Activator.CreateInstance(dataType);
            foreach (var property in dataType.GetProperties())
            {
                if (property.DeclaringType != dataType || !property.CanRead || !property.CanWrite) continue;
                if (property.GetIndexParameters().Length != 0) continue;
                property.SetValue(copy, property.GetValue(original));
            }
            return copy;
        }

        public void Tick(float dt, bool sucking, Vector3 look)
        {
            _idle = sucking ? 0f : _idle + dt;
            Ticking = true;
            try
            {
                R.Call(_cyclone, "Tick", dt, sucking, _rate);
                if (_idle > LinesFadeAfter) return;

                var nozzleAt = _nozzle.position;
                var cone = R.CallStatic(R.T(PlayerNs + "HandVacuumFlow"), "Build", nozzleAt, nozzleAt + look * _range, _range, _angle);
                var camera = Camera.main;
                var cameraAt = camera != null ? camera.transform.position : nozzleAt;
                R.Call(_air, "Tick", dt, sucking, Upgrade, cone, Dark, cameraAt);
                R.Call(_dust, "Tick", dt, sucking, Upgrade, cone, Dark);
            }
            finally { Ticking = false; }
        }

        public void Dispose()
        {
            try
            {
                if (_air != null) R.Call(_air, "Dispose");
                if (_cyclone != null) R.Call(_cyclone, "Dispose");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Tools] hand vacuum effects cleanup: " + e.Message); }
        }
    }
}
