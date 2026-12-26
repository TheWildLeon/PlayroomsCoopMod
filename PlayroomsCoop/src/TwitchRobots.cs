using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    internal static partial class Shared
    {
        private const string TwitchEffectsT = "TwoPixels.BackroomCleaner.Twitch.TwitchEffects";

        // robots from twitch chat, made while playing, so every game has to make its own copy
        private struct TwitchRobot
        {
            public string Name;
            public Vector3 At;
            public Quaternion Turned;
            public float Lifetime;
            public bool LifetimeInDays;
        }

        private static bool IsFromTwitch(Kind kind, object thing)
        {
            return kind == Kind.Robot && R.Get<bool>(thing, "_guest");
        }

        // one just showed up on this game
        internal static void TwitchRobotMade(object robot)
        {
            if (!_connected || !World.Alive(robot)) return;

            Feature.Try(() =>
            {
                Scan(Time.realtimeSinceStartup);

                var o = RobotOf(robot);
                if (o == null || !o.Mine) return;

                var w = TwitchRobotMessage(o);
                w.SendAll(SteamNet.SendReliable);
                Plugin.Log.LogInfo($"[Twitch] robot {o.Index} is here, telling the others");
            }, "share twitch robot");
        }

        private static Writer TwitchRobotMessage(Obj o)
        {
            var w = Begin(Msg.TwitchRobot, o);
            w.Str(R.Get<string>(o.Ref, "_guestName") ?? "");
            WritePose(w, ((Component)o.Ref).transform);
            w.F32(R.Get<float>(o.Ref, "_guestLifetime"));
            w.U8(R.Get<bool>(o.Ref, "_guestLifetimeInDays") ? (byte)1 : (byte)0);
            return w;
        }

        // someone moves a robot we don't have, ask them what it is
        private const float AskRobotEvery = 1.585f;
        private static readonly Dictionary<int, float> _robotAskedAt = new Dictionary<int, float>();

        private static bool AskedAboutRobot((Kind, int) key, float now)
        {
            if (key.Item1 != Kind.Robot) return false;
            return _robotAskedAt.TryGetValue(key.Item2, out float askedAt) && now - askedAt < AskRobotEvery;
        }

        private static void AskAboutRobot((Kind, int) key, float now)
        {
            if (key.Item1 != Kind.Robot) return;
            _robotAskedAt[key.Item2] = now;

            var w = Protocol.W.Begin(Msg.TwitchRobotAsk);
            w.U8((byte)key.Item1);
            w.I32(key.Item2);
            Net.SendTo(Net.Sender, w, SteamNet.SendReliable);
        }

        private static void AnswerAboutRobot(Obj o)
        {
            if (!o.Mine || !o.FromTwitch) return;
            Net.SendTo(Net.Sender, TwitchRobotMessage(o), SteamNet.SendReliable);
        }

        // making the copy
        private static void OnTwitchRobot((Kind, int) key, ref Reader r)
        {
            var info = new TwitchRobot();
            info.Name = r.Str();
            info.At = new Vector3(r.F32(), r.F32(), r.F32());
            info.Turned = Quaternion.Euler(r.F32(), r.F32(), r.F32());
            info.Lifetime = r.F32();
            info.LifetimeInDays = r.U8() == 1;

            Feature.Try(() => CopyTwitchRobot(key, info), "copy twitch robot");
        }

        private static void CopyTwitchRobot((Kind, int) key, TwitchRobot info)
        {
            if (_objs.TryGetValue(key, out var old) && World.Alive(old.Ref))
            {
                if (!old.FromTwitch || old.Mine) return;
                UnityEngine.Object.Destroy(((Component)old.Ref).gameObject);
            }
            _objs.Remove(key);

            var prefab = R.CallStatic(R.T(TwitchEffectsT), "FindRobotPrefab") as Component;
            if (prefab == null)
            {
                Plugin.Log.LogWarning($"[Twitch] no robot to copy here, robot {key.Item2} won't show");
                return;
            }

            var body = World.AsGameObjectFrom(R.CallStatic(typeof(UnityEngine.Object), "Instantiate", prefab.gameObject));
            if (body == null) return;
            body.name = "PlayroomsCoop_TwitchRobot";
            body.transform.position = info.At;
            body.transform.rotation = info.Turned;

            var robot = CoopBehaviour.GenericCall(body, "GetComponent", R.T(RobotT));
            if (robot == null) return;
            R.Call(robot, "ConfigureGuest", info.Name, key.Item2, info.At, info.Turned, info.Lifetime, info.LifetimeInDays);

            float now = Time.realtimeSinceStartup;
            _objs[key] = new Obj { Kind = Kind.Robot, Index = key.Item2, Ref = robot, Owner = Net.Sender, OwnerSince = now, FromTwitch = true };
            Plugin.Log.LogInfo($"[Twitch] robot {key.Item2} from {Net.NameOf(Net.Sender)}'s game is here too");
        }

        // switching the script off before its first frame would leave it half set up
        private static bool StillSettingUp(Obj o)
        {
            return o.FromTwitch && !o.Frozen && R.Get(o.Ref, "_path") == null;
        }

        // whoever runs it stopped talking about it, so it left
        private const float RobotLeftAfter = 5.45f;
        private static readonly List<Obj> _robotsLeaving = new List<Obj>();

        private static void NoticeRobotLeft(Obj o, float now)
        {
            if (!o.FromTwitch || o.Mine) return;
            float lastNews = Math.Max(o.LastState, o.OwnerSince);
            if (now - lastNews > RobotLeftAfter) _robotsLeaving.Add(o);
        }

        private static void RemoveRobotsThatLeft()
        {
            foreach (var o in _robotsLeaving)
            {
                RemoveTwitchCopy(o);
                Plugin.Log.LogInfo($"[Twitch] robot {o.Index} left");
            }
            _robotsLeaving.Clear();
        }

        private static void RemoveTwitchCopy(Obj o)
        {
            _objs.Remove((o.Kind, o.Index));
            if (World.Alive(o.Ref)) UnityEngine.Object.Destroy(((Component)o.Ref).gameObject);
        }

        private static void RemoveTwitchCopies()
        {
            _robotAskedAt.Clear();
            _robotsLeaving.Clear();
            if (_isHost) return;

            foreach (var o in new List<Obj>(_objs.Values))
            {
                if (o.FromTwitch && !o.Mine) RemoveTwitchCopy(o);
            }
        }
    }
}
