using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace PlayroomsCoop
{
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BasePlugin
    {
        public const string Guid = "com.playroomscoop.mod";
        public const string Name = "Playrooms Co-op";
        // public const string Version = "1.2.2";
        // public const string Version = "1.2.3";
        // public const string Version = "1.3.0";
        // public const string Version = "1.3.1";
        // public const string Version = "1.3.2-test1";
        // public const string Version = "1.3.2-test2";
        // public const string Version = "1.3.2-test3";
        // public const string Version = "1.3.2-test4";
        // public const string Version = "1.3.2";
        // public const string Version = "1.3.3-test1";
        // public const string Version = "1.3.3";
        // public const string Version = "1.3.4";
        // public const string Version = "1.3.5-test1";
        // public const string Version = "1.3.5-test2";
        // public const string Version = "1.3.5-test3";
        // public const string Version = "1.3.5";
        // public const string Version = "1.3.6-test1";
        // public const string Version = "1.3.6-test2";
        // public const string Version = "1.3.6";
        // public const string Version = "1.3.7";
        public const string Version = "1.3.8";
        public const string PRCNG = "621585539";

        internal static new ManualLogSource Log;

        internal static ConfigEntry<int> MenuKey, MyColor;
        internal static ConfigEntry<string> Player1Color;
        internal static ConfigEntry<string> Player2Color;
        internal static ConfigEntry<float> Glow;
        internal static ConfigEntry<float> HdrpGlowScale;
        internal static ConfigEntry<bool> ShowNames;
        internal static ConfigEntry<int> SendRate;
        internal static ConfigEntry<bool> ForceSteamRelay;
        internal static ConfigEntry<float> EntitySenseRadius, AmbientScareMultiplier;
        internal static ConfigEntry<bool> RepeatScaresInCoop;
        internal static ConfigEntry<bool> SyncBalls, SyncPits, SyncEntity, SyncDayTime, SyncUpgrades, SyncObjects, SharedWallet, SyncDoors, KeepDoorsOpen, SyncUnlocks, SyncBoards, SyncProps, UseHostSave;
        internal static ConfigEntry<string> PitDropStyle;
        internal static ConfigEntry<bool> ShowHandVacEffects;
        internal static ConfigEntry<bool> ReplayBroom, SyncSusanne, ClientVents, FixStrayBalls, CoopRespawn, BetterUnstuck, ShowBroom, CheckHostSave, MainMenuButton;
        internal static ConfigEntry<float> BallCorrection;
        internal static ConfigEntry<bool> PerfLog, AutoLowerGraphics, TrimFarAway;
        internal static ConfigEntry<bool> SmoothLightsOut;
        internal static ConfigEntry<bool> ExpandedSkills;
        internal static ConfigEntry<float> PileRadiusScale, LowFps;

        public override void Load()
        {
            Log = base.Log;

            MenuKey = Config.Bind("Controls", "MenuKey", 0x77,
                "Windows virtual-key code that opens the co-op menu. 0x77 = F8, 0x76 = F7, 0x78 = F9.");
            Player1Color = Config.Bind("Avatars", "Player1Color", "#D63A3A", "Player 1 (host) default colour, hex (used until a colour is picked in the lobby).");
            Player2Color = Config.Bind("Avatars", "Player2Color", "#3A6BE8", "Player 2 default colour, hex (used until a colour is picked in the lobby).");
            MyColor = Config.Bind("Avatars", "MyColor", -1, "Your avatar colour as picked in the lobby (0 to 13). -1 = the default for your player number.");
            Glow = Config.Bind("Avatars", "BodyGlow", 0f, "Avatar self-glow (0 = lit by the game only). Small values like 0.1 make players easier to spot in the dark.");
            HdrpGlowScale = Config.Bind("Avatars", "GlowBrightness", 1f, "Multiplier for the glow brightness. Raise it if the glow is invisible, lower it if avatars look blown out.");
            ShowNames = Config.Bind("Avatars", "ShowNames", true, "Show other players' names above their avatars.");
            SendRate = Config.Bind("Network", "SendRate", 20, "Position updates per second (10-60).");
            ForceSteamRelay = Config.Bind("Network", "ForceSteamRelay", false, "Route every connection through Steam's relay servers, even on the same network. For testing what players in different houses get. Restart the game after changing.");
            SyncBalls = Config.Bind("World", "SyncBalls", true, "Balls picked up by one player disappear for everyone.");
            SyncPits = Config.Bind("World", "SyncPits", true, "Ball pit fill levels are shared.");
            SyncEntity = Config.Bind("World", "SyncEntity", true, "The host's entity hunts every player; the clients' copies follow it.");
            SyncDayTime = Config.Bind("World", "SyncDayTime", true, "Clients' day/night clocks follow the host's.");
            SyncUpgrades = Config.Bind("World", "SyncUpgrades", true, "Upgrades and shop items bought by any player apply to everyone.");
            SharedWallet = Config.Bind("World", "SharedWallet", true, "One shared wallet: the host's balance is used, and anyone earning or spending changes it for everyone.");
            SyncObjects = Config.Bind("World", "SyncRobotsAndVacuums", true, "Robots, vacuum devices and charging stations are shared: one copy everyone can use. Each robot runs on the game of the player nearest to it.");
            SyncDoors = Config.Bind("World", "SyncDoors", true, "Doors opened or closed by one player open or close for everyone.");
            KeepDoorsOpen = Config.Bind("World", "KeepDoorsOpen", true, "In co-op, opening a hallway door no longer closes the other open hallway doors (the game normally keeps only one open).");
            SyncUnlocks = Config.Bind("World", "SyncWorldPurchases", true, "Things bought out in the world (vents, TVs, robots...) count for everyone.");
            SyncBoards = Config.Bind("World", "SyncWhiteboards", true, "Drawings on whiteboards show up for everyone.");
            EntitySenseRadius = Config.Bind("World", "EntitySenseRadius", 3f, "Meters. Any player this close to the entity is noticed even without being seen, so nobody can sneak up behind it. 0 = off.");
            SyncProps = Config.Bind("World", "SyncLooseObjects", true, "Tables, chairs and other loose objects moved by one player move for everyone.");
            AmbientScareMultiplier = Config.Bind("World", "AmbientScareMultiplier", 1.5f, "Daytime scares (flickering lamps, footsteps, peeks...) per extra player in the world: 1.5 = 2 players 1.5x, 3 players 2x, 4 players 2.5x, with shorter gaps between them. 1 = same as solo, max 2. Cozy mode is never changed. The night entity is not affected.");
            RepeatScaresInCoop = Config.Bind("World", "RepeatScaresInCoop", true, "In co-op with more than one player in the world, daytime scares that normally happen only once per save can happen again, at most every 4 days. Scares with a cutscene stay one time. Back to normal when you play solo.");
            UseHostSave = Config.Bind("World", "PlayOnHostSave", true, "Clients play a copy of the host's save; their own save is set aside and restored after the session. Off = each player loads their own save and they're merged.");
            CheckHostSave = Config.Bind("World", "CheckHostSave", true, "Check the host's save before loading it and refuse anything that isn't a normal Playrooms save. Leave this on.");
            PitDropStyle = Config.Bind("World", "PitDropStyle", "vacuum", "How other players' balls arrive in your pit: vacuum, handvacuum, flight (arc from the player) or robot (old behaviour).");
            ReplayBroom = Config.Bind("World", "ReplayBroom", true, "Replay other players' brooms on your side so large piles move smoothly. Off = send live ball positions instead.");
            SyncSusanne = Config.Bind("World", "SyncSusanne", true, "One shared Susanne (hall monitor and office): she goes after whoever sets her off, and everyone sees and hears her.");
            BallCorrection = Config.Bind("World", "BallCorrection", 0.10f, "Meters. After a push, balls that settled further than this from where they settled for another player slide into place. Lower = closer match, more sliding.");
            ClientVents = Config.Bind("World", "ClientVents", true, "Clients' vents swallow balls on their own screen too (the host still does the counting). Off = only the host's vents run.");
            // said works in solo too, but solo only checks after reset room balls now
            // FixStrayBalls = Config.Bind("World", "FixStrayBalls", true, "Move balls stuck outside the playable area (inside walls, behind them, under the floor) back to the nearest walkable spot. Works in solo too.");
            FixStrayBalls = Config.Bind("World", "FixStrayBalls", true, "Move balls stuck outside the playable area (inside walls, behind them, under the floor) back to the nearest walkable spot. In co-op it checks every day. In solo it only checks a room after Reset Room Balls, since the game moves stuck balls back itself each morning.");
            CoopRespawn = Config.Bind("World", "CoopRespawn", true, "Caught while another player is safe (daytime, or in the clean room at night): you wake up in the clean room instead of dying.");
            BetterUnstuck = Config.Bind("World", "BetterUnstuck", true, "Unstuck (pause menu) moves you next to the nearest player standing somewhere walkable, otherwise back to the clean room. 10 s cooldown. Works in solo too (clean room).");
            MainMenuButton = Config.Bind("Controls", "MainMenuButton", true, "Show a Co-op menu button at the bottom right of the main menu. The menu key works either way.");
            ShowBroom = Config.Bind("Players", "ShowBroom", true, "Show a broom in other players' hands while they push with it.");
            ShowHandVacEffects = Config.Bind("Players", "ShowHandVacuumEffects", true, "Show the air lines, dust and spinning balls of other players' hand vacuums.");
            PileRadiusScale = Config.Bind("Performance", "PileRadiusScale", 0.75f, "In co-op, how far around you balls stay awake with full physics, compared with your quality setting. Lower = smoother in big piles, but far balls react a moment later. 1 = same as solo.");
            AutoLowerGraphics = Config.Bind("Performance", "AutoLowerGraphics", true, "In co-op, lower some graphics (ball shadows, portal quality, ball detail, lamp shadows) step by step while your fps stays under LowFps, and put them back when it recovers.");
            LowFps = Config.Bind("Performance", "LowFps", 40f, "Frames per second below which AutoLowerGraphics starts lowering graphics.");
            TrimFarAway = Config.Bind("Performance", "TrimFarAway", true, "In co-op, always draw and simulate less far from you: water ripples, sleeping ball shadows, far ball detail and portal views. Balls other players move far from you skip the in-between motion and land where they stop. Set to false for solo-like detail.");
            ExpandedSkills = Config.Bind("World", "ExpandedSkills", true, "Expanded skills: 32 upgrades go up to level 8 instead of 5. Your save only keeps the normal levels, the extra ones come back when you load. In co-op the host's choice is used. Turning it off takes effect after restarting the game.");
            SmoothLightsOut = Config.Bind("Performance", "SmoothLightsOut", true, "Spread the work the game does when the lights go out over more frames, so it hitches less. Reflections catch up a moment later. Works in solo too.");
            PerfLog = Config.Bind("Debug", "PerfLog", true, "Write a line to the log every 30 s showing how much frame time each co-op feature uses.");
            World.Init();

            if (!ClassInjector.IsTypeRegisteredInIl2Cpp<CoopBehaviour>())
                ClassInjector.RegisterTypeInIl2Cpp<CoopBehaviour>();
            AddComponent<CoopBehaviour>();

            Log.LogInfo($"{Name} {Version} loaded. Press F8 in game for the co-op menu.");
        }

        internal static Color ParseColor(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            hex = hex.Trim().TrimStart('#');
            if (hex.Length != 6 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint v))
                return fallback;
            return new Color(((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f, 1f);
        }
    }
}
