using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace PlayroomsCoop
{
    internal static partial class World
    {
        private static object _broomVisual;
        private static Vector3 _broomHoldPos, _broomHoldScale = Vector3.one;
        private static Quaternion _broomHoldRot;
        private static bool _broomHoldKnown;
        private static float _nextBroomCapture;
        private static bool _broomCopyFailed;

        private static void CaptureBroomHold(float now)
        {
            if (now < _nextBroomCapture) return;
            _nextBroomCapture = now + 1f;
            var shovel = FindShovel();
            if (shovel == null) return;
            var data = R.Get(shovel, "ShovelBehaviourData");
            if (data == null) return;
            object shown = null;
            foreach (var name in new[] { "UpgradedVisual", "BasicVisual" })
            {
                var v = R.Get(data, name) as GameObject;
                if (v != null && Convert.ToBoolean(R.Get(v, "activeInHierarchy"))) { shown = v; break; }
            }
            if (shown == null) return;
            var cam = R.GetStatic(R.T("UnityEngine.Camera"), "main") as Component;
            if (cam == null) return;

            var vis = ((GameObject)shown).transform;
            var ct = cam.transform; var fwd = ct.forward;
            var pivot = new GameObject("PlayroomsCoop_BroomPivot").transform;
            pivot.position = ct.position;
            pivot.rotation = Quaternion.Euler(0f, Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg, 0f);
            var probe = new GameObject("PlayroomsCoop_BroomProbe").transform;
            try
            {
                probe.position = vis.position; probe.rotation = vis.rotation;
                probe.SetParent(pivot, true);
                _broomHoldPos = R.Get<Vector3>(probe, "localPosition");
                _broomHoldRot = R.Get<Quaternion>(probe, "localRotation");
                _broomHoldScale = R.Get<Vector3>(vis, "lossyScale");
                bool first = !_broomHoldKnown || !R.Same(_broomVisual, shown);
                _broomVisual = shown; _broomHoldKnown = true;
                if (first) Plugin.Log.LogInfo($"[Broom] model found: held at {_broomHoldPos} from the camera, scale {_broomHoldScale}");
            }
            finally { UnityEngine.Object.Destroy(probe.gameObject); UnityEngine.Object.Destroy(pivot.gameObject); }
        }

        internal static bool BuildGameBroom(Transform parent, out Transform root)
        {
            root = null;
            if (_broomCopyFailed || !_broomHoldKnown || !Alive(_broomVisual)) return false;
            try
            {
                if (!CopyModel(_broomVisual, parent, _broomHoldPos, _broomHoldRot, "PlayroomsCoop_GameBroom", out root, out int parts)) return false;
                Plugin.Log.LogInfo($"[Broom] showing the game's broom model on the other player ({parts} parts)");
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Broom] game model copy failed, using the simple broom: " + e.Message);
                _broomCopyFailed = true;
                return false;
            }
        }

        // where the hands go on the copied broom, measured from its parts
        private const float TopGripAlong = 0.915f;
        private const float LowerGripAlong = 0.5f;
        private static bool _gripLogged;

        internal static bool MeasureBroomGrips(Transform model, out Vector3 topGrip, out Vector3 lowerGrip)
        {
            topGrip = Vector3.zero;
            lowerGrip = Vector3.zero;
            if (model == null) return false;

            var low = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var high = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            int corners = 0;

            var meshFilterType = R.T("UnityEngine.MeshFilter");
            for (int i = 0; i < model.childCount; i++)
            {
                var part = model.GetChild(i);
                var meshFilter = Generic(part.gameObject, "GetComponent", meshFilterType);
                var mesh = meshFilter == null ? null : R.Get(meshFilter, "sharedMesh");
                if (mesh == null) continue;

                var bounds = R.Get(mesh, "bounds");
                Vector3 center = R.Get<Vector3>(bounds, "center");
                Vector3 extents = R.Get<Vector3>(bounds, "extents");
                for (int corner = 0; corner < 8; corner++)
                {
                    var onPart = new Vector3(
                        center.x + ((corner & 1) == 0 ? -extents.x : extents.x),
                        center.y + ((corner & 2) == 0 ? -extents.y : extents.y),
                        center.z + ((corner & 4) == 0 ? -extents.z : extents.z));
                    var inWorld = (Vector3)R.Call(part, "TransformPoint", onPart);
                    var onModel = (Vector3)R.Call(model, "InverseTransformPoint", inWorld);
                    low = new Vector3(Mathf.Min(low.x, onModel.x), Mathf.Min(low.y, onModel.y), Mathf.Min(low.z, onModel.z));
                    high = new Vector3(Mathf.Max(high.x, onModel.x), Mathf.Max(high.y, onModel.y), Mathf.Max(high.z, onModel.z));
                    corners++;
                }
            }
            if (corners == 0) return false;

            // the handle is the long side, the top is the end farther from where the model is held
            Vector3 size = high - low;
            int axis = 0;
            if (size.y > size.x && size.y >= size.z) axis = 1;
            if (size.z > size.x && size.z > size.y) axis = 2;

            Vector3 middle = (low + high) * 0.5f;
            float nearEnd = Pick(low, axis), farEnd = Pick(high, axis);
            if (Mathf.Abs(nearEnd) > Mathf.Abs(farEnd))
            {
                float swap = nearEnd;
                nearEnd = farEnd;
                farEnd = swap;
            }

            topGrip = WithAxis(middle, axis, Mathf.Lerp(nearEnd, farEnd, TopGripAlong));
            lowerGrip = WithAxis(middle, axis, Mathf.Lerp(nearEnd, farEnd, LowerGripAlong));

            if (!_gripLogged) Plugin.Log.LogInfo($"[Broom] hands on the other player's broom at {topGrip} and {lowerGrip}");
            _gripLogged = true;
            return true;
        }

        private static float Pick(Vector3 v, int axis)
        {
            if (axis == 0) return v.x;
            if (axis == 1) return v.y;
            return v.z;
        }

        private static Vector3 WithAxis(Vector3 v, int axis, float value)
        {
            if (axis == 0) v.x = value;
            else if (axis == 1) v.y = value;
            else v.z = value;
            return v;
        }

        // before malionaro's changes
        // private static bool CopyModel(object visual, Transform parent, Vector3 holdPos, Quaternion holdRot, string name, out Transform root, out int parts)
        private static bool CopyModel(object visual, Transform parent, Vector3 holdPos, Quaternion holdRot, string name, out Transform root, out int parts, Transform skip = null)
        {
            root = null; parts = 0;
            var vis = ((GameObject)visual).transform;
            var holder = new GameObject(name).transform;
            holder.position = vis.position; holder.rotation = vis.rotation;
            var mfT = R.T("UnityEngine.MeshFilter"); var mrT = R.T("UnityEngine.MeshRenderer");
            var smrT = R.T("UnityEngine.SkinnedMeshRenderer"); var rT = R.T("UnityEngine.Renderer");
            foreach (var r in Generic(vis.gameObject, "GetComponentsInChildren", rT, true) as System.Collections.IEnumerable ?? new object[0])
            {
                object mesh = null;
                var rgo = ((Component)r).gameObject;
                if (Hidden(rgo.transform, vis, skip)) continue;
                var skinned = TryCast(r, smrT);
                if (skinned != null) mesh = R.Get(skinned, "sharedMesh");
                else if (TryCast(r, mrT) != null) { var mf = Generic(rgo, "GetComponent", mfT); if (mf != null) mesh = R.Get(mf, "sharedMesh"); }
                if (mesh == null) continue;

                var node = new GameObject("Part");
                var nt = node.transform;
                nt.position = ((Component)r).transform.position;
                nt.rotation = ((Component)r).transform.rotation;
                nt.localScale = R.Get<Vector3>(((Component)r).transform, "lossyScale");
                nt.SetParent(holder, true);
                R.Set(Generic(node, "AddComponent", mfT), "sharedMesh", mesh);
                var nr = Generic(node, "AddComponent", mrT);
                R.Set(nr, "sharedMaterials", R.Get(r, "sharedMaterials"));
                parts++;
            }
            if (parts == 0) { UnityEngine.Object.Destroy(holder.gameObject); return false; }
            holder.SetParent(parent, false);
            R.Set(holder, "localPosition", holdPos);
            R.Set(holder, "localRotation", holdRot);
            holder.localScale = Vector3.one;
            root = holder;
            return true;
        }

        // switched-off parts (an upgrade not bought yet) and the parts under skip are not copied
        private static bool Hidden(Transform t, Transform top, Transform skip)
        {
            for (; t != null && t != top; t = t.parent)
                if (t == skip || !t.gameObject.activeSelf) return true;
            return false;
        }

        private static object TryCast(object o, Type t)
        {
            var m = o.GetType().GetMethod("TryCast");
            return m?.MakeGenericMethod(t).Invoke(o, null);
        }

        private static object Generic(object go, string name, Type t, params object[] args)
        {
            foreach (var m in go.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (m.Name != name || !m.IsGenericMethodDefinition || m.GetParameters().Length != args.Length) continue;
                if (args.Length == 1 && m.GetParameters()[0].ParameterType != typeof(bool)) continue;
                return m.MakeGenericMethod(t).Invoke(go, args);
            }
            throw new MissingMethodException(go.GetType().Name, name + "<T>");
        }
    }
}
