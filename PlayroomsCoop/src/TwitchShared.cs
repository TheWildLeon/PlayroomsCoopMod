using System;
using System.Collections.Generic;

namespace PlayroomsCoop
{
    // twitch effects reach everyone: per player ones play on every game, world ones run on the host's game
    internal static partial class World
    {
        private const string TwitchEffectsT = "TwoPixels.BackroomCleaner.Twitch.TwitchEffects";
        private const string TwitchEffectT = "TwoPixels.BackroomCleaner.Twitch.TwitchEffect";
        private const string TwitchHostT = "TwoPixels.BackroomCleaner.Twitch.TwitchHost";
        private const string TwitchCageT = "TwoPixels.BackroomCleaner.Twitch.TwitchCage";
        private const string TwitchActionT = "TwoPixels.BackroomCleaner.Twitch.TwitchActionType";

        // happen to each player
        private static readonly HashSet<string> TwitchForEveryone = new HashSet<string> { "LightsOut", "VentScare", "BagHole", "Balls", "FakeClosing", "Cage" };

        // change the shared world, so only the host's game runs them
        private static readonly HashSet<string> TwitchForHost = new HashSet<string> { "Robot", "RobotStrike", EventGameNames.TwitchEventity, EventGameNames.TwitchScareEventity, EventGameNames.TwitchEventdrop, "GoldenBalls", "GoldTurn" };

        private static bool _twitchForSomeone;
        private static object _ownTwitchEffects;

        private static void TwitchHooks()
        {
            R.Patch(R.T(TwitchEffectsT), "Execute", 1, typeof(Hooks), nameof(Hooks.TwitchExecutePrefix), nameof(Hooks.TwitchExecutePostfix));
        }

        private static string TwitchAction(object effect)
        {
            var action = R.Get(effect, "Action");
            return action == null ? "" : action.ToString();
        }

        // a guest's chat asked for a world effect, the host runs it instead
        // skipping leaves the outcome at its first value, Done, so the game doesn't retry it
        internal static bool TwitchExecuteStarting(object effect)
        {
            if (_twitchForSomeone || !_connected || _isHost) return true;
            string action = TwitchAction(effect);
            if (!TwitchForHost.Contains(action)) return true;

            SendTwitch(effect, action, true);
            Plugin.Log.LogInfo($"[Twitch] {action} sent to the host's game");
            return false;
        }

        internal static void TwitchExecuteFinished(object effect, object outcome)
        {
            if (_twitchForSomeone || !_connected) return;
            if (outcome == null || outcome.ToString() != "Done") return;

            string action = TwitchAction(effect);
            if (!TwitchForEveryone.Contains(action)) return;
            SendTwitch(effect, action, false);
        }

        private static void SendTwitch(object effect, string action, bool forHost)
        {
            var message = Protocol.W.Begin(Msg.TwitchShared);
            message.Str(action);
            message.I32(R.Get<int>(effect, "Amount"));
            message.Str(R.Get<string>(effect, "Who") ?? "");
            message.U8(forHost ? (byte)1 : (byte)0);
            if (forHost) message.SendTo(Net.HostId, SteamNet.SendReliable);
            else message.SendAll(SteamNet.SendReliable);
        }

        private static void OnTwitchShared(byte[] buf, int len)
        {
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            string action = reader.Str();
            int amount = reader.I32();
            string who = reader.Str();
            bool forHost = reader.U8() == 1;

            var effects = TwitchEffectsHere();
            if (effects == null)
            {
                Plugin.Log.LogInfo($"[Twitch] {action} from {Net.NameOf(Net.Sender)}'s chat, but twitch effects aren't ready here");
                return;
            }

            _twitchForSomeone = true;
            try
            {
                if (forHost) RunTwitchForGuest(effects, action, amount, who);
                else PlayTwitchHere(effects, action, amount, who);
            }
            finally { _twitchForSomeone = false; }
        }

        // the game's own effects object, or one of ours when this player isn't streaming
        private static object TwitchEffectsHere()
        {
            var host = R.GetStatic(R.T(TwitchHostT), "Instance");
            var effects = host == null ? null : R.Get(host, "_effects");
            if (effects != null) return effects;
            if (_ownTwitchEffects != null) return _ownTwitchEffects;

            var behaviour = CoopBehaviour.Current;
            if (behaviour == null) return null;
            _ownTwitchEffects = Activator.CreateInstance(R.T(TwitchEffectsT), behaviour);
            return _ownTwitchEffects;
        }

        private static void PlayTwitchHere(object effects, string action, int amount, string who)
        {
            switch (action)
            {
                case "LightsOut":
                    R.Call(effects, "LightsOut", amount);
                    break;
                case "VentScare":
                    R.Call(effects, "VentScare");
                    break;
                case "BagHole":
                    R.Call(effects, "BagHole", amount);
                    break;
                case "Balls":
                    var rainArgs = new object[] { amount, null };
                    R.Call(effects, "TryRainBalls", rainArgs);
                    break;
                case "FakeClosing":
                    var music = R.GetStatic(R.T(EventGameNames.EventMusic), "Current");
                    if (music != null) R.Call(music, "FakeClosing", (float)amount);
                    break;
                case "Cage":
                    R.CallStatic(R.T(TwitchCageT), "Lock", (float)amount, who);
                    break;
                default:
                    return;
            }
            Plugin.Log.LogInfo($"[Twitch] {action} from {Net.NameOf(Net.Sender)}'s chat, here too");
        }

        private static void RunTwitchForGuest(object effects, string action, int amount, string who)
        {
            if (!_isHost || !TwitchForHost.Contains(action)) return;

            var effect = Activator.CreateInstance(R.T(TwitchEffectT));
            R.Set(effect, "Action", Enum.Parse(R.T(TwitchActionT), action));
            R.Set(effect, "Amount", amount);
            R.Set(effect, "Who", who);
            R.Set(effect, "FromChat", false);
            R.Call(effects, "Execute", effect);
            Plugin.Log.LogInfo($"[Twitch] {action} from {Net.NameOf(Net.Sender)}'s chat, run here for everyone");
        }
    }
}
