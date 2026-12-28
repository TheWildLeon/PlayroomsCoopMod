using System;

namespace PlayroomsCoop
{
    // cleans up saves from when upgrades went to level 8
    internal static class OldExtraLevels
    {
        private const string SkillServiceT = "TwoPixels.Services.Skill.SkillService";
        private const string StatisticServiceT = "TwoPixels.Services.Statistic.StatisticService";
        private const string OldStatPrefix = "coop_extra_level_";
        private const int NormalMax = 5;
        private const float CheckEvery = 3.85f;

        // the upgrades that used to go past 5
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

        public static readonly Feature Feature = new Feature("Old extra levels", true);
        private static float _nextCheck;
        private static object _skills, _stats;

        public static void Tick(float now)
        {
            if (now < _nextCheck) return;
            _nextCheck = now + CheckEvery;

            Feature.Try(CheckLevels, "old extra levels");
        }

        private static object Find(object known, string type)
        {
            if (World.Alive(known)) return known;
            foreach (var found in R.FindAll(R.T(type))) return found;
            return null;
        }

        private static int Read(object numbers, string key)
        {
            bool isThere = Convert.ToBoolean(R.Call(numbers, "ContainsKey", key));
            if (!isThere) return 0;
            return Convert.ToInt32(R.Call(numbers, "get_Item", key));
        }

        private static void CheckLevels()
        {
            if (!World.InGameWorld()) return;

            _skills = Find(_skills, SkillServiceT);
            _stats = Find(_stats, StatisticServiceT);
            if (_skills == null || _stats == null) return;
            if (!R.Get<bool>(_skills, "IsInitialized")) return;

            var save = R.Get(_skills, "SaveData");
            var levels = R.Get(save, "SkillLevels");
            var upgrades = R.Get(_skills, "Skills");
            var statistics = R.Get(_stats, "Statistics");
            if (levels == null || upgrades == null || statistics == null) return;

            bool inEvent = World.InEventRun();
            bool changed = false;

            foreach (var id in Ids)
            {
                bool isThere = Convert.ToBoolean(R.Call(upgrades, "ContainsKey", id));
                if (!isThere) continue;

                var upgrade = R.Call(upgrades, "get_Item", id);
                int gameMax = R.Count(R.Get(upgrade, "Levels"));
                if (gameMax == 0) continue;

                if (inEvent) changed |= GiveBackEventLevels(levels, statistics, id, gameMax);
                else changed |= LowerToGameMax(levels, id, gameMax);
            }

            if (changed) RebuildEffects(levels, upgrades);
        }

        // a level the game doesnt have cant stay in the save
        private static bool LowerToGameMax(object levels, string id, int gameMax)
        {
            int level = Read(levels, id);
            if (level <= gameMax) return false;

            SetLevel(levels, id, gameMax);
            return true;
        }

        // 1.3.5 and older cut the events own levels down to 5, give those back once
        private static bool GiveBackEventLevels(object levels, object statistics, string id, int gameMax)
        {
            if (gameMax <= NormalMax) return false;

            string oldStat = OldStatPrefix + id;
            int stored = Read(statistics, oldStat);
            int level = Read(levels, id);
            if (stored <= 0 || level < NormalMax) return false;

            int realLevel = Math.Min(gameMax, NormalMax + stored);
            bool lostSome = realLevel > level;
            if (lostSome) SetLevel(levels, id, realLevel);

            R.Call(_stats, "SetStatistic", oldStat, 0);
            return lostSome;
        }

        private static void SetLevel(object levels, string id, int level)
        {
            R.Call(levels, "set_Item", id, level);
            Upgrades.OnLevelRestored(id, level);
            Plugin.Log.LogInfo($"[Old extra levels] {id} set to level {level}");
        }

        // same thing a save load does
        private static void RebuildEffects(object levels, object upgrades)
        {
            foreach (var (id, upgrade) in R.Pairs(upgrades))
            {
                if (Read(levels, id.ToString()) <= 0) continue;
                R.Call(_skills, "RemoveSkillTemplates", upgrade);
            }

            R.Call(_skills, "ReplayUnlockedSkills");
        }
    }
}
