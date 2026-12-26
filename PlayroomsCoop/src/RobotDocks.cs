using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    internal static partial class Shared
    {
        private const string DockListT = "TwoPixels.Ball.RobotDockRegistry";

        // what a robot can be doing, same numbers as the game
        private const int Unbought = 0, Docked = 1, Driving = 2, Returning = 3, Blocked = 4, Falling = 5, Carrying = 6;
        private const int Waiting = 7, Parking = 8, Leaving = 9, Queued = 10, Scripted = 11;

        // how a robot holds a charging station
        private enum Hold : byte { Nothing = 0, Reserved = 1, OnIt = 2, InLine = 3, IdleInLine = 4 }

        // what the others need to know about a robot
        private struct RobotNews
        {
            public bool Known;
            public int Doing;
            public int StationIndex;
            public Hold Hold;
            public bool ChargeToFull;
        }

        private const int NewsSize = 7;
        private const int NoStation = -1;

        private static int Doing(object robot) => Convert.ToInt32(R.Get(robot, "_state"));

        private static object DockOf(object station)
        {
            if (!World.Alive(station)) return null;
            return R.CallStatic(R.T(DockListT), "Find", station);
        }

        private static Hold HoldOf(object robot, object station)
        {
            var dock = DockOf(station);
            if (dock == null) return Hold.Nothing;

            if (R.Same(R.Get(dock, "Occupant"), robot)) return Hold.OnIt;
            if (R.Same(R.Get(dock, "Reservation"), robot)) return Hold.Reserved;
            if (Doing(robot) != Queued) return Hold.Nothing;

            bool idle = R.Get<bool>(robot, "_queueIdle");
            return idle ? Hold.IdleInLine : Hold.InLine;
        }

        // sending it
        private static RobotNews NewsOf(Obj o)
        {
            var news = new RobotNews { StationIndex = NoStation };
            if (o.Kind != Kind.Robot) return news;

            news.Known = true;
            news.Doing = Doing(o.Ref);
            news.ChargeToFull = R.Get<bool>(o.Ref, "_chargeToFull");

            var station = R.Get(o.Ref, "_dock");
            if (!World.Alive(station)) return news;

            int index = Convert.ToInt32(R.Get(station, "stationIndex"));
            if (!R.Same(StationNumber(index), station)) return news;

            news.StationIndex = index;
            news.Hold = HoldOf(o.Ref, station);
            return news;
        }

        private static bool SameNews(RobotNews one, RobotNews other)
        {
            if (one.Known != other.Known || one.Doing != other.Doing) return false;
            if (one.ChargeToFull != other.ChargeToFull) return false;
            return one.StationIndex == other.StationIndex && one.Hold == other.Hold;
        }

        private static void WriteNews(Writer w, RobotNews news)
        {
            if (!news.Known) return;
            w.U8((byte)news.Doing);
            w.I32(news.StationIndex);
            w.U8((byte)news.Hold);
            w.U8(news.ChargeToFull ? (byte)1 : (byte)0);
        }

        private static RobotNews ReadNews(Obj o, ref Reader r)
        {
            var news = new RobotNews { StationIndex = NoStation };
            if (o.Kind != Kind.Robot || r.Remaining < NewsSize) return news;

            news.Known = true;
            news.Doing = r.U8();
            news.StationIndex = r.I32();
            news.Hold = (Hold)r.U8();
            news.ChargeToFull = r.U8() == 1;
            return news;
        }

        private static object StationNumber(int index)
        {
            if (!_objs.TryGetValue((Kind.Station, index), out var o)) return null;
            return World.Alive(o.Ref) ? o.Ref : null;
        }

        // copying it onto a robot another player runs
        private static void TakeNews(Obj o, RobotNews news)
        {
            if (!news.Known || news.Doing == Unbought || news.Doing == Scripted) return;

            var robot = o.Ref;
            int doingHere = Doing(robot);
            if (Carried(o) || doingHere == Unbought || doingHere == Scripted) return;

            R.Set(robot, "_chargeToFull", news.ChargeToFull);

            var station = StationNumber(news.StationIndex);
            var stationHere = R.Get(robot, "_dock");
            bool sameStation = station == null ? !World.Alive(stationHere) : R.Same(stationHere, station);
            Hold wanted = station == null ? Hold.Nothing : news.Hold;
            Hold holdHere = HoldOf(robot, stationHere);
            if (sameStation && holdHere == wanted && doingHere == news.Doing) return;

            bool justArrived = sameStation && holdHere == Hold.Reserved && wanted == Hold.OnIt;
            bool changedHold = !sameStation || holdHere != wanted;
            if (changedHold && holdHere != Hold.Nothing && !justArrived) LetGoOfStations(robot);

            R.Set(robot, "_dock", station);
            R.Set(robot, "_queueIdle", wanted == Hold.IdleInLine);
            if (doingHere != news.Doing) R.Call(robot, "SetState", news.Doing);
            if (!changedHold) return;

            if (wanted == Hold.OnIt || wanted == Hold.Reserved) TakeStation(o, station, wanted);
            if (wanted == Hold.InLine) R.CallStatic(R.T(DockListT), "Enqueue", station, robot, false, false);
            if (wanted == Hold.IdleInLine) R.CallStatic(R.T(DockListT), "Enqueue", station, robot, true, false);
        }

        private static void LetGoOfStations(object robot) => R.CallStatic(R.T(DockListT), "Release", robot);

        private static void TakeStation(Obj o, object station, Hold wanted)
        {
            var dock = DockOf(station);
            if (dock == null) return;

            var inTheWay = new List<object>();
            var holders = new[] { R.Get(dock, "Occupant"), R.Get(dock, "Reservation") };
            foreach (var holder in holders)
                if (World.Alive(holder) && !R.Same(holder, o.Ref)) inTheWay.Add(holder);

            foreach (var other in inTheWay)
            {
                if (GoesFirst(o.Ref, wanted, other, HoldOf(other, station), station)) continue;
                if (HoldOf(o.Ref, station) != Hold.Nothing) LetGoOfStations(o.Ref);
                return;
            }

            if (inTheWay.Count > 0)
            {
                R.Set(dock, "Occupant", null);
                R.Set(dock, "Reservation", null);
            }
            R.CallStatic(R.T(DockListT), wanted == Hold.OnIt ? "TryOccupy" : "TryReserve", station, o.Ref);

            foreach (var other in inTheWay) MoveAside(other, station, o);
        }

        // two robots want the same station, every game has to pick the same one
        private const float ClearlyCloser = 0.565f;

        private static int Claim(object robot, Hold hold)
        {
            if (hold != Hold.OnIt) return 1;
            return Doing(robot) == Docked ? 3 : 2;
        }

        private static bool GoesFirst(object robot, Hold hold, object other, Hold otherHold, object station)
        {
            int claim = Claim(robot, hold);
            int otherClaim = Claim(other, otherHold);
            if (claim != otherClaim) return claim > otherClaim;

            if (hold == Hold.Reserved)
            {
                bool needsIt = R.Get<bool>(robot, "NeedsDock");
                bool otherNeedsIt = R.Get<bool>(other, "NeedsDock");
                if (needsIt != otherNeedsIt) return needsIt;

                float distance = Convert.ToSingle(R.Call(robot, "TravelDistanceTo", station));
                float otherDistance = Convert.ToSingle(R.Call(other, "TravelDistanceTo", station));
                if (distance < otherDistance - ClearlyCloser) return true;
                if (otherDistance < distance - ClearlyCloser) return false;
            }

            int number = Convert.ToInt32(R.Get(robot, "robotIndex"));
            int otherNumber = Convert.ToInt32(R.Get(other, "robotIndex"));
            return number < otherNumber;
        }

        private static void MoveAside(object robot, object station, Obj winner)
        {
            var o = RobotOf(robot);
            if (o != null && !o.Mine) return;

            int doing = Doing(robot);
            if (doing == Docked || doing == Parking) LeaveFromHere(robot, true);
            else if (doing != Leaving) R.Call(robot, "OnReservationLost", station);

            int number = Convert.ToInt32(R.Get(robot, "robotIndex"));
            int stationNumber = Convert.ToInt32(R.Get(station, "stationIndex"));
            Plugin.Log.LogInfo($"[Objects] robot {number} waits, robot {winner.Index} on {Net.NameOf(winner.Owner)}'s game has charging station {stationNumber}");
        }

        private static void LeaveFromHere(object robot, bool thenQueue)
        {
            R.Call(robot, "BeginLeaving", thenQueue);
            var position = ((Component)robot).transform.position;
            R.Set(robot, "_laneProgress", R.Call(robot, "LaneProgressOf", position));
        }

        // robot runs here now, carry on from what it was doing
        private const float AtTheStation = 1.165f;

        private static void CarryOn(Obj o)
        {
            var robot = o.Ref;
            int doing = Doing(robot);
            if (Carried(o) || doing == Unbought || doing == Scripted) return;

            var body = Body(o);
            bool inTheAir = doing == Falling || doing == Carrying;
            if (body != null) R.Set(body, "isKinematic", !inTheAir);
            if (inTheAir)
            {
                R.Call(robot, "EnterFalling");
                return;
            }

            if (doing == Returning || doing == Blocked || doing == Waiting || doing == Queued)
            {
                R.Set(robot, "_stuckAttempts", 0);
                R.Call(robot, "BeginReturn");
                return;
            }

            bool onStation = IsOnItsStation(robot);
            if (onStation && doing == Docked) return;

            if (onStation && doing == Parking)
            {
                R.Set(robot, "_laneTurned", false);
                R.Set(robot, "_laneStartTime", R.GetStatic(R.T("UnityEngine.Time"), "time"));
                return;
            }

            if (onStation && doing == Leaving)
            {
                LeaveFromHere(robot, false);
                return;
            }

            LetGoOfStations(robot);
            R.Set(robot, "_dock", null);
            R.Set(robot, "_hasPath", false);
            R.Set(robot, "_nextSeekTime", 0f);
            R.Call(robot, "SetState", Driving);
        }

        private static bool IsOnItsStation(object robot)
        {
            var station = R.Get(robot, "_dock");
            if (HoldOf(robot, station) != Hold.OnIt) return false;

            var dockPoint = (Transform)R.Get(station, "DockPoint");
            var position = ((Component)robot).transform.position;
            float distance = (float)Math.Sqrt(Dist2(position, dockPoint.position));
            return distance < AtTheStation;
        }
    }
}
