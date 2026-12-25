using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    // seasonal events, the host takes everyone in and out
    internal static partial class World
    {
        private const string SeasonalEventT = "TwoPixels.BackroomCleaner.SeasonalEvent";
        private const string EventAccessT = "TwoPixels.BackroomCleaner.SeasonalEventAccess";
        private const string EventProgressT = "TwoPixels.BackroomCleaner.SeasonalEventProgress";
        private const string EventNightT = "TwoPixels.BackroomCleaner.SeasonalEventNight";
        private const string GameModeT = "TwoPixels.BackroomCleaner.GameMode";
        private const string EventDoorT = "TwoPixels.BackroomCleaner.SeasonalEventDoor";

        internal static Feature EventSupport;

        private static bool _eventResetRunning;
        private static bool _replayingEventReset;

        private static void EventHooks()
        {
            var progress = R.T(EventProgressT);
            if (progress == null) return;

            var gameManager = R.T("TwoPixels.BackroomCleaner.GameManager");
            // the winter update added firstRunMode, so the 1 parameter version is gone
            // R.Patch(gameManager, "EnterEventRun", 1, typeof(Hooks), nameof(Hooks.EventDoorPrefix), null);
            // hooked the 2 parameter version, but its optional mode parameter breaks the hook and the host never got in
            // bool doorHooked = R.Patch(gameManager, "EnterEventRun", 2, typeof(Hooks), nameof(Hooks.EventDoorPrefix), null);
            // if (!doorHooked) R.Patch(gameManager, "EnterEventRun", 1, typeof(Hooks), nameof(Hooks.EventDoorPrefix), null);
            // guests are stopped at the door question below (Ask), that's enough
            R.Patch(gameManager, "ReturnFromEventRun", 0, typeof(Hooks), nameof(Hooks.EventDoorPrefix), null);
            // only the old question was hooked, the door now asks with AskPlain too and guests walked straight in
            R.Patch(R.T(EventDoorT), "Ask", 0, typeof(Hooks), nameof(Hooks.EventDoorPrefix), null);
            R.Patch(R.T(EventDoorT), "AskPlain", 0, typeof(Hooks), nameof(Hooks.EventDoorPrefix), null);
            R.Patch(progress, "TryReset", 0, typeof(Hooks), nameof(Hooks.EventResetPrefix), nameof(Hooks.EventResetPostfix));
            R.Patch(progress, "CanReset", 0, typeof(Hooks), null, nameof(Hooks.EventCanResetPostfix));
            EventityHooks();
            EventdropHooks();
            ResetShowHooks();
            EventlureHooks();
            EventUseHooks();
            TwitchHooks();
            EventRainHooks();
            EventityHidingHooks();
        }

        // what kind of run we're in
        internal static bool InEventRun()
        {
            var eventType = R.T(SeasonalEventT);
            if (eventType == null) return false;
            return Convert.ToBoolean(R.GetStatic(eventType, "IsEventRun"));
        }

        internal static string ActiveEventId()
        {
            var eventType = R.T(SeasonalEventT);
            if (eventType == null) return null;

            var definition = R.GetStatic(eventType, "Active");
            if (definition == null) return null;
            return R.Get<string>(definition, "EventId");
        }

        internal static int CurrentGameMode()
        {
            var modeType = R.T(GameModeT);
            if (modeType == null) return 0;
            return Convert.ToInt32(R.GetStatic(modeType, "Current"));
        }

        internal static object FindEventDefinition(string eventId)
        {
            var access = R.T(EventAccessT);
            if (access == null || string.IsNullOrEmpty(eventId)) return null;

            var all = R.CallStatic(access, "FindAllDefinitions");
            foreach (var definition in R.Items(all))
            {
                if (definition == null) continue;
                if (R.Get<string>(definition, "EventId") == eventId) return definition;
            }
            return null;
        }

        // only the host walks everyone through the event door
        // first version only blocked the trip itself, the door's question popup still opened and got stuck on screen
        // internal static bool AllowEventDoor()
        // {
        //     if (!_connected || _isHost) return true;
        //
        //     Plugin.Log.LogInfo("[Event] only the host can take everyone through the event door");
        //     CoopBehaviour.Notify("Only the host can take everyone to the event and back");
        //     return false;
        // }
        private const float DoorNoticeEvery = 4.3f;
        private static float _nextDoorNotice;

        internal static bool AllowEventDoor()
        {
            if (!_connected || _isHost) return true;

            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < _nextDoorNotice) return false;
            _nextDoorNotice = now + DoorNoticeEvery;

            Plugin.Log.LogInfo("[Event] only the host can take everyone through the event door");
            // popped up in game and named event stuff, the log line is enough
            // CoopBehaviour.Notify("Only the host can take everyone to the event and back");
            return false;
        }

        // the night ends the event way, music switch style
        // first version, IsNight isnt the clock, it was often false here so the bed ran instead and the hud got lost
        // internal static bool EndEventNightHere()
        // {
        //     if (!InEventRun()) return false;
        //
        //     var nightType = R.T(EventNightT);
        //     var night = nightType == null ? null : R.GetStatic(nightType, "Instance");
        //     if (night == null) return false;
        //
        //     if (!Convert.ToBoolean(R.Get(night, "IsNight"))) return false;
        //     R.Call(night, "EndNight");
        //     return true;
        // }
        private const float HudCheckAfter = 7.4f;
        private static float _hudCheckAt = -1f;

        internal static bool EndEventNightHere()
        {
            if (!InEventRun()) return false;

            var night = EventNight();
            bool ending = false;
            if (night != null)
            {
                R.Call(night, "EndNight");
                ending = Convert.ToBoolean(R.Get(night, "IsEnding"));
            }

            if (ending)
            {
                Plugin.Log.LogInfo("[Event] ending the night the event way here too");
            }
            else
            {
                var dayTime = FindDayTime(UnityEngine.Time.realtimeSinceStartup);
                if (dayTime != null) R.Call(dayTime, "WakeUp");
                Plugin.Log.LogInfo("[Event] the event night wasn't running here, moved the day clock on instead");
            }

            _hudCheckAt = UnityEngine.Time.realtimeSinceStartup + HudCheckAfter;
            return true;
        }

        private static object EventNight()
        {
            var nightType = R.T(EventNightT);
            if (nightType == null) return null;
            return R.GetStatic(nightType, "Instance");
        }

        // getting caught or falling in the event, back to the start room while anyone is still going
        private const float EventReturnDelay = 1.35f;
        private const float FrozenCheckAfter = 5.7f;
        private static float _eventReturnAt = -1f;
        private static float _eventFrozenCheckAt = -1f;
        private static Vector3? _eventStart;
        private static IntPtr _eventStartWorld;

        // tried this first, refused the death so the eventity glitched away before its catch could play
        // internal static bool OnEventDeath(ref bool result)
        // {
        //     float now = UnityEngine.Time.realtimeSinceStartup;
        //     if (_eventReturnAt >= 0f)
        //     {
        //         result = false;
        //         return false;
        //     }
        //
        //     bool someoneElseGoing = false;
        //     foreach (var peer in Net.Peers.Values)
        //     {
        //         if (!peer.Dead) someoneElseGoing = true;
        //     }
        //     if (!someoneElseGoing)
        //     {
        //         Plugin.Log.LogInfo("[Event] caught with everyone else down: normal death");
        //         return true;
        //     }
        //
        //     _eventReturnAt = now + EventReturnDelay;
        //     Protocol.W.Begin(Msg.PlayerRespawned).SendAll(SteamNet.SendReliable);
        //     Plugin.Log.LogInfo("[Event] caught, others are still going: back to the start room");
        //     result = false;
        //     return false;
        // }
        private const float EventCatchLongest = 9.6f;
        private const float AfterCatch = 0.45f;
        private const float CatchingEventityRange = 4.5f;
        private static bool _eventCatchRunning;
        private static object _catchScare;
        private const string CameraFocusT = "TwoPixels.Helper.PlayerCameraFocus";
        private const float GiveCameraBackOver = 0.25f;

        // tell the game the death is happening so the eventity or the fall plays out, but skip the real death
        internal static bool OnEventDeath(object playJumpscare, ref bool result)
        {
            return OnEventDeath(playJumpscare, null, ref result);
        }

        // scareToPlay is the catch on a copy of the host's eventity, for guests
        internal static bool OnEventDeath(object playJumpscare, object scareToPlay, ref bool result)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (_eventCatchRunning || _eventReturnAt >= 0f)
            {
                result = true;
                return false;
            }

            // only counted players who were dead, not ones caught a moment ago
            // bool someoneElseGoing = false;
            // foreach (var peer in Net.Peers.Values)
            // {
            //     if (!peer.Dead) someoneElseGoing = true;
            // }
            // if (!someoneElseGoing)
            // {
            //     Plugin.Log.LogInfo("[Event] caught with everyone else down: normal death");
            //     return true;
            // }
            if (EveryoneElseDown(now))
            {
                Plugin.Log.LogInfo("[Event] caught, and everyone else was caught in the last 15 s: normal death");
                return true;
            }

            _myCaughtAt = now;
            _eventCatchRunning = true;
            _scareDone = false;
            SetMovement(false);

            bool played = false;
            _catchScare = CatchingEventityScare();
            if (playJumpscare != null)
            {
                R.Call(playJumpscare, "Invoke", new object[] { ScareDoneCallback(playJumpscare) });
                played = true;
            }
            else if (scareToPlay != null)
            {
                _catchScare = scareToPlay;
                R.Call(scareToPlay, "Play", ScareDoneAction());
                played = true;
            }
            if (_isHost && EventitiesShared()) QueueEventityReplacement(now);

            _eventReturnAt = now + (played ? EventCatchLongest : EventReturnDelay);
            Protocol.W.Begin(Msg.PlayerRespawned).SendAll(SteamNet.SendReliable);
            Plugin.Log.LogInfo($"[Event] caught, others are still going: {(played ? "playing the catch, then" : "")} back to the start room");
            result = true;
            return false;
        }

        // the session ended mid catch, dont leave the player frozen
        private static void LetGoOfCatch()
        {
            _eventCatchRunning = false;
            _eventReturnAt = -1f;
            _scareDone = false;
            SetMovement(true);
            ClearFade();
            GiveCameraBack();
            Plugin.Log.LogInfo("[Event] left co-op during a catch, giving control back");
        }

        // the eventity's catch animation, it keeps going for a bit after it says it's done
        private static object CatchingEventityScare()
        {
            var eventity = NearestEventity();
            if (eventity == null) return null;
            return R.Get(eventity, "jumpscare");
        }

        private static bool CatchScareRunning()
        {
            if (!Alive(_catchScare)) return false;
            return R.Get(_catchScare, "_sequence") != null;
        }

        // stops the catch animation so it lets go of the camera
        private static void StopCatchScare()
        {
            if (!Alive(_catchScare)) return;
            bool wasRunning = CatchScareRunning();
            R.Set(_catchScare, "enabled", false);
            _catchScare = null;
            if (wasRunning) Plugin.Log.LogInfo("[Event] the catch was still playing, stopped it");
        }

        private static Component NearestEventity()
        {
            var body = PlayerBody();
            if (body == null) return null;

            Component nearest = null;
            float nearestDistance = CatchingEventityRange;
            foreach (var eventity in R.FindAll(R.T(EventGameNames.Eventity)))
            {
                var component = eventity as Component;
                if (component == null) continue;
                float distance = Dist(component.transform.position, body.position);
                if (distance >= nearestDistance) continue;
                nearest = component;
                nearestDistance = distance;
            }
            return nearest;
        }

        // what's still holding the player after coming back, for the log
        // listed the player's control parts, but they only showed up as IBehaviour so it told us nothing
        // private static void LogControlState(string when)
        // {
        //     var controller = PlayerController();
        //     if (controller == null) return;
        //
        //     var parts = new List<string>();
        //     foreach (var behaviour in R.Items(R.Get(controller, "Behaviours")))
        //     {
        //         var unityBehaviour = (behaviour as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)?.TryCast<Behaviour>();
        //         string name = behaviour?.ToString() ?? "none";
        //         if (unityBehaviour == null) parts.Add(name);
        //         else parts.Add($"{name} {(unityBehaviour.enabled ? "on" : "off")}");
        //     }
        //
        //     bool moving = Convert.ToBoolean(R.Get(controller, "MovementEnabled"));
        //     var cursor = R.GetStatic(typeof(Cursor), "lockState");
        //     var timeScale = R.GetStatic(typeof(Time), "timeScale");
        //     Plugin.Log.LogInfo($"[Event] controls {when}: moving {moving}, time scale {timeScale}, cursor {cursor}, parts: {string.Join(", ", parts)}");
        // }
        private static void LogControlState(string when)
        {
            var controller = PlayerController();
            if (controller == null) return;

            bool moving = Convert.ToBoolean(R.Get(controller, "MovementEnabled"));
            bool cameraHeld = CameraHeld();
            Plugin.Log.LogInfo($"[Event] controls {when}: moving {moving}, camera held by the game {cameraHeld}");
        }

        // the catch takes the camera over (PlayerCameraFocus) and only the game over screen gives it back
        private static bool CameraHeld()
        {
            var focus = R.T(CameraFocusT);
            if (focus == null) return false;
            return Convert.ToBoolean(R.GetStatic(focus, "IsFocused"));
        }

        private static void GiveCameraBack()
        {
            if (!CameraHeld()) return;

            var focus = R.T(CameraFocusT);
            var easeType = R.T("DG.Tweening.Ease");
            var linear = Enum.Parse(easeType, "Linear");
            R.CallStatic(focus, "Release", GiveCameraBackOver, linear);
            Plugin.Log.LogInfo("[Event] the catch was still holding the camera, giving it back");
        }

        private static void ForceCameraBack()
        {
            if (!CameraHeld()) return;

            R.CallStatic(R.T(CameraFocusT), "FinishRelease");
            Plugin.Log.LogWarning("[Event] camera still held a few seconds after coming back, forced it back");
        }

        private static void RemoveCatchingEventity()
        {
            var body = PlayerBody();
            if (body == null) return;

            Component nearest = null;
            float nearestDistance = CatchingEventityRange;
            foreach (var eventity in R.FindAll(R.T(EventGameNames.Eventity)))
            {
                var component = eventity as Component;
                if (component == null) continue;
                float distance = Dist(component.transform.position, body.position);
                if (distance >= nearestDistance) continue;
                nearest = component;
                nearestDistance = distance;
            }
            if (nearest == null) return;

            UnityEngine.Object.Destroy(nearest.gameObject);
            Plugin.Log.LogInfo("[Event] the eventity that caught you is gone");
        }

        private static void RememberEventStart()
        {
            IntPtr world = WorldId();
            if (world == IntPtr.Zero || world == _eventStartWorld) return;

            var body = PlayerBody();
            if (body == null) return;

            _eventStart = body.position;
            _eventStartWorld = world;
            // _eventStartRoom = null;
            Plugin.Log.LogInfo($"[Event] start room is at {body.position.x:0.0}, {body.position.y:0.0}, {body.position.z:0.0}");
        }

        // compared game rooms, but the event map is one big room, so everyone counted as safe everywhere
        // // the start room counts as safe in the event, hiding spots dont
        // private static object _eventStartRoom;
        // private static object _roomService;
        // private static bool _roomCheckFailed;
        //
        // private static bool InEventStartRoom()
        // {
        //     if (_roomCheckFailed || !_eventStart.HasValue) return false;
        //     try
        //     {
        //         if (!Alive(_roomService))
        //         {
        //             _roomService = null;
        //             foreach (var service in R.FindAll(R.T("TwoPixels.Room.RoomService"))) { _roomService = service; break; }
        //         }
        //         if (_roomService == null) return false;
        //
        //         var playerRoom = R.Get(_roomService, "PlayerRoom");
        //         if (_eventStartRoom == null) _eventStartRoom = StartRoomFrom(playerRoom);
        //         if (_eventStartRoom == null || playerRoom == null) return false;
        //         return R.Same(playerRoom, _eventStartRoom);
        //     }
        //     catch (Exception e)
        //     {
        //         _roomCheckFailed = true;
        //         Plugin.Log.LogWarning("[Event] can't tell which room you're in, the start room won't count as safe: " + e.Message);
        //         return false;
        //     }
        // }
        //
        // // the room at the start spot, or the room we're in while standing on the start spot
        // private const float OnStartSpot = 1.2f;
        // private static bool _findRoomFailed;
        //
        // private static object StartRoomFrom(object playerRoom)
        // {
        //     if (!_findRoomFailed)
        //     {
        //         try
        //         {
        //             var room = R.Call(_roomService, "FindRoomAt", _eventStart.Value);
        //             if (room != null) return room;
        //         }
        //         catch (Exception e)
        //         {
        //             _findRoomFailed = true;
        //             Plugin.Log.LogInfo("[Event] finding the start room by its spot didn't work, using the room you're in at the start spot: " + e.Message);
        //         }
        //     }
        //
        //     var body = PlayerBody();
        //     if (body == null || playerRoom == null) return null;
        //     if (Dist(body.position, _eventStart.Value) > OnStartSpot) return null;
        //     return playerRoom;
        // }

        // the start area counts as safe in the event, the game's own check for being out in the event area
        private static bool _eventAreaCheckFailed;
        private static bool _wasInEventSafeArea;
        private static object _eventNight;

        private static bool InEventStartRoom()
        {
            var body = PlayerBody();
            if (body == null) return false;

            bool safe = InEventSafeArea(body.position);
            if (safe != _wasInEventSafeArea)
            {
                _wasInEventSafeArea = safe;
                if (safe) Plugin.Log.LogInfo("[Event] you're in the start area now, eventities leave you alone");
                else Plugin.Log.LogInfo("[Event] you're out in the event area now");
            }
            return safe;
        }

        private static bool InEventSafeArea(Vector3 position)
        {
            if (_eventAreaCheckFailed) return false;
            try
            {
                if (!Alive(_eventNight)) _eventNight = R.GetStatic(R.T(EventNightT), "Instance");
                if (_eventNight == null) return false;

                bool outThere = Convert.ToBoolean(R.Call(_eventNight, EventGameNames.InEventarea, position));
                return !outThere;
            }
            catch (Exception e)
            {
                _eventAreaCheckFailed = true;
                Plugin.Log.LogWarning("[Event] can't tell where the start area is, nobody counts as safe in the event: " + e.Message);
                return false;
            }
        }

        private static void ReturnToEventStart()
        {
            if (_eventStart.HasValue)
            {
                R.CallStatic(R.T("TwoPixels.Helper.PlayerTeleport"), "Move", _eventStart.Value);
            }
            else
            {
                Plugin.Log.LogWarning("[Event] don't know where the start room is, staying here");
            }

            SetMovement(true);
            ClearFade();
            ShowHudAgain();
            // popped up in game and named event stuff, the log line is enough
            // CoopBehaviour.Notify("You were caught. The others are still going, so you're back in the start room");
        }

        private static void ShowHudAgain()
        {
            foreach (var ui in R.FindAll(R.T("TwoPixels.Services.UserInterface.UserInterfaceService")))
            {
                R.Call(ui, "SetHudHiddenForDeath", false);
                R.Call(ui, "SetHudHiddenForScene", false);
            }
        }

        // event things that run every frame
        private static void EventTick(float now)
        {
            if (!_connected || !InEventRun() || !InGameWorld()) return;
            RememberEventStart();
            LogResetProgress(now);

            if (_followEnderAt >= 0f && now >= _followEnderAt)
            {
                _followEnderAt = -1f;
                MoveNextToNightEnder();
            }

            // went back on a fixed timer, didnt wait for the catch
            // if (_eventReturnAt >= 0f && now >= _eventReturnAt)
            // went back right after the done callback, but the catch keeps going after it and kept hold of the camera
            // if (_eventReturnAt >= 0f && _scareDone && _eventCatchRunning) _eventReturnAt = Math.Min(_eventReturnAt, now + AfterCatch);
            if (_eventReturnAt >= 0f && _scareDone && _eventCatchRunning && !CatchScareRunning()) _eventReturnAt = Math.Min(_eventReturnAt, now + AfterCatch);
            if (_eventReturnAt >= 0f && now >= _eventReturnAt && _followAfterCatch)
            {
                _eventReturnAt = -1f;
                _followAfterCatch = false;
                StopCatchScare();
                RemoveCatchingEventity();
                GiveCameraBack();
                _eventCatchRunning = false;
                _scareDone = false;
                FollowPartnerDeath();
            }
            if (_eventReturnAt >= 0f && now >= _eventReturnAt)
            {
                _eventReturnAt = -1f;
                _eventFrozenCheckAt = now + FrozenCheckAfter;
                StopCatchScare();
                RemoveCatchingEventity();
                ReturnToEventStart();
                GiveCameraBack();
                _eventCatchRunning = false;
                _scareDone = false;
                LogControlState("right after coming back");
            }

            if (_eventFrozenCheckAt >= 0f && now >= _eventFrozenCheckAt)
            {
                _eventFrozenCheckAt = -1f;
                UnfreezeIfStuck("after coming back");
                ForceCameraBack();
                LogControlState("a few seconds after coming back");
            }

            if (_hudCheckAt >= 0f && now >= _hudCheckAt)
            {
                var terminal = Terminal(out _);
                if (TerminalBusy(terminal))
                {
                    _hudCheckAt = now + HudCheckAfter;
                    return;
                }
                _hudCheckAt = -1f;
                UnfreezeIfStuck("after the night ended");
            }
        }

        // whoever pressed the red button ends the night, everyone starts the next day next to them
        // moved after the day screen was gone, so you saw the jump
        // private const float FollowEnderAfter = 3.1f;
        private const float FollowEnderAfter = 0.865f;
        private const float StandBeside = 0.95f;
        private static ulong _nightEnder;
        private static float _followEnderAt = -1f;

        internal static void FollowNightEnder(ulong ender)
        {
            if (ender == 0 || ender == Net.Me) return;
            _nightEnder = ender;
            _followEnderAt = UnityEngine.Time.realtimeSinceStartup + FollowEnderAfter;
        }

        private static void MoveNextToNightEnder()
        {
            var terminal = Terminal(out _);
            if (TerminalBusy(terminal))
            {
                Plugin.Log.LogInfo($"[Event] the computer is open here, staying put instead of moving next to {Net.NameOf(_nightEnder)}");
                return;
            }

            var peer = Net.Get(_nightEnder);
            var body = PlayerBody();
            var myHead = LocalHead;
            if (peer == null || !peer.Head.HasValue || body == null || !myHead.HasValue) return;

            Vector3 headToBody = myHead.Value - body.position;
            Vector3 theirBody = peer.Head.Value - headToBody;
            Vector3 beside = theirBody + new Vector3(StandBeside * (Net.MySlot % 2 == 0 ? 1f : -1f), 0f, 0f);

            Vector3 target = theirBody;
            Vector3 lookFrom = beside + Vector3.up * 1.2f;
            if (Physics.Raycast(lookFrom, Vector3.down, out RaycastHit floor, 3f, ~0, QueryTriggerInteraction.Ignore)) target = beside;

            R.CallStatic(R.T("TwoPixels.Helper.PlayerTeleport"), "Move", target);
            Plugin.Log.LogInfo($"[Event] moved next to {Net.NameOf(_nightEnder)}, who ended the night");
            // popped up in game and named event stuff, the log line is enough
            // CoopBehaviour.Notify($"{Net.NameOf(_nightEnder)} ended the night: starting the day next to them");
        }

        // reset progress in the log, so both players' numbers can be compared
        private const float ProgressLogEvery = 30.5f;
        private static float _nextProgressLog;
        private static string _lastProgress = "";

        private static void LogResetProgress(float now)
        {
            if (now < _nextProgressLog) return;
            _nextProgressLog = now + ProgressLogEvery;

            var progress = R.T(EventProgressT);
            var room = R.CallStatic(progress, "FindEventRoom");
            if (room == null) return;

            int collected = Convert.ToInt32(R.CallStatic(progress, "OpenCollected", room));
            int needed = Convert.ToInt32(R.CallStatic(progress, "ResetQuota"));
            int stage = EventStage();
            string line = $"stage {stage}, {collected} of {needed} balls toward the next reset";
            if (line == _lastProgress) return;
            _lastProgress = line;
            // Plugin.Log.LogInfo("[Event] reset progress here: " + line);
            string pickups = $"pickups sent {_pickupsSent}, received {_pickupsReceived} ({_pickupsApplied} applied, {_pickupsAlreadyHere} already collected here, {_pickupsNoSpot} spot not found)";
            Plugin.Log.LogInfo("[Event] reset progress here: " + line + " | " + pickups);
        }

        private static void UnfreezeIfStuck(string when)
        {
            if (_localDead) return;

            var controller = PlayerController();
            bool moving = controller != null && Convert.ToBoolean(R.Get(controller, "MovementEnabled"));
            bool hudHidden = false;
            foreach (var ui in R.FindAll(R.T("TwoPixels.Services.UserInterface.UserInterfaceService")))
            {
                if (Convert.ToBoolean(R.Get(ui, "IsHudHiddenForDeath"))) hudHidden = true;
                if (Convert.ToBoolean(R.Get(ui, "IsHudHiddenForScene"))) hudHidden = true;
            }
            if (moving && !hudHidden) return;

            Plugin.Log.LogWarning($"[Event] still stuck {when} (moving {moving}, hud hidden {hudHidden}), giving control and the hud back");
            SetMovement(true);
            ClearFade();
            ShowHudAgain();
        }

        // reset.exe, everybody resets once
        internal static void EventResetStarting()
        {
            _eventResetRunning = true;
        }

        internal static void EventResetFinished(bool worked)
        {
            _eventResetRunning = false;
            _spotIndex.Clear();
            _strayOk.Clear();

            if (!worked || !_connected || _replayingEventReset) return;

            int stage = EventStage();
            var message = Protocol.W.Begin(Msg.EventReset);
            message.I32(stage);
            message.SendAll(SteamNet.SendReliable);
            Plugin.Log.LogInfo($"[Event] reset to stage {stage}, telling everyone");
        }

        // the other game already reset, a few balls short here shouldnt stop it
        // refusing reloaded the player who reset in the middle of their reset animation
        internal static void CanResetForOthers(ref bool canReset)
        {
            if (canReset || !_replayingEventReset) return;

            var progress = R.T(EventProgressT);
            if (progress == null) return;

            var eventRoom = R.CallStatic(progress, "FindEventRoom");
            if (eventRoom == null) return;

            canReset = true;
            Plugin.Log.LogInfo("[Event] a few balls short of the reset here, resetting anyway to match the other player");
        }

        private static int EventStage()
        {
            var progress = R.T(EventProgressT);
            if (progress == null) return -1;
            return Convert.ToInt32(R.GetStatic(progress, "Stage"));
        }

        private static void OnEventReset(byte[] buf, int len)
        {
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            int theirStage = reader.I32();
            string who = Net.NameOf(Net.Sender);

            if (!InEventRun()) return;
            int myStage = EventStage();
            if (myStage >= theirStage) return;

            bool worked = false;
            _replayingEventReset = true;
            try
            {
                worked = Convert.ToBoolean(R.CallStatic(R.T(EventProgressT), "TryReset"));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Event] reset here failed: " + e.Message);
            }
            finally { _replayingEventReset = false; }

            if (worked)
            {
                Plugin.Log.LogInfo($"[Event] {who} used reset: reset here too (stage {EventStage()})");
                // popped up in game and named event stuff, the log line is enough
                // CoopBehaviour.Notify($"{who} reset the event");
                return;
            }

            Plugin.Log.LogWarning($"[Event] {who} used reset, but it was refused here (stage {myStage}, theirs {theirStage}); getting the host's world again");
            AskForHostWorldAgain();
        }

        private static void AskForHostWorldAgain()
        {
            if (_isHost)
            {
                HostSave.ResendToEveryone();
                // popped up in game and named event stuff, the log line is enough
                // CoopBehaviour.Notify("The reset didn't match here: sending everyone the host's world again");
                return;
            }
            Protocol.W.Begin(Msg.EventResync).SendTo(Net.HostId, SteamNet.SendReliable);
            // popped up in game and named event stuff, the log line is enough
            // CoopBehaviour.Notify("The reset didn't match here: getting the host's world again");
        }

        private static void OnEventResync()
        {
            if (!_isHost) return;
            Plugin.Log.LogInfo($"[Event] {Net.NameOf(Net.Sender)} asked for the host's world again");
            HostSave.ResendTo(Net.Sender);
        }
    }
}
