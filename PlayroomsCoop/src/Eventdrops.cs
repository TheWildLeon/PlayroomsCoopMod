using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    // eventdrops in the event, only the host drops them, opening one opens it on everyone's game
    internal static partial class World
    {
        private const string EventdropSpawnerT = EventGameNames.EventdropSpawner;
        private const string EventdropBoxT = EventGameNames.EventdropBox;
        private const float EventdropWaitLongest = 6.85f;

        private static bool _openingEventdropForSomeone;

        // eventdrops someone else opened that haven't shown up here yet
        private static readonly Dictionary<string, float> _eventdropsToOpen = new Dictionary<string, float>();

        private static void EventdropHooks()
        {
            R.Patch(R.T(EventdropSpawnerT), "TryDrop", 1, typeof(Hooks), nameof(Hooks.EventdropDropPrefix), null);
            R.Patch(R.T(EventdropBoxT), "Interact", 1, typeof(Hooks), null, nameof(Hooks.EventdropOpenPostfix));
        }

        internal static bool AllowEventdropDrop(ref bool dropped)
        {
            if (!_connected || _isHost || !InEventRun()) return true;
            dropped = false;
            return false;
        }

        // this player opened an eventdrop, the others open it on their games too
        internal static void OnLocalEventdropOpened(object eventdrop, bool opened)
        {
            if (!opened || _openingEventdropForSomeone || !_connected || !InEventRun()) return;

            var eventdropId = R.Get<string>(eventdrop, EventGameNames.EventdropId);
            if (string.IsNullOrEmpty(eventdropId)) return;

            var message = Protocol.W.Begin(Msg.EventdropOpened);
            message.Str(eventdropId);
            message.SendAll(SteamNet.SendReliable);
        }

        private static void OnEventdropOpened(byte[] buf, int len)
        {
            if (!InEventRun()) return;
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            string eventdropId = reader.Str();

            if (OpenEventdropHere(eventdropId, Net.Sender)) return;
            _eventdropsToOpen[eventdropId] = Time.realtimeSinceStartup + EventdropWaitLongest;
        }

        private static bool OpenEventdropHere(string eventdropId, ulong openedBy)
        {
            var eventdrop = FindEventdrop(eventdropId);
            if (eventdrop == null) return false;
            if (R.Get<bool>(eventdrop, "IsOpened")) return true;

            _openingEventdropForSomeone = true;
            try
            {
                R.Call(eventdrop, "Interact", new object[] { null });
            }
            finally { _openingEventdropForSomeone = false; }

            string who = openedBy == 0 ? "another player" : Net.NameOf(openedBy);
            Plugin.Log.LogInfo($"[Event] {who} opened an eventdrop: opening it here too");
            return true;
        }

        private static object FindEventdrop(string eventdropId)
        {
            foreach (var eventdrop in R.FindAll(R.T(EventdropBoxT)))
            {
                if (R.Get<string>(eventdrop, EventGameNames.EventdropId) == eventdropId) return eventdrop;
            }
            return null;
        }

        // keep trying for eventdrops that weren't here yet when the message came
        private static void EventdropTick(float now)
        {
            if (_eventdropsToOpen.Count == 0) return;

            foreach (var eventdropId in new List<string>(_eventdropsToOpen.Keys))
            {
                if (OpenEventdropHere(eventdropId, 0))
                {
                    _eventdropsToOpen.Remove(eventdropId);
                    continue;
                }
                if (now < _eventdropsToOpen[eventdropId]) continue;

                _eventdropsToOpen.Remove(eventdropId);
                // printed the game's id, which names the event item
                // Plugin.Log.LogInfo($"[Event] an eventdrop another player opened never showed up here ({eventdropId})");
                Plugin.Log.LogInfo("[Event] an eventdrop another player opened never showed up here");
            }
        }
    }
}
