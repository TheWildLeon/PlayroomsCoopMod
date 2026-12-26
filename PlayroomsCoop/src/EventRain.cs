using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    // balls the event drops from the ceiling on its own, each game rains where its player is, so we share them
    internal static partial class World
    {
        // never found it, bepinex renames these
        // private const string RainRoutinePrefix = "<Rain>d__";
        private const string RainRoutinePrefix = "_Rain_d__";
        private const float RainSendEvery = 0.235f;
        private const float RainLogEvery = 9.45f;

        private struct RainBall
        {
            public int Spot;
            public Vector3 At;
            public Vector3 Velocity;
        }

        private static readonly Dictionary<string, List<RainBall>> _rainToSend = new Dictionary<string, List<RainBall>>();
        private static bool _inSharedRain, _applyingRain;
        private static float _nextRainSend, _nextRainLog;
        private static int _rainSent, _rainReceived, _rainShown, _rainAlreadyHere;

        private static void EventRainHooks()
        {
            var rainType = R.T(EventGameNames.EventRain);
            var roomType = R.T(RoomObjectT);
            if (rainType == null || roomType == null) return;

            R.Patch(rainType, "RainBalls", 2, typeof(Hooks), nameof(Hooks.TwitchRainPrefix), null);
            var rainRoutine = FindNestedType(rainType, RainRoutinePrefix);
            R.Patch(rainRoutine, "MoveNext", 0, typeof(Hooks), nameof(Hooks.RainStepPrefix), nameof(Hooks.RainStepPostfix));
            R.Patch(roomType, "RestoreCollectedBall", 3, typeof(Hooks), null, nameof(Hooks.BallRestoredPostfix));
        }

        // left twitch rain out, but every game picked different balls to drop so the floors didnt match
        // internal static void TwitchRainStarting() => _startingTwitchRain = true;
        // internal static void TwitchRainStarted() => _startingTwitchRain = false;
        //
        // internal static void RainStarted(object routine)
        // {
        //     if (!_startingTwitchRain || routine == null) return;
        //     _twitchRains.Add(R.Ptr(routine));
        // }
        //
        // internal static void RainStepStarting(object routine)
        // {
        //     _inSharedRain = routine != null && !_twitchRains.Contains(R.Ptr(routine));
        // }
        internal static void RainStepStarting(object routine) => _inSharedRain = routine != null;

        // twitch rain falls on every player, so each game only drops its part of it
        internal static void ShareOutTwitchRain(ref int balls)
        {
            if (!_connected || balls <= 0) return;
            int players = Net.WorkSplit().Count;
            if (players < 2) return;
            balls = (balls + players - 1) / players;
        }

        internal static void RainStepFinished() => _inSharedRain = false;

        internal static void BallRestored(object room, int spot, Vector3 at, Vector3 velocity)
        {
            if (!_inSharedRain || _applyingRain) return;
            if (!_connected || !InEventRun()) return;

            string roomId = R.Get<string>(room, "RoomId");
            if (string.IsNullOrEmpty(roomId)) return;

            if (!_rainToSend.TryGetValue(roomId, out var balls))
            {
                balls = new List<RainBall>();
                _rainToSend[roomId] = balls;
            }

            var ball = new RainBall();
            ball.Spot = spot;
            ball.At = at;
            ball.Velocity = velocity;
            balls.Add(ball);
        }

        private static void RainTick(float now)
        {
            if (now < _nextRainSend) return;
            _nextRainSend = now + RainSendEvery;
            if (_rainToSend.Count == 0) return;

            foreach (var pair in _rainToSend)
            {
                if (pair.Value.Count == 0) continue;
                SendRainBalls(pair.Key, pair.Value);
            }
            _rainToSend.Clear();
            LogRainNowAndThen();
        }

        private static void SendRainBalls(string roomId, List<RainBall> balls)
        {
            int count = Math.Min(balls.Count, ushort.MaxValue);
            var message = Protocol.W.Begin(Msg.EventRainBalls);
            message.Str(roomId);
            message.U16((ushort)count);
            for (int i = 0; i < count; i++)
            {
                var ball = balls[i];
                message.I32(ball.Spot);
                message.F32(ball.At.x);
                message.F32(ball.At.y);
                message.F32(ball.At.z);
                message.F32(ball.Velocity.x);
                message.F32(ball.Velocity.y);
                message.F32(ball.Velocity.z);
            }
            message.SendAll(SteamNet.SendReliable);
            _rainSent += count;
        }

        // another player's rain, the same balls fall here
        private static void OnRainBalls(byte[] buf, int len)
        {
            if (!InEventRun()) return;
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            string roomId = reader.Str();
            int count = reader.U16();

            if (!_rooms.TryGetValue(roomId, out var room) || !Alive(room))
            {
                RefreshWorld(Time.realtimeSinceStartup);
                if (!_rooms.TryGetValue(roomId, out room)) return;
            }

            for (int i = 0; i < count; i++)
            {
                int spot = reader.I32();
                var at = new Vector3(reader.F32(), reader.F32(), reader.F32());
                var velocity = new Vector3(reader.F32(), reader.F32(), reader.F32());
                ShowRainBall(room, spot, at, velocity);
            }
            _rainReceived += count;
            LogRainNowAndThen();
        }

        private static void ShowRainBall(object room, int spot, Vector3 at, Vector3 velocity)
        {
            bool collectedHere = Convert.ToBoolean(R.Call(room, "IsSpotCollected", spot));
            if (!collectedHere)
            {
                _rainAlreadyHere++;
                return;
            }

            _applyingRain = true;
            try
            {
                R.Call(room, "RestoreCollectedBall", spot, at, velocity);
            }
            finally { _applyingRain = false; }
            _rainShown++;
        }

        private static void LogRainNowAndThen()
        {
            float now = Time.realtimeSinceStartup;
            if (now < _nextRainLog) return;
            _nextRainLog = now + RainLogEvery;
            Plugin.Log.LogInfo($"[Event] balls from the ceiling: sent {_rainSent}, received {_rainReceived} ({_rainShown} shown here, {_rainAlreadyHere} already on the floor here)");
        }

        private static void RainReset()
        {
            _rainToSend.Clear();
            _inSharedRain = false;
        }
    }
}
