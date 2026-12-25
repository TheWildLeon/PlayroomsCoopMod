using System;
using UnityEngine;

namespace PlayroomsCoop
{
    internal static partial class World
    {
        public static Feature Respawn;

        private static bool _localSafe, _sentSafe, _localDead, _localHidden;
        private const string HideoutT = "TwoPixels.BackroomCleaner.SeasonalHideout";
        private static float _respawnAt = -1f, _respawnCooldownUntil, _nextSafeCheck, _followDeathAt = -1f;
        private static object _lockdown;
        private const float MaxJumpscareTime = 15f, AfterScare = 0.315f, CheckHomeAfter = 6.2f;
        private static volatile bool _scareDone;
        private static Action _onScareDone;
        private static object _scareDoneIl2Cpp;
        private static float _checkHomeAt = -1f;

        // everyone caught this close together ends the run
        private const float EveryoneDownWithin = 15f;
        private const float SafeResendEvery = 4.65f;
        private static float _myCaughtAt = -99f, _nextSafeResend;
        private static bool _followingDeath, _followAfterCatch, _sawDeathFlow;

        private static void RespawnInit() => Respawn = new Feature("Respawn", Plugin.CoopRespawn.Value);

        private static void RespawnReset()
        {
            foreach (var p in Net.Peers.Values) { p.Dead = false; p.Safe = false; p.CaughtAt = -99f; }
            _localSafe = false; _sentSafe = false; _localHidden = false;
            _respawnAt = -1f; _followDeathAt = -1f; _localDead = false; _checkHomeAt = -1f; _scareDone = false;
            _myCaughtAt = -99f; _followingDeath = false; _followAfterCatch = false; _sawDeathFlow = false;
        }

        // who counts as down or out
        private static bool CaughtLately(Net.Peer peer, float now)
        {
            return now - peer.CaughtAt < EveryoneDownWithin;
        }

        private static bool YouAreDown(float now)
        {
            if (_localDead || _respawnAt >= 0f || _eventCatchRunning || _eventReturnAt >= 0f) return true;
            return now - _myCaughtAt < EveryoneDownWithin;
        }

        private static bool EveryoneElseDown(float now)
        {
            foreach (var peer in Net.Peers.Values)
            {
                if (peer.Dead) continue;
                if (CaughtLately(peer, now)) continue;
                return false;
            }
            return true;
        }

        private static object Lockdown()
        {
            if (Alive(_lockdown)) return _lockdown;
            _lockdown = null;
            foreach (var l in R.FindAll(R.T("TwoPixels.Interactables.CleanRoomLockdown"))) { _lockdown = l; break; }
            return _lockdown;
        }

        private static bool IsDayPhase()
        {
            try { var dts = FindDayTime(Time.realtimeSinceStartup); return dts == null || Convert.ToInt32(R.Get(dts, "_phase")) == 0; }
            catch { return true; }
        }

        internal static bool OnDeathFlow(object playJumpscare, ref bool result)
        {
            if (!_connected || !Respawn.Enabled) return true;
            if (_followingDeath) return true;
            if (_localDead) { result = false; return false; }
            float now = Time.realtimeSinceStartup;
            // ignored it in the event too, but nothing gave the hud back there
            // if (_localSafe)
            // {
            //     Plugin.Log.LogInfo("[Respawn] the game tried to catch you while you're safe, ignored it");
            //     if (_isHost && InEventRun() && EventitiesShared()) QueueEventityReplacement(now);
            //     result = false;
            //     return false;
            // }
            // refused the death, so the eventity vanished and the catch never played
            // if (InEventRun()) return OnEventDeath(ref result);
            if (InEventRun()) return OnEventDeath(playJumpscare, ref result);
            if (_localSafe)
            {
                Plugin.Log.LogInfo("[Respawn] the game tried to catch you while you're safe, ignored it");
                _hudLostSince = -1f;
                result = false;
                return false;
            }
            if (_respawnAt >= 0f || now < _respawnCooldownUntil) { result = false; return false; }
            // ended the run when nobody else was in the clean room, even if they were fine outside
            // bool day = IsDayPhase();
            // bool alive = false, safe = false;
            // foreach (var p in Net.Peers.Values) { if (!p.Dead) alive = true; if (!p.Dead && p.Safe) safe = true; }
            // if (!alive || !(day || safe))
            // {
            //     Plugin.Log.LogInfo($"[Respawn] caught with nobody safe (anyone alive: {alive}, anyone in the clean room: {safe}): normal death");
            //     return true;
            // }
            if (EveryoneElseDown(now))
            {
                Plugin.Log.LogInfo("[Respawn] caught, and everyone else was caught in the last 15 s: the run is over");
                return true;
            }
            _myCaughtAt = now;
            _scareDone = false;
            bool played = false;
            SetMovement(false);
            try
            {
                if (playJumpscare != null)
                {
                    R.Call(playJumpscare, "Invoke", new object[] { ScareDoneCallback(playJumpscare) });
                    played = true;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Respawn] jumpscare: " + e.Message); }
            _respawnAt = now + (played ? MaxJumpscareTime : 0.5f);
            Protocol.W.Begin(Msg.PlayerRespawned).SendAll(SteamNet.SendReliable);
            // Plugin.Log.LogInfo("[Respawn] caught, someone else is safe: back to the clean room");
            Plugin.Log.LogInfo("[Respawn] caught, others are still going: back to the clean room");
            result = false;
            return false;
        }

        internal static void OnDeathFlowDone(bool started)
        {
            if (_eventCatchRunning) return;
            if (!started || !_connected) return;
            _localDead = true; _followDeathAt = -1f;
            _sawDeathFlow = false; _followAfterCatch = false;
            _respawnAt = -1f; _checkHomeAt = -1f; _eventFrozenCheckAt = -1f;
            Protocol.W.Begin(Msg.PlayerDied).SendAll(SteamNet.SendReliable);
            Plugin.Log.LogInfo("[Respawn] you died");
        }

        private static void RespawnTick(float now)
        {
            if (_followDeathAt >= 0f && now >= _followDeathAt) FollowPartnerDeath();
            if (_respawnAt >= 0f && _scareDone) { _scareDone = false; _respawnAt = Math.Min(_respawnAt, now + AfterScare); }
            if (_respawnAt >= 0f && now >= _respawnAt && _followAfterCatch)
            {
                _respawnAt = -1f;
                _followAfterCatch = false;
                FollowPartnerDeath();
            }
            if (_respawnAt >= 0f && now >= _respawnAt)
            {
                _respawnAt = -1f;
                _respawnCooldownUntil = now + 8f;
                _checkHomeAt = now + CheckHomeAfter;
                BringHome();
                GiveCameraBack();
                // CoopBehaviour.Notify("You were caught. Someone else is safe, so you're back in the clean room");
                CoopBehaviour.Notify("You were caught, so you're back in the clean room");
            }
            if (_checkHomeAt >= 0f && now >= _checkHomeAt)
            {
                _checkHomeAt = -1f;
                var c = PlayerController();
                bool moving = false;
                try { moving = c != null && Convert.ToBoolean(R.Get(c, "MovementEnabled")); } catch { }
                // only checked movement, the catch could still be holding the camera
                // if (!moving)
                bool cameraHeld = CameraHeld();
                if (!moving || cameraHeld)
                {
                    // Plugin.Log.LogWarning("[Respawn] still frozen after coming home, giving control back");
                    Plugin.Log.LogWarning($"[Respawn] still frozen after coming home (moving {moving}, camera held {cameraHeld}), giving control back");
                    try { if (c != null && !moving) R.Call(c, "ResetToStartPosition"); } catch { }
                    ForceCameraBack();
                    SetMovement(true);
                    ClearFade();
                    ShowHudAgain();
                }
            }
            if (now < _nextSafeCheck) return;
            _nextSafeCheck = now + 0.5f;
            CheckBackFromGameOver();
            if (!_hudWatchFailed)
            {
                try { WatchForLostHud(now); }
                catch (Exception e)
                {
                    _hudWatchFailed = true;
                    Plugin.Log.LogWarning("[Respawn] hud check: " + e.Message);
                }
            }

            // only sent when it changed, so a missed one stayed wrong
            // var lk = Lockdown();
            // bool safe = false;
            // try { safe = lk != null && Convert.ToBoolean(R.Call(lk, "IsPlayerInSafeVolume")); } catch { }
            // if (safe == _localSafe && _sentSafe) return;
            // _localSafe = safe; _sentSafe = true;
            // var w = Protocol.W.Begin(Msg.SafeState); w.U8(safe ? (byte)1 : (byte)0);
            // w.SendAll(SteamNet.SendReliable);
            bool safe = InEventRun() ? InEventStartRoom() : InCleanRoom();
            bool hidden = InEventRun() && YouAreHiding();
            // bool changed = safe != _localSafe || !_sentSafe;
            bool changed = safe != _localSafe || hidden != _localHidden || !_sentSafe;
            if (!changed && now < _nextSafeResend) return;

            if (hidden != _localHidden) Plugin.Log.LogInfo(hidden ? "[Event] you're hiding, eventities leave you alone" : "[Event] you came out of hiding");
            _localSafe = safe;
            _localHidden = hidden;
            _sentSafe = true;
            _nextSafeResend = now + SafeResendEvery;

            var w = Protocol.W.Begin(Msg.SafeState);
            w.U8(safe ? (byte)1 : (byte)0);
            w.U8(_localDead ? (byte)0 : (byte)1);
            w.U8(hidden ? (byte)1 : (byte)0);
            if (hidden) WriteHidingSpot(w);
            w.SendAll(SteamNet.SendReliable);
        }

        private static void WriteHidingSpot(Writer w)
        {
            var spot = R.GetStatic(R.T(HideoutT), "Occupied");
            var at = (Vector3)R.Get(spot, "EntryPoint");
            w.F32(at.x);
            w.F32(at.y);
            w.F32(at.z);
        }

        // the game keeps the hiding spot you're in, nothing when you're out
        private static bool YouAreHiding()
        {
            var hideoutType = R.T(HideoutT);
            if (hideoutType == null) return false;
            return R.GetStatic(hideoutType, "Occupied") != null;
        }

        private static bool InCleanRoom()
        {
            var lk = Lockdown();
            if (lk == null) return false;
            try
            {
                return Convert.ToBoolean(R.Call(lk, "IsPlayerInSafeVolume"));
            }
            catch (Exception e)
            {
                if (!_cleanRoomCheckFailed) Plugin.Log.LogWarning("[Respawn] clean room check: " + e.Message);
                _cleanRoomCheckFailed = true;
                return false;
            }
        }

        private static bool _cleanRoomCheckFailed;

        // hud hidden for a death that isnt happening, give it back
        private const float LostHudAfter = 10.85f;
        private static float _hudLostSince = -1f;
        private static bool _hudWatchFailed;

        private static void WatchForLostHud(float now)
        {
            bool dyingOrCaught = _localDead || _respawnAt >= 0f || _eventCatchRunning || _eventReturnAt >= 0f;
            var es = EnemyService();
            if (es != null && R.Get<bool>(es, "_deathFlowActive")) dyingOrCaught = true;
            if (dyingOrCaught)
            {
                _hudLostSince = -1f;
                return;
            }

            bool hidden = false;
            bool hiddenForScene = false;
            foreach (var ui in R.FindAll(R.T("TwoPixels.Services.UserInterface.UserInterfaceService")))
            {
                if (Convert.ToBoolean(R.Get(ui, "IsHudHiddenForDeath"))) hidden = true;
                if (Convert.ToBoolean(R.Get(ui, "IsHudHiddenForScene"))) hiddenForScene = true;
            }
            WatchHudAfterComputer(now, hiddenForScene);
            if (!hidden)
            {
                _hudLostSince = -1f;
                return;
            }

            if (_hudLostSince < 0f) _hudLostSince = now;
            if (now - _hudLostSince < LostHudAfter) return;

            _hudLostSince = -1f;
            Plugin.Log.LogWarning("[Respawn] the hud was hidden for a death that isn't happening, showing it again");
            foreach (var ui in R.FindAll(R.T("TwoPixels.Services.UserInterface.UserInterfaceService")))
            {
                R.Call(ui, "SetHudHiddenForDeath", false);
            }
        }

        // hud still hidden a while after the computer closed during the day
        private const float HudAfterComputer = 8.65f;
        private const float ComputerWasOpenWithin = 60f;
        private static float _computerOpenSeenAt = -99f, _sceneHudLostSince = -1f;

        private static void WatchHudAfterComputer(float now, bool hiddenForScene)
        {
            if (!hiddenForScene || _eventResetRunning || !IsDayPhase())
            {
                _sceneHudLostSince = -1f;
                return;
            }

            var terminal = Terminal(out _);
            if (TerminalBusy(terminal))
            {
                _computerOpenSeenAt = now;
                _sceneHudLostSince = -1f;
                return;
            }
            if (now - _computerOpenSeenAt > ComputerWasOpenWithin) return;

            if (_sceneHudLostSince < 0f) _sceneHudLostSince = now;
            if (now - _sceneHudLostSince < HudAfterComputer) return;

            _sceneHudLostSince = -1f;
            _computerOpenSeenAt = -99f;
            Plugin.Log.LogWarning("[Respawn] the hud stayed hidden after the computer closed, showing it again");
            foreach (var ui in R.FindAll(R.T("TwoPixels.Services.UserInterface.UserInterfaceService")))
            {
                R.Call(ui, "SetHudHiddenForScene", false);
            }
        }

        // back from the game over, so not dead any more
        private static void CheckBackFromGameOver()
        {
            if (!_localDead) return;
            var es = EnemyService();
            if (es == null) return;

            bool dying = R.Get<bool>(es, "_deathFlowActive");
            if (dying)
            {
                _sawDeathFlow = true;
                return;
            }
            if (!_sawDeathFlow) return;

            _localDead = false;
            _sawDeathFlow = false;
            _myCaughtAt = -99f;
            _sentSafe = false;
            Plugin.Log.LogInfo("[Respawn] back from the game over");
        }

        private static void BringHome()
        {
            foreach (var f in R.FindAll(R.T("TwoPixels.Interactables.FocusedSurfaceInteractable")))
            {
                try { if (Convert.ToBoolean(R.Get(f, "IsOpen"))) R.Call(f, "AbandonQuietly", true); } catch { }
            }
            var lk = Lockdown();
            if (lk != null)
            {
                try { R.Call(lk, "StartCoroutine", R.Call(lk, "BringHome")); return; }
                catch (Exception e) { Plugin.Log.LogWarning("[Respawn] BringHome: " + e.Message); }
            }
            try
            {
                var c = PlayerController();
                if (c != null) R.Call(c, "ResetToStartPosition");
                var es = EnemyService(); if (es != null) R.Call(es, "StandDownForNight");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Respawn] reset position: " + e.Message); }
            SetMovement(true);
            ClearFade();
        }

        private static object ScareDoneCallback(object playJumpscare)
        {
            if (_scareDoneIl2Cpp != null) return _scareDoneIl2Cpp;
            try
            {
                var actionType = playJumpscare.GetType().GetMethod("Invoke").GetParameters()[0].ParameterType;
                _onScareDone = () => _scareDone = true;
                var support = Type.GetType("Il2CppInterop.Runtime.DelegateSupport, Il2CppInterop.Runtime", true);
                var convert = support.GetMethod("ConvertDelegate").MakeGenericMethod(actionType);
                _scareDoneIl2Cpp = convert.Invoke(null, new object[] { _onScareDone });
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Respawn] jumpscare callback: " + e.Message); }
            return _scareDoneIl2Cpp;
        }

        // same done callback, built without a game delegate to copy the type from
        private static object ScareDoneAction()
        {
            if (_scareDoneIl2Cpp != null) return _scareDoneIl2Cpp;

            var actionType = R.T("Il2CppSystem.Action");
            _onScareDone = () => _scareDone = true;
            var support = Type.GetType("Il2CppInterop.Runtime.DelegateSupport, Il2CppInterop.Runtime", true);
            var convert = support.GetMethod("ConvertDelegate").MakeGenericMethod(actionType);
            _scareDoneIl2Cpp = convert.Invoke(null, new object[] { _onScareDone });
            return _scareDoneIl2Cpp;
        }

        private static object PlayerController()
        {
            try
            {
                var pp = R.GetStatic(R.T("TwoPixels.Player.PersistentPlayer"), "Instance");
                if (pp != null) { var c = R.Get(pp, "PlayerBehaviourController"); if (c != null) return c; }
            }
            catch { }
            foreach (var c in R.FindAll(R.T("TwoPixels.Player.PlayerBehaviourController"))) return c;
            return null;
        }

        private static void SetMovement(bool on)
        {
            try
            {
                var c = PlayerController();
                if (c == null) return;
                if (on) R.Call(c, "EnableMovementBehavioursRpc");
                else R.Call(c, "DisableMovementBehavioursRpc", true);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Respawn] movement: " + e.Message); }
        }

        private static void ClearFade()
        {
            try { R.CallStatic(R.T("TwoPixels.Helper.ScreenFade"), "Clear"); } catch { }
        }

        private static void OnRespawnMessage(Msg type, byte[] buf, int len)
        {
            var p = Net.Get(Net.Sender);
            if (p == null) return;
            switch (type)
            {
                case Msg.PlayerDied:
                    p.Dead = true;
                    p.CaughtAt = Time.realtimeSinceStartup;
                    Plugin.Log.LogInfo($"[Respawn] {p.Name} died");
                    // dropped it while we were still in our own catch, so we never followed
                    // if (!_localDead && _respawnAt < 0f) { _followDeathAt = Time.realtimeSinceStartup + 1.5f; _followName = p.Name; }
                    OtherPlayerDied(p);
                    break;
                case Msg.PlayerRespawned:
                    p.CaughtAt = Time.realtimeSinceStartup;
                    CoopBehaviour.Notify($"{p.Name} was caught and is back in the clean room");
                    break;
                case Msg.SafeState:
                {
                    // p.Safe = new Reader(buf, len, Protocol.HeaderSize).U8() == 1;
                    var reader = new Reader(buf, len, Protocol.HeaderSize);
                    p.Safe = reader.U8() == 1;
                    bool alive = reader.Remaining > 0 && reader.U8() == 1;
                    // p.Hidden = reader.Remaining > 0 && reader.U8() == 1;
                    bool wasHidden = p.Hidden;
                    p.Hidden = reader.Remaining > 0 && reader.U8() == 1;
                    if (p.Hidden && reader.Remaining >= 12) p.HideAt = new Vector3(reader.F32(), reader.F32(), reader.F32());
                    if (p.Hidden && !wasHidden) GuestStartedHiding(p);
                    if (alive && p.Dead)
                    {
                        p.Dead = false;
                        Plugin.Log.LogInfo($"[Respawn] {p.Name} is back from the game over");
                    }
                    break;
                }
            }
        }

        // someone's run ended, ours ends too if we were caught as well
        private static void OtherPlayerDied(Net.Peer peer)
        {
            if (_localDead) return;

            float now = Time.realtimeSinceStartup;
            _followName = peer.Name;
            if (!YouAreDown(now))
            {
                Plugin.Log.LogInfo($"[Respawn] {peer.Name}'s run ended, but you weren't caught, so yours goes on");
                return;
            }

            bool catchStillPlaying = _respawnAt >= 0f || _eventCatchRunning || _eventReturnAt >= 0f;
            if (catchStillPlaying)
            {
                _followAfterCatch = true;
                Plugin.Log.LogInfo("[Respawn] everyone was caught: the run ends here once your catch is done");
                return;
            }
            _followDeathAt = now + 1.5f;
        }

        // private static void RespawnNewDay() { foreach (var p in Net.Peers.Values) p.Dead = false; }
        private static void RespawnNewDay()
        {
            foreach (var p in Net.Peers.Values) p.Dead = false;
            _myCaughtAt = -99f;
        }

        internal static void OnPeerJoined() { _sentSafe = false; _capsSent = false; }

        private static string _followName;

        private static void FollowPartnerDeath()
        {
            _followDeathAt = -1f;
            if (_localDead) return;
            var es = EnemyService();
            if (es == null) return;
            try { if (Convert.ToBoolean(R.Get(es, "_deathFlowActive"))) return; } catch { }
            // tried this first, opened the game over without the rest of the death, so the game sometimes locked up
            // _localDead = true;
            // Plugin.Log.LogInfo("[Respawn] someone was caught with nobody safe: ending the run here too");
            // CoopBehaviour.Notify($"{SteamNet.Plain(_followName ?? "A player")} was caught and nobody was safe. The run is over");
            // try { R.Set(es, "_deathFlowActive", true); } catch { }
            // try { R.Call(es, "ShowGameOver"); }
            // catch (Exception e) { Plugin.Log.LogWarning("[Respawn] game over: " + e.Message); }
            Plugin.Log.LogInfo("[Respawn] everyone was caught: ending the run here too");
            CoopBehaviour.Notify($"{SteamNet.Plain(_followName ?? "A player")} was caught too. Everyone is down, so the run is over");
            _respawnAt = -1f;
            _checkHomeAt = -1f;
            _eventFrozenCheckAt = -1f;

            string killer = InEventRun() ? EventGameNames.EventityDeathSource : null;
            bool started = false;
            _followingDeath = true;
            try
            {
                started = Convert.ToBoolean(R.Call(es, "TriggerDeathFlow", null, killer));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Respawn] the game's death: " + e.Message);
            }
            _followingDeath = false;
            if (started || _localDead) return;

            Plugin.Log.LogInfo("[Respawn] the game didn't start its own death, showing the game over directly");
            _localDead = true;
            try { R.Set(es, "_deathFlowActive", true); } catch { }
            try { R.Call(es, "ShowGameOver"); }
            catch (Exception e) { Plugin.Log.LogWarning("[Respawn] game over: " + e.Message); }
        }
    }
}
