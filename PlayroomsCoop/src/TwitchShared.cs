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
        private const string TwitchNoiseT = "TwoPixels.BackroomCleaner.Twitch.TwitchNoise";

        // happen to each player
        // the noise and the helpers were missing, and the robot strike only stopped the robots on the hosts game
        // private static readonly HashSet<string> TwitchForEveryone = new HashSet<string> { "LightsOut", "VentScare", "BagHole", "Balls", "FakeClosing", "Cage" };
        private static readonly HashSet<string> TwitchForEveryone = new HashSet<string> { "LightsOut", "VentScare", "BagHole", "Balls", "FakeClosing", "Cage", "Noise", "RobotStrike", EventGameNames.TwitchHelpers };

        // cozy mode skips these, but the game still says they're done
        private static readonly HashSet<string> TwitchNotInCozy = new HashSet<string> { "LightsOut", "VentScare", "FakeClosing" };

        // change the shared world, so only the host's game runs them
        // gold landed next to the host and only the host saw it, now it falls where the chat is and TwitchGold shares it
        // private static readonly HashSet<string> TwitchForHost = new HashSet<string> { "Robot", "RobotStrike", EventGameNames.TwitchEventity, EventGameNames.TwitchScareEventity, EventGameNames.TwitchEventdrop, "GoldenBalls", "GoldTurn" };
        private static readonly HashSet<string> TwitchForHost = new HashSet<string> { "Robot", EventGameNames.TwitchEventity, EventGameNames.TwitchScareEventity, EventGameNames.TwitchEventdrop };

        private static bool _twitchForSomeone, _twitchRunning;
        private static object _ownTwitchEffects;

        private static void TwitchHooks()
        {
            R.Patch(R.T(TwitchEffectsT), "Execute", 1, typeof(Hooks), nameof(Hooks.TwitchExecutePrefix), nameof(Hooks.TwitchExecutePostfix));
            R.Patch(R.T(TwitchEffectsT), "SpawnRobot", 1, typeof(Hooks), null, nameof(Hooks.TwitchRobotPostfix));
            GoldHooks();
        }

        private static string TwitchAction(object effect)
        {
            var action = R.Get(effect, "Action");
            return action == null ? "" : action.ToString();
        }

        // some of the game's names give the event away
        private static string LogName(string action)
        {
            bool givesItAway = action == EventGameNames.TwitchEventity || action == EventGameNames.TwitchScareEventity
                || action == EventGameNames.TwitchEventdrop || action == EventGameNames.TwitchHelpers;
            return givesItAway ? "an event effect" : action;
        }

        // a guest's chat asked for a world effect, the host runs it instead
        // skipping leaves the outcome at its first value, Done, so the game doesn't retry it
        internal static bool TwitchExecuteStarting(object effect)
        {
            _twitchRunning = true;
            if (_twitchForSomeone || !_connected || _isHost) return true;
            string action = TwitchAction(effect);
            if (!TwitchForHost.Contains(action)) return true;

            SendTwitch(effect, action, true);
            Plugin.Log.LogInfo($"[Twitch] {LogName(action)} sent to the host's game");
            return false;
        }

        internal static void TwitchExecuteFinished(object effect, object outcome)
        {
            _twitchRunning = false;
            if (_twitchForSomeone || !_connected) return;
            if (outcome == null || outcome.ToString() != "Done") return;

            string action = TwitchAction(effect);
            if (!TwitchForEveryone.Contains(action)) return;
            if (TwitchNotInCozy.Contains(action) && Convert.ToBoolean(R.GetStatic(R.T(GameModeT), "IsCozy"))) return;

            SendTwitch(effect, action, false);
            if (action == "Noise") FindTwitchNoises();
        }

        private static void SendTwitch(object effect, string action, bool forHost)
        {
            var message = Protocol.W.Begin(Msg.TwitchShared);
            message.Str(action);
            message.I32(R.Get<int>(effect, "Amount"));
            message.Str(R.Get<string>(effect, "Who") ?? "");
            message.U8(forHost ? (byte)1 : (byte)0);
            message.Str(R.Get<string>(effect, "Cause") ?? "");
            message.Str(R.Get<string>(effect, "Message") ?? "");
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
            string cause = reader.Remaining > 0 ? reader.Str() : "";
            string notice = reader.Remaining > 0 ? reader.Str() : "";

            var effects = TwitchEffectsHere();
            if (effects == null)
            {
                Plugin.Log.LogInfo($"[Twitch] {LogName(action)} from {Net.NameOf(Net.Sender)}'s chat, but twitch effects aren't ready here");
                return;
            }

            _twitchForSomeone = true;
            try
            {
                if (forHost) RunTwitchForGuest(effects, action, amount, who, cause, notice);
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
                case "Noise":
                    R.CallStatic(R.T(TwitchNoiseT), "Spawn", amount);
                    FindTwitchNoises();
                    break;
                case "RobotStrike":
                    R.Call(effects, "RobotStrike", amount);
                    break;
                case EventGameNames.TwitchHelpers:
                    foreach (var helpers in R.FindAll(R.T(EventGameNames.EventHelpers)))
                    {
                        R.Call(helpers, "CallGuests", FewestHelpers);
                        break;
                    }
                    break;
                default:
                    return;
            }
            Plugin.Log.LogInfo($"[Twitch] {LogName(action)} from {Net.NameOf(Net.Sender)}'s chat, here too");
        }

        // the ringing follows a player around, the hosts eventities have to hear it from guests too
        private const int FewestHelpers = 3;
        private static readonly List<object> _twitchNoises = new List<object>();

        private static void FindTwitchNoises()
        {
            _twitchNoises.Clear();
            _twitchNoises.AddRange(R.FindAll(R.T(TwitchNoiseT)));
        }

        private static float TwitchNoiseRadius()
        {
            float loudest = 0f;
            foreach (var noise in _twitchNoises)
            {
                if (Alive(noise)) loudest = Math.Max(loudest, R.Get<float>(noise, "NoiseRadius"));
            }
            return loudest;
        }

        private static void RunTwitchForGuest(object effects, string action, int amount, string who, string cause, string notice)
        {
            if (!_isHost || !TwitchForHost.Contains(action)) return;

            var effect = Activator.CreateInstance(R.T(TwitchEffectT));
            R.Set(effect, "Action", Enum.Parse(R.T(TwitchActionT), action));
            R.Set(effect, "Amount", amount);
            R.Set(effect, "Who", who);
            R.Set(effect, "Cause", cause);
            R.Set(effect, "Message", notice);
            R.Set(effect, "FromChat", false);

            // ran it right away, but when the game wasnt ready for it the effect was just lost
            // R.Call(effects, "Execute", effect);
            // Plugin.Log.LogInfo($"[Twitch] {action} from {Net.NameOf(Net.Sender)}'s chat, run here for everyone");
            bool gameRunsTheQueue = !R.Same(effects, _ownTwitchEffects);
            R.Call(effects, gameRunsTheQueue ? "Enqueue" : "Execute", effect);
            Plugin.Log.LogInfo($"[Twitch] {LogName(action)} from {Net.NameOf(Net.Sender)}'s chat, runs here for everyone");
        }
    }
}
