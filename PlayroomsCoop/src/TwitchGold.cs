using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    // golden balls from twitch and from the ceiling, same ball on every game, gone everywhere once someone takes it
    internal static partial class World
    {
        private const float GoldCheckEvery = 0.255f;

        private sealed class GoldenBall
        {
            public ulong From;
            public int Number;
            public object Ball;
        }

        private static readonly List<GoldenBall> _goldenBalls = new List<GoldenBall>();
        private static bool _copyingGold;
        private static int _goldNumber;
        private static float _nextGoldCheck;

        private static void GoldHooks()
        {
            R.Patch(R.T("TwoPixels.Ball.BallService"), "SpawnGoldenBall", 5, typeof(Hooks), null, nameof(Hooks.GoldenBallPostfix));
        }

        internal static void GoldenBallMade(object ball, Vector3 at, Vector3 velocity)
        {
            if (_copyingGold || !_connected || ball == null) return;
            if (!_twitchRunning && !_inSharedRain) return;

            _goldNumber++;
            _goldenBalls.Add(new GoldenBall { From = Net.Me, Number = _goldNumber, Ball = ball });

            var message = Protocol.W.Begin(Msg.GoldenBall);
            message.I32(_goldNumber);
            message.F32(at.x);
            message.F32(at.y);
            message.F32(at.z);
            message.F32(velocity.x);
            message.F32(velocity.y);
            message.F32(velocity.z);
            message.SendAll(SteamNet.SendReliable);
        }

        private static void OnGoldenBall(byte[] buf, int len)
        {
            if (!InEventRun()) return;
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            int number = reader.I32();
            var at = new Vector3(reader.F32(), reader.F32(), reader.F32());
            var velocity = new Vector3(reader.F32(), reader.F32(), reader.F32());

            var rain = R.GetStatic(R.T(EventGameNames.EventRain), "Current");
            if (!Alive(rain)) return;

            object ball;
            _copyingGold = true;
            try { ball = R.Call(rain, "SpawnRainGold", at, velocity); }
            finally { _copyingGold = false; }
            if (ball == null) return;

            _goldenBalls.Add(new GoldenBall { From = Net.Sender, Number = number, Ball = ball });
        }

        private static bool StillLyingAround(object ball)
        {
            if (!Alive(ball) || !R.Get<bool>(ball, "IsLoose")) return false;
            return Convert.ToBoolean(R.CallStatic(R.T(EventGameNames.EventRain), "IsStillOut", ball));
        }

        private static void GoldTick(float now)
        {
            if (_goldenBalls.Count == 0 || now < _nextGoldCheck) return;
            _nextGoldCheck = now + GoldCheckEvery;

            for (int i = _goldenBalls.Count - 1; i >= 0; i--)
            {
                var gold = _goldenBalls[i];
                if (StillLyingAround(gold.Ball)) continue;
                _goldenBalls.RemoveAt(i);

                var message = Protocol.W.Begin(Msg.GoldenBallTaken);
                message.U64(gold.From);
                message.I32(gold.Number);
                message.SendAll(SteamNet.SendReliable);
            }
        }

        private static void OnGoldenBallTaken(byte[] buf, int len)
        {
            var reader = new Reader(buf, len, Protocol.HeaderSize);
            ulong from = reader.U64();
            int number = reader.I32();

            for (int i = _goldenBalls.Count - 1; i >= 0; i--)
            {
                var gold = _goldenBalls[i];
                if (gold.From != from || gold.Number != number) continue;
                _goldenBalls.RemoveAt(i);

                if (StillLyingAround(gold.Ball)) R.Call(BallServiceObj, "DespawnLooseBall", gold.Ball);
                return;
            }
        }

        private static void GoldReset()
        {
            _goldenBalls.Clear();
            _copyingGold = false;
            _twitchRunning = false;
        }
    }
}
