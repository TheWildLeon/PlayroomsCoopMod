using System;
using UnityEngine;

namespace PlayroomsCoop
{
    // hiding only works on eventities that didn't see you climb in, same as the game's own rule
    internal static partial class World
    {
        private const int ModeChasing = 3;

        private static void EventityHidingHooks()
        {
            var eventityType = R.T(EventityT);
            if (eventityType == null) return;
            R.Patch(eventityType, "NotePlayerHid", 1, typeof(Hooks), nameof(Hooks.EventityNoteHidingPrefix), null);
        }

        // host hides: only an eventity that was after the host may remember the spot, not one chasing a guest
        internal static bool LetEventityNoteHiding(object eventityObject)
        {
            if (!EventitiesShared() || !_isHost) return true;
            var eventity = KnownHostEventity(eventityObject);
            if (eventity == null) return true;
            return eventity.Target == 0;
        }

        // the game's check, chasing the player and heard them a moment ago, seen counts too for guests
        private static bool SawThemHide(Component body)
        {
            int mode = Convert.ToInt32(R.Get(body, "_mode"));
            if (mode != ModeChasing) return false;
            if (!R.Get<bool>(body, "_targetIsPlayer")) return false;

            float now = Convert.ToSingle(R.GetStatic(R.T("UnityEngine.Time"), "time"));
            float window = R.Get<float>(body, "sawHidingSeconds");
            float heardAgo = now - R.Get<float>(body, "_lastHeardPlayerTime");
            float seenAgo = now - R.Get<float>(body, "_lastSeenTime");
            return heardAgo <= window || seenAgo <= window;
        }

        // a guest just hid, eventities that were after them and saw it remember where
        private static void GuestStartedHiding(Net.Peer peer)
        {
            if (!EventitiesShared() || !_isHost) return;
            EventSupport.Try(() => NoteGuestHiding(peer), "guest hiding");
        }

        private static void NoteGuestHiding(Net.Peer peer)
        {
            foreach (var eventity in _hostEventities.Values)
            {
                if (eventity.Target != peer.Id) continue;
                if (!Alive(eventity.Eventity)) continue;
                if (!SawThemHide(eventity.Eventity)) continue;

                eventity.KnowsHidingOf = peer.Id;
                eventity.HidingAt = peer.HideAt;
                Plugin.Log.LogInfo($"[Eventities] eventity {eventity.Id} saw {Net.NameOf(peer.Id)} hide and goes to the hiding spot");
            }
        }

        // an eventity that saw someone hide keeps going for them, everyone else's hiding spot is left alone
        private static bool GoesToHidingSpot(HostEventity eventity, ref Vector3 position, ref bool found)
        {
            if (eventity.KnowsHidingOf != 0)
            {
                var peer = Net.Get(eventity.KnowsHidingOf);
                bool stillHiding = peer != null && peer.InWorld && !peer.Dead && peer.Hidden;
                if (stillHiding)
                {
                    eventity.Target = peer.Id;
                    position = eventity.HidingAt;
                    found = true;
                    return true;
                }
                eventity.KnowsHidingOf = 0;
            }

            if (!_localHidden || !found) return false;
            if (!EventitySawHostHide(eventity)) return false;

            if (eventity.Target != 0) Plugin.Log.LogInfo($"[Eventities] eventity {eventity.Id} saw you hide and stays after you");
            eventity.Target = 0;
            return true;
        }

        private static bool EventitySawHostHide(HostEventity eventity)
        {
            var spot = R.GetStatic(R.T(HideoutT), "Occupied");
            if (spot == null) return false;
            var known = R.Get(eventity.Eventity, "_knownHideout");
            return R.Same(known, spot);
        }

        // the game pulls you out of the hiding spot before a catch, the guest's catch does the same
        private static void LeaveHidingSpotForCatch()
        {
            var hideoutType = R.T(HideoutT);
            if (hideoutType == null) return;
            var spot = R.GetStatic(hideoutType, "Occupied");
            if (spot == null) return;

            Plugin.Log.LogInfo("[Event] caught in your hiding spot, climbing out for the catch");
            R.Call(spot, "Leave");
        }
    }
}
