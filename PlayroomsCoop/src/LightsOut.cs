using System;

namespace PlayroomsCoop
{
    // lights going out hitch while the game redraws reflections and lighting, spread that over more frames
    internal static partial class World
    {
        private const string LightSystemT = "TwoPixels.LightSystem.LightSystemService";
        private const float LightsLookEvery = 4.9f;
        private const int FarProbeSlowdown = 2;
        private const int FewestCellsPerFrame = 2;

        internal static Feature LightsOut;
        private static IntPtr _smoothedLights;
        private static float _nextLightsLook;

        private static void SmoothLightsOutTick(float now)
        {
            if (!Plugin.SmoothLightsOut.Value) return;
            if (now < _nextLightsLook) return;
            _nextLightsLook = now + LightsLookEvery;

            object lights = null;
            foreach (var found in R.FindAll(R.T(LightSystemT)))
            {
                lights = found;
                break;
            }
            if (lights == null) return;

            IntPtr key = R.Ptr(lights);
            if (key == _smoothedLights) return;
            _smoothedLights = key;

            int probesBefore = R.Get<int>(lights, "probeRebakesPerFrame");
            if (probesBefore > 1) R.Set(lights, "probeRebakesPerFrame", 1);

            bool allCellsBefore = R.Get<bool>(lights, "apvLoadAllCellsPerFrame");
            if (allCellsBefore) R.Set(lights, "apvLoadAllCellsPerFrame", false);

            int cellsBefore = R.Get<int>(lights, "apvCellsLoadedPerFrame");
            int cellsAfter = Math.Max(FewestCellsPerFrame, cellsBefore / 2);
            if (cellsAfter < cellsBefore) R.Set(lights, "apvCellsLoadedPerFrame", cellsAfter);

            int farBefore = R.Get<int>(lights, "farProbeRebakeInterval");
            if (farBefore > 0) R.Set(lights, "farProbeRebakeInterval", farBefore * FarProbeSlowdown);

            Plugin.Log.LogInfo($"[Perf] smoother lights out: reflection redraws per frame {probesBefore} -> {Math.Min(probesBefore, 1)}, lighting cells per frame {(allCellsBefore ? "all" : cellsBefore.ToString())} -> {cellsAfter}, far reflections every {farBefore} -> {farBefore * FarProbeSlowdown}");
        }
    }
}
