using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    // Adds levels 6 to 8 to upgrades. Not configurable: every player in a session needs the same levels.
    internal static class ExtraLevels
    {
        private const string SkillServiceT = "TwoPixels.Services.Skill.SkillService";
        private const string EffectTemplateT = "TwoPixels.Services.Skill.StatusEffectSkillTemplate";
        private const int VanillaMax = 5, Added = 3, DontUnloadUnusedAsset = 32;
        private const string StatPrefix = "coop_extra_level_", EffectPrefix = "PlayroomsCoop_";

        // Only upgrades where "more" is safe: shrinking cooldowns would pass zero, coffee and fruit kinds are fixed lists, robot_carry has fixed slots.
        private static readonly string[] Ids =
        {
            "ballvent_force", "ballvent_range", "ballvent_speed", "ballvent_throughput",
            "flashlight_battery", "flashlight_brightness", "flashlight_range",
            "multi_ball_collect", "ball_capacity", "interact_range",
            "handvac_cone", "handvac_range", "handvac_suction", "handvac_tank", "handvac_auto_upload",
            "sprint_speed", "day_duration", "light_transition_interval",
            "robot_battery", "robot_capacity", "robot_charge", "robot_speed",
            "scanner_duration", "scanner_range",
            "shovel_handle", "shovel_push", "shovel_sweep_interval", "shovel_width",
            "vacuum_capacity", "vacuum_radius", "vacuum_speed", "vacuum_auto_upload",
        };

        // the order the rooms open in
        private static readonly string[] Rooms =
        {
            "door_key_playroom_right_2", "door_key_playroom_right_1", "door_key_playroom_left_1",
            "door_key_playroom_left_2", "door_key_playroom_right_3", "door_key_playroom_left_3",
        };
        private static readonly int[] EarliestRoom = { 2, 4, 5 };

        public static readonly Feature Feature = new Feature("Extra upgrade levels", true);
        private static bool _hooked, _extended;
        private static float _next;
        private static object _skills, _stats, _status;
        private static readonly HashSet<string> _above = new HashSet<string>();
        private static readonly Dictionary<string, int> _hidden = new Dictionary<string, int>();

        public static void Hooks()
        {
            var t = R.T(SkillServiceT);
            // without these hooks the extra levels would end up in the save file
            _hooked = R.Patch(t, "OnAutoSave", 1, typeof(Hooks), nameof(PlayroomsCoop.Hooks.SkillSavePrefix), nameof(PlayroomsCoop.Hooks.SkillSavePostfix))
                   && R.Patch(t, "OnLoadGame", 1, typeof(Hooks), null, nameof(PlayroomsCoop.Hooks.SkillLoadPostfix));
            if (!_hooked) Plugin.Log.LogWarning("[Extra levels] off: the save hooks didn't install");
        }

        public static void Tick(float now)
        {
            if (!_hooked || now < _next) return;
            _next = now + 0.5f;
            Feature.Try(() =>
            {
                _skills = Find(_skills, SkillServiceT);
                _stats = Find(_stats, "TwoPixels.Services.Statistic.StatisticService");
                _status = Find(_status, "TwoPixels.Services.Status.StatusService");
                if (_skills == null || _stats == null || _status == null || !R.Get<bool>(_skills, "IsInitialized")) return;
                Extend();
                if (World.InGameWorld()) Sync();
                else _above.Clear();
            }, "extra levels");
        }

        private static object Find(object known, string type)
        {
            if (World.Alive(known)) return known;
            foreach (var o in R.FindAll(R.T(type))) return o;
            return null;
        }

        // Pure rules, checked by SelfCheck.
        internal static int Cost(int lastCost, int step) => (int)Math.Round(lastCost * Math.Pow(1.6, step) / 10.0) * 10;

        // Half of the last vanilla step per extra level, and whole numbers stay whole.
        internal static float Value(float before, float last, int step)
        {
            float add = (last - before) * 0.5f;
            if (Mathf.Abs(last - Mathf.Round(last)) < 1e-4f && Mathf.Abs(before - Mathf.Round(before)) < 1e-4f && add != 0f)
                add = Mathf.Sign(add) * Mathf.Max(1f, Mathf.Floor(Mathf.Abs(add) + 0.5f));
            return last + add * step;
        }

        internal static string Gate(string lastGate, int step) =>
            Rooms[Math.Max(Array.IndexOf(Rooms, lastGate), EarliestRoom[step - 1])];

        internal static void SelfCheck()
        {
            bool ok = Cost(490, 1) == 780 && Cost(2500, 3) == 10240
                   && Value(4f, 5f, 3) == 8f && Value(-4f, -5f, 1) == -6f && Math.Abs(Value(0.5f, 1.5f, 2) - 2.5f) < 1e-4f && Value(550f, 950f, 1) == 1150f
                   && Gate("", 1) == Rooms[2] && Gate(Rooms[5], 1) == Rooms[5] && Gate(Rooms[1], 3) == Rooms[5];
            if (!ok) throw new Exception("extra level rules are wrong");
        }

        private static void Extend()
        {
            var skills = R.Get(_skills, "Skills");
            var effects = R.Get(_status, "StatusEffects");
            int added = 0;
            foreach (var id in Ids)
            {
                if (!Convert.ToBoolean(R.Call(skills, "ContainsKey", id))) continue;
                var levels = R.Get(R.Call(skills, "get_Item", id), "Levels");
                int count = R.Count(levels);
                if (count == VanillaMax)
                {
                    if (added == 0) SelfCheck();
                    object before = R.At(levels, VanillaMax - 2), last = R.At(levels, VanillaMax - 1);
                    var fresh = new List<object>();
                    for (int step = 1; step <= Added; step++) fresh.Add(NewLevel(id, before, last, step));
                    foreach (var l in fresh) R.Call(levels, "Add", l);
                    added++;
                    count += Added;
                }
                if (count != VanillaMax + Added) continue;
                for (int i = VanillaMax; i < count; i++)
                {
                    var effect = Effect(R.At(levels, i));
                    R.Call(effects, "set_Item", R.Get<string>(effect, "EffectId"), effect);
                }
            }
            if (added > 0) Plugin.Log.LogInfo($"[Extra levels] {added} upgrades now go to level {VanillaMax + Added}");
            _extended = true;
        }

        private static object As(string type, object o) => Activator.CreateInstance(R.T(type), R.Ptr(o));

        private static object Template(object level)
        {
            var list = R.Get(level, "Templates");
            if (R.Count(list) != 1) throw new Exception("expected one effect per level");
            return As(EffectTemplateT, R.At(list, 0));
        }

        private static object Effect(object level) => R.Get(Template(level), "StatusEffect");

        private static object Copy(object asset, string name)
        {
            var copy = UnityEngine.Object.Instantiate((UnityEngine.Object)asset);
            copy.name = name;
            R.Set(copy, "hideFlags", DontUnloadUnusedAsset);
            return Activator.CreateInstance(asset.GetType(), R.Ptr(copy));
        }

        private static object NewLevel(string id, object before, object last, int step)
        {
            string name = EffectPrefix + id + "_" + (VanillaMax + step);
            var effect = Copy(Effect(last), name);
            R.Set(effect, "EffectId", name);
            var actions = R.Get(effect, "EffectActions");
            var beforeActions = R.Get(Effect(before), "EffectActions");
            if (R.Count(actions) != R.Count(beforeActions)) throw new Exception(id + " changes shape between levels");
            for (int i = 0; i < R.Count(actions); i++)
            {
                var a = R.At(actions, i);
                R.Set(a, "BaseValue", Value(R.Get<float>(R.At(beforeActions, i), "BaseValue"), R.Get<float>(a, "BaseValue"), step));
            }

            var template = Copy(Template(last), name);
            R.Set(template, "StatusEffect", effect);

            var level = Activator.CreateInstance(last.GetType());
            var templates = Activator.CreateInstance(R.Get(last, "Templates").GetType());
            R.Call(templates, "Add", template);
            var costs = Activator.CreateInstance(R.Get(last, "Costs").GetType());
            foreach (var c in R.Items(R.Get(last, "Costs")))
            {
                var cost = Activator.CreateInstance(c.GetType());
                R.Set(cost, "Currency", R.Get(c, "Currency"));
                R.Set(cost, "Amount", Cost(R.Get<int>(c, "Amount"), step));
                R.Call(costs, "Add", cost);
            }
            R.Set(level, "Templates", templates);
            R.Set(level, "Costs", costs);
            R.Set(level, "RoomGate", Gate(R.Get<string>(last, "RoomGate"), step));
            return level;
        }

        private static object SavedLevels()
        {
            var save = R.Get(_skills, "SaveData");
            return save == null ? null : R.Get(save, "SkillLevels");
        }

        private static int Read(object dict, string key) =>
            Convert.ToBoolean(R.Call(dict, "ContainsKey", key)) ? Convert.ToInt32(R.Call(dict, "get_Item", key)) : 0;

        // The save file only ever holds vanilla levels, the rest is kept in a statistic. Removing the mod just loses the extra levels.
        private static void Sync()
        {
            var levels = SavedLevels();
            var stats = R.Get(_stats, "Statistics");
            if (levels == null || stats == null) return;
            foreach (var id in Ids)
            {
                string key = StatPrefix + id;
                int level = Read(levels, id), extra = Math.Min(Added, Read(stats, key));
                if (level > VanillaMax)
                {
                    _above.Add(id);
                    if (extra != level - VanillaMax) R.Call(_stats, "SetStatistic", key, level - VanillaMax);
                }
                else if (extra > 0 && _above.Contains(id)) R.Call(_stats, "SetStatistic", key, 0);
                else if (extra > 0 && level == VanillaMax)
                {
                    var def = R.Call(R.Get(_skills, "Skills"), "get_Item", id);
                    R.Call(levels, "set_Item", id, VanillaMax + extra);
                    R.Call(_skills, "RemoveSkillTemplates", def);
                    R.Call(_skills, "ApplyLevelTemplates", def, VanillaMax + extra - 1);
                    _above.Add(id);
                    Upgrades.OnLevelRestored(id, VanillaMax + extra);
                    Plugin.Log.LogInfo($"[Extra levels] {id} back to level {VanillaMax + extra}");
                }
            }
        }

        internal static void BeforeSave()
        {
            _hidden.Clear();
            if (!_extended || !World.Alive(_skills)) return;
            var levels = SavedLevels();
            if (levels == null) return;
            foreach (var id in Ids)
            {
                int level = Read(levels, id);
                if (level <= VanillaMax) continue;
                _hidden[id] = level;
                R.Call(levels, "set_Item", id, VanillaMax);
            }
        }

        internal static void AfterSave()
        {
            if (_hidden.Count == 0) return;
            var levels = SavedLevels();
            if (levels != null) foreach (var kv in _hidden) R.Call(levels, "set_Item", kv.Key, kv.Value);
            _hidden.Clear();
        }

        // a reload puts levels back to what the save holds, that is not a refund
        internal static void OnLoaded() => _above.Clear();
    }
}
