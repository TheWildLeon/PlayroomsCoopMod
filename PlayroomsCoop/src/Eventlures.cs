using UnityEngine;

namespace PlayroomsCoop
{
    // event eventlures, a thrown eventlure shows up on everyone's game so the host's eventities hear it too
    internal static partial class World
    {
        private const string EventlureT = EventGameNames.Eventlure;
        private const string DecoyStockT = "TwoPixels.BackroomCleaner.SeasonalDecoyStock";

        private static bool _throwingEventlureForSomeone;

        private static void EventlureHooks()
        {
            R.Patch(R.T(EventlureT), "Launch", 2, typeof(Hooks), null, nameof(Hooks.EventlureLaunchPostfix));
        }

        internal static void OnLocalEventlureThrown(object eventlure, Vector3 velocity)
        {
            if (_throwingEventlureForSomeone || !_connected || !InEventRun()) return;
            var body = eventlure as Component;
            if (body == null) return;

            var at = body.transform.position;
            var message = Protocol.W.Begin(Msg.EventlureThrown);
            message.F32(at.x);
            message.F32(at.y);
            message.F32(at.z);
            message.F32(velocity.x);
            message.F32(velocity.y);
            message.F32(velocity.z);
            message.SendAll(SteamNet.SendReliable);
        }

        private static void OnEventlureThrown(byte[] buf, int len)
        {
            if (!InEventRun()) return;
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            var at = new Vector3(reader.F32(), reader.F32(), reader.F32());
            var velocity = new Vector3(reader.F32(), reader.F32(), reader.F32());

            var stock = R.GetStatic(R.T(DecoyStockT), "Instance");
            var prefab = stock == null ? null : R.Get(stock, EventGameNames.EventlurePrefab) as Component;
            if (prefab == null)
            {
                Plugin.Log.LogInfo("[Event] another player threw an eventlure, but there's no eventlure to copy here");
                return;
            }

            var body = AsGameObjectFrom(R.CallStatic(typeof(Object), "Instantiate", prefab.gameObject));
            if (body == null) return;
            body.transform.position = at;

            var eventlure = CoopBehaviour.GenericCall(body, "GetComponent", R.T(EventlureT));
            if (eventlure == null) return;

            _throwingEventlureForSomeone = true;
            try
            {
                R.Call(eventlure, "Launch", velocity, PlayerBody());
            }
            finally { _throwingEventlureForSomeone = false; }

            Plugin.Log.LogInfo($"[Event] {Net.NameOf(Net.Sender)} threw an eventlure: it's here too");
        }
    }
}
