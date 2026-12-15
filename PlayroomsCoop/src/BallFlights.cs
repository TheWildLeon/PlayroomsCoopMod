using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    // ball flights everyone can see
    internal static partial class World
    {
        private enum FlightKind : byte { ToCamera, ToTarget, Intake, ArcFromView, ArcFrom, Drop }

        private struct BallFlight
        {
            public FlightKind Kind;
            public Vector3 Start, End, Scale;
            public Color Color;
            public float Duration, A, B, Delay;
            public float DueAt;
            public ulong From;
        }

        private const string FlightSystemT = "TwoPixels.Ball.BallFlightSystem";
        private const int FlightBatch = 18, MaxQueuedFlights = 400;
        public static Feature Flights;
        private static bool _showingFlight;
        private static readonly List<BallFlight> _outFlights = new List<BallFlight>();
        private static readonly List<BallFlight> _dueFlights = new List<BallFlight>();
        private static int _flightsShown;

        private static void FlightsInit() => Flights = new Feature("Ball flights", Plugin.SyncBalls.Value);

        private static void FlightsReset() { _outFlights.Clear(); _dueFlights.Clear(); }

        private static void FlightHooks()
        {
            var t = R.T(FlightSystemT);
            R.Patch(t, "LaunchToCamera", 4, typeof(Hooks), null, nameof(Hooks.FlightToCameraPostfix));
            R.Patch(t, "LaunchToTarget", 7, typeof(Hooks), null, nameof(Hooks.FlightToTargetPostfix));
            R.Patch(t, "LaunchIntake", 7, typeof(Hooks), null, nameof(Hooks.FlightIntakePostfix));
            // wrong parameter counts, so these two never hooked
            // R.Patch(t, "LaunchArcFromView", 9, typeof(Hooks), null, nameof(Hooks.FlightFromViewPostfix));
            R.Patch(t, "LaunchArcFromView", 10, typeof(Hooks), null, nameof(Hooks.FlightFromViewPostfix));
            R.Patch(t, "LaunchArcFrom", 7, typeof(Hooks), null, nameof(Hooks.FlightArcPostfix));
            // R.Patch(t, "LaunchDrop", 7, typeof(Hooks), null, nameof(Hooks.FlightDropPostfix));
            R.Patch(t, "LaunchDrop", 8, typeof(Hooks), null, nameof(Hooks.FlightDropPostfix));
        }

        // _applying: the launch is the result of another player's message, they already see their own
        private static void QueueFlight(in BallFlight f)
        {
            if (!_connected || _showingFlight || _applying || !Flights.Enabled || _outFlights.Count >= MaxQueuedFlights) return;
            _outFlights.Add(f);
        }

        internal static void OnFlight(byte kind, Vector3 start, Vector3 end, Color color, Vector3 scale, float duration, float a, float b, float delay) =>
            QueueFlight(new BallFlight { Kind = (FlightKind)kind, Start = start, End = end, Color = color, Scale = scale, Duration = duration, A = a, B = b, Delay = delay });

        private static void FlushFlights()
        {
            for (int start = 0; start < _outFlights.Count; start += FlightBatch)
            {
                int n = Math.Min(FlightBatch, _outFlights.Count - start);
                var w = Protocol.W.Begin(Msg.BallFlights);
                w.U8((byte)n);
                for (int i = 0; i < n; i++)
                {
                    var f = _outFlights[start + i];
                    w.U8((byte)f.Kind);
                    w.F32(f.Start.x); w.F32(f.Start.y); w.F32(f.Start.z);
                    w.F32(f.End.x); w.F32(f.End.y); w.F32(f.End.z);
                    w.F32(f.Color.r); w.F32(f.Color.g); w.F32(f.Color.b); w.F32(f.Color.a);
                    w.F32(f.Scale.x); w.F32(f.Scale.y); w.F32(f.Scale.z);
                    w.F32(f.Duration); w.F32(f.A); w.F32(f.B); w.F32(f.Delay);
                }
                w.SendAll(SteamNet.SendUnreliable);
            }
            _outFlights.Clear();
        }

        private static void OnFlightMessage(byte[] buf, int len)
        {
            if (!Flights.Enabled) return;
            var r = new Reader(buf, len, Protocol.HeaderSize);
            int n = r.U8();
            float now = Time.realtimeSinceStartup;
            for (int i = 0; i < n; i++)
            {
                var f = new BallFlight
                {
                    Kind = (FlightKind)r.U8(),
                    Start = new Vector3(r.F32(), r.F32(), r.F32()),
                    End = new Vector3(r.F32(), r.F32(), r.F32()),
                    Color = new Color(r.F32(), r.F32(), r.F32(), r.F32()),
                    Scale = new Vector3(r.F32(), r.F32(), r.F32()),
                    Duration = Mathf.Clamp(r.F32(), 0.02f, 5f), A = r.F32(), B = r.F32(),
                    From = Net.Sender,
                };
                f.DueAt = now + Mathf.Clamp(r.F32(), 0f, 5f);
                if (_dueFlights.Count < MaxQueuedFlights) _dueFlights.Add(f);
            }
        }

        private static void FlightTick(float now)
        {
            FlushFlights();
            if (_dueFlights.Count == 0) return;
            if (!Alive(_ballService)) { _dueFlights.Clear(); return; }
            var system = R.Get(_ballService, "_flightSystem");
            if (system == null) { _dueFlights.Clear(); return; }
            _showingFlight = true;
            try
            {
                for (int i = _dueFlights.Count - 1; i >= 0; i--)
                {
                    var f = _dueFlights[i];
                    if (now < f.DueAt) continue;
                    _dueFlights.RemoveAt(i);
                    ShowFlight(system, f);
                    if (_flightsShown++ == 0) Plugin.Log.LogInfo("[Balls] showing other players' ball flights");
                }
            }
            finally { _showingFlight = false; }
        }

        private static void ShowFlight(object system, in BallFlight f)
        {
            // their camera is their avatar's head
            var head = Net.HeadOf(f.From);
            Vector3 hand = (head ?? (f.Kind == FlightKind.ArcFromView ? f.End : f.Start)) + new Vector3(0f, -0.45f, 0f);
            switch (f.Kind)
            {
                case FlightKind.ToCamera:
                    R.Call(system, "LaunchIntake", f.Start, hand, f.Color, f.Scale, f.Duration, 1f, 0.6f);
                    break;
                case FlightKind.ToTarget:
                    R.Call(system, "LaunchIntake", f.Start, f.End, f.Color, f.Scale, f.Duration, 1f, 0.6f);
                    break;
                case FlightKind.Intake:
                    R.Call(system, "LaunchIntake", f.Start, f.End, f.Color, f.Scale, f.Duration, f.A, f.B);
                    break;
                case FlightKind.ArcFromView:
                    R.Call(system, "LaunchArcFrom", hand, f.End, f.Color, f.Scale, f.Duration, 0.6f, null);
                    break;
                case FlightKind.ArcFrom:
                    R.Call(system, "LaunchArcFrom", f.Start, f.End, f.Color, f.Scale, f.Duration, f.A, null);
                    break;
                case FlightKind.Drop:
                    // R.Call(system, "LaunchDrop", f.Start, f.End, f.Color, f.Scale, f.Duration, f.A, null);
                    R.Call(system, "LaunchDrop", f.Start, f.End, f.Color, f.Scale, f.Duration, f.A, null, f.B);
                    break;
            }
        }
    }
}
