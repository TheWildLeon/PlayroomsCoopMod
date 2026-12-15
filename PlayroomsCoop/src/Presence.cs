using System;

namespace PlayroomsCoop
{
    // telling friends we have the mod through steam status
    internal static class Presence
    {
        // numbers to tweak
        private const string StatusKey = "playroomscoop";
        private const float OwnStatusCheckEvery = 31.7f;
        private const int MostResets = 3;

        public const string LobbyNone = "none";
        public const string LobbyOpen = "open";
        public const string LobbyFull = "full";

        public struct FriendStatus
        {
            public bool HasMod;
            public byte ProtocolVersion;
            public string ModVersion;
            public bool Hosting;
            public bool Open;
        }

        private static string _myStatus;
        private static string _myLobby;
        private static float _nextOwnCheck;
        private static int _resets;

        // steam wouldn't take it, so ping like before
        public static bool Failed { get; private set; }

        // our own status
        public static void Publish(float now, string lobby)
        {
            if (Failed) return;

            try
            {
                if (lobby != _myLobby)
                {
                    SetStatus(now, lobby);
                    return;
                }

                if (now < _nextOwnCheck) return;
                _nextOwnCheck = now + OwnStatusCheckEvery;
                CheckOwnStatus();
            }
            catch (Exception e)
            {
                GiveUp("setting our steam status", e);
            }
        }

        private static void SetStatus(float now, string lobby)
        {
            _myLobby = lobby;
            _nextOwnCheck = now + OwnStatusCheckEvery;
            _myStatus = Protocol.Version + " " + Plugin.Version + " " + lobby;

            bool worked = SteamNet.SetMyStatus(StatusKey, _myStatus);
            if (worked)
            {
                Plugin.Log.LogInfo($"[Net] steam status: co-op {Plugin.Version}, lobby {lobby}");
                return;
            }

            Failed = true;
            Plugin.Log.LogWarning("[Net] steam wouldn't take the co-op status, finding friends by pinging them instead");
        }

        // put it back if something cleared it
        private static void CheckOwnStatus()
        {
            string current = SteamNet.FriendStatus(SteamNet.MySteamId, StatusKey);
            if (current == _myStatus) return;
            if (_resets >= MostResets) return;

            _resets++;
            Plugin.Log.LogInfo($"[Net] the co-op steam status was gone, setting it again ({_resets} of {MostResets})");
            SteamNet.SetMyStatus(StatusKey, _myStatus);
        }

        // reading a friend's status
        public static FriendStatus Read(ulong friendId)
        {
            var result = new FriendStatus();
            if (Failed) return result;

            string status;
            try
            {
                status = SteamNet.FriendStatus(friendId, StatusKey);
            }
            catch (Exception e)
            {
                GiveUp("reading a friend's steam status", e);
                return result;
            }
            if (string.IsNullOrEmpty(status)) return result;

            string[] words = status.Split(' ');
            if (!byte.TryParse(words[0], out byte protocol)) return result;

            string version = words.Length > 1 ? words[1] : "?";
            string lobby = words.Length > 2 ? words[2] : LobbyNone;

            result.HasMod = true;
            result.ProtocolVersion = protocol;
            result.ModVersion = SteamNet.Plain(version);
            result.Hosting = lobby == LobbyOpen || lobby == LobbyFull;
            result.Open = lobby == LobbyOpen;
            return result;
        }

        private static void GiveUp(string step, Exception e)
        {
            Failed = true;
            Plugin.Log.LogWarning($"[Net] {step} failed ({e.Message}), finding friends by pinging them instead");
        }
    }
}
