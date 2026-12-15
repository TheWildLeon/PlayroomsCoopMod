using System;

namespace PlayroomsCoop
{
    // reset.exe, the reset animation plays on everyone's game, the reset itself still comes from OnEventReset
    internal static partial class World
    {
        private const string ResetSequenceT = "TwoPixels.BackroomCleaner.SeasonalResetSequence";

        private static bool _showingResetForSomeone;
        private static bool _watchingResetShow;

        private static void ResetShowHooks()
        {
            R.Patch(R.T(ResetSequenceT), "Play", 2, typeof(Hooks), null, nameof(Hooks.ResetPlayPostfix));
        }

        // someone here started the real reset, the others play the animation without resetting
        internal static void OnLocalResetShow(bool dry, bool started)
        {
            if (!started || dry || _showingResetForSomeone || !_connected || !InEventRun()) return;
            Protocol.W.Begin(Msg.EventResetShow).SendAll(SteamNet.SendReliable);
        }

        private static void OnEventResetShow()
        {
            if (!InEventRun()) return;
            if (Convert.ToBoolean(R.GetStatic(R.T(ResetSequenceT), "IsRunning"))) return;

            var terminal = Terminal(out _);
            bool started;
            _showingResetForSomeone = true;
            try
            {
                started = Convert.ToBoolean(R.CallStatic(R.T(ResetSequenceT), "Play", terminal, true));
            }
            finally { _showingResetForSomeone = false; }

            if (!started)
            {
                Plugin.Log.LogInfo($"[Event] {Net.NameOf(Net.Sender)} used reset, couldn't play the reset animation here");
                return;
            }
            _watchingResetShow = true;
            Plugin.Log.LogInfo($"[Event] {Net.NameOf(Net.Sender)} used reset: playing the reset animation here too");
        }

        // the animation ends looking at the computer, give the camera back once it's done
        private static void ResetShowTick()
        {
            if (!_watchingResetShow) return;
            if (Convert.ToBoolean(R.GetStatic(R.T(ResetSequenceT), "IsRunning"))) return;

            _watchingResetShow = false;
            var terminal = Terminal(out _);
            if (TerminalBusy(terminal)) return;

            GiveCameraBack();
            SetMovement(true);
            Plugin.Log.LogInfo("[Event] reset animation finished here, controls back");
        }
    }
}
