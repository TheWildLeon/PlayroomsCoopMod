using System;
using UnityEngine;

namespace PlayroomsCoop
{
    // small event things one player uses, the others use the same one on their game (found by type and place)
    internal static partial class World
    {
        private const float SameThingWithin = 0.655f;

        private sealed class UsableThing
        {
            public string TypeName;
            public string HookMethod;
            public int HookParams;
            public bool HasResult;
            public string ReplayMethod;
            public string SkipIfTrue;
        }

        // picture only opens a popup and hideout parts move the player, so those two stay per player
        private static readonly UsableThing[] UsableThings =
        {
            new UsableThing { TypeName = EventGameNames.EventDailyPress, HookMethod = "Interact", HookParams = 1, HasResult = true, ReplayMethod = "Interact" },
            new UsableThing { TypeName = EventGameNames.EventDecorBell, HookMethod = "Ring", HookParams = 0, ReplayMethod = "Ring" },
            new UsableThing { TypeName = EventGameNames.EventDecorGlobe, HookMethod = "Shake", HookParams = 0, ReplayMethod = "Shake" },
            new UsableThing { TypeName = EventGameNames.EventDecorFind, HookMethod = "Interact", HookParams = 1, HasResult = true, ReplayMethod = "Interact" },
            new UsableThing { TypeName = EventGameNames.EventSwingDoor, HookMethod = "Open", HookParams = 0, ReplayMethod = "Open", SkipIfTrue = "IsOpen" },
            new UsableThing { TypeName = EventGameNames.EventdropNightlyBox, HookMethod = "Open", HookParams = 0, HasResult = true, ReplayMethod = "Open" },
        };

        private static bool _usingForSomeone;

        private static void EventUseHooks()
        {
            foreach (var thing in UsableThings)
            {
                string postfix = thing.HasResult ? nameof(Hooks.EventUseResultPostfix) : nameof(Hooks.EventUsePostfix);
                R.Patch(R.T(thing.TypeName), thing.HookMethod, thing.HookParams, typeof(Hooks), null, postfix);
            }
        }

        internal static void OnLocalEventUse(object thing, System.Reflection.MethodBase method, bool worked)
        {
            if (!worked || _usingForSomeone || !_connected) return;
            int kind = UsableKind(method?.DeclaringType);
            var body = thing as Component;
            if (kind < 0 || body == null) return;

            var at = body.transform.position;
            var message = Protocol.W.Begin(Msg.EventUse);
            message.U8((byte)kind);
            message.F32(at.x);
            message.F32(at.y);
            message.F32(at.z);
            message.SendAll(SteamNet.SendReliable);
        }

        private static int UsableKind(Type type)
        {
            if (type == null) return -1;
            for (int i = 0; i < UsableThings.Length; i++)
            {
                if (R.T(UsableThings[i].TypeName) == type) return i;
            }
            return -1;
        }

        private static void OnEventUse(byte[] buf, int len)
        {
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            int kind = reader.U8();
            var at = new Vector3(reader.F32(), reader.F32(), reader.F32());
            if (kind >= UsableThings.Length) return;

            var thing = UsableThings[kind];
            var target = NearestOfType(thing.TypeName, at);
            if (target == null)
            {
                Plugin.Log.LogInfo($"[Event] {Net.NameOf(Net.Sender)} used something that isn't here ({thing.ReplayMethod})");
                return;
            }
            if (thing.SkipIfTrue != null && R.Get<bool>(target, thing.SkipIfTrue)) return;

            _usingForSomeone = true;
            try
            {
                if (thing.HookParams == 1) R.Call(target, thing.ReplayMethod, new object[] { null });
                else R.Call(target, thing.ReplayMethod);
            }
            finally { _usingForSomeone = false; }
        }

        private static object NearestOfType(string typeName, Vector3 at)
        {
            object nearest = null;
            float nearestDistance = SameThingWithin;
            foreach (var found in R.FindAll(R.T(typeName)))
            {
                var body = found as Component;
                if (body == null) continue;
                float distance = Dist(body.transform.position, at);
                if (distance >= nearestDistance) continue;
                nearest = found;
                nearestDistance = distance;
            }
            return nearest;
        }
    }
}
