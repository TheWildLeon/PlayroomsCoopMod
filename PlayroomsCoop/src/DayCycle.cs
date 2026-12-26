using System;
using System.Collections.Generic;
using UnityEngine;

namespace PlayroomsCoop
{
    internal static partial class World
    {
        private static object _director;
        private static IntPtr _tunedDirector;
        private static readonly Dictionary<string, object> _directorBase = new Dictionary<string, object>();
        private static float _nextDirectorCheck;

        private static readonly string[] ScareCounts = { "minScaresPerDay", "maxScaresPerDay" };
        private static readonly string[] ScareWaits = { "restPhase", "retryPause", "dayMinutesPerScare", "cooldownAfterScare" };

        private static float _tunedMult = 1f, _tunedCountMult = 1f;

        // the event already starts with twice the normal game's scares, so its counts scale half as much
        private const float EventScareCountShare = 0.5f;

        private static int _scarePlayers = 1;

        private static float ScareMultiplier()
        {
            _scarePlayers = 1;
            bool cozy = false;
            try { cozy = Convert.ToBoolean(R.GetStatic(R.T("TwoPixels.BackroomCleaner.GameMode"), "IsCozy")); } catch { }
            if (cozy) return 1f;
            int players = 1;
            foreach (var p in Net.Peers.Values) if (p.InWorld) players++;
            _scarePlayers = players;
            float step = Mathf.Clamp(Plugin.AmbientScareMultiplier.Value, 1f, 2f) - 1f;
            return Mathf.Clamp(1f + step * (players - 1), 1f, 4f);
        }

        private static readonly Dictionary<string, double> _directorWritten = new Dictionary<string, double>();

        private static float ScareCountMultiplier(float mult)
        {
            if (mult <= 1.01f || !InEventRun()) return mult;
            return mult * EventScareCountShare;
        }

        // counts and waits used the same multiplier, too many scares in the event run
        // private static void TuneDirector(float now)
        // {
        //     if (now < _nextDirectorCheck) return;
        //     _nextDirectorCheck = now + 5f;
        //     float mult = ScareMultiplier();
        //     ReopenOneTimeScares(now, mult);
        //     if (!Alive(_director))
        //     {
        //         _director = null;
        //         foreach (var d in R.FindAll(R.T("TwoPixels.EasterEgg.HorrorDirector"))) { _director = d; break; }
        //     }
        //     if (_director == null) return;
        //     bool fresh = R.Ptr(_director) != _tunedDirector;
        //     if (fresh) { _directorBase.Clear(); _directorWritten.Clear(); _tunedMult = 1f; }
        //     bool changed = fresh || Math.Abs(mult - _tunedMult) > 0.01f;
        //     foreach (var n in ScareCounts)
        //     {
        //         if (!R.Has(_director, n)) continue;
        //         double cur = R.Get<int>(_director, n);
        //         if (!_directorWritten.TryGetValue(n, out double w) || Math.Abs(cur - w) > 0.001) { _directorBase[n] = cur / _tunedMult; changed = true; }
        //     }
        // }
        private static void TuneDirector(float now)
        {
            if (now < _nextDirectorCheck) return;
            _nextDirectorCheck = now + 5f;
            float mult = ScareMultiplier();
            float countMult = ScareCountMultiplier(mult);
            ReopenOneTimeScares(now, mult);
            if (!Alive(_director))
            {
                _director = null;
                foreach (var d in R.FindAll(R.T("TwoPixels.EasterEgg.HorrorDirector"))) { _director = d; break; }
            }
            if (_director == null) return;
            bool fresh = R.Ptr(_director) != _tunedDirector;
            if (fresh) { _directorBase.Clear(); _directorWritten.Clear(); _tunedMult = 1f; _tunedCountMult = 1f; }
            bool changed = fresh || Math.Abs(mult - _tunedMult) > 0.01f || Math.Abs(countMult - _tunedCountMult) > 0.01f;
            foreach (var n in ScareCounts)
            {
                if (!R.Has(_director, n)) continue;
                double cur = R.Get<int>(_director, n);
                if (!_directorWritten.TryGetValue(n, out double w) || Math.Abs(cur - w) > 0.001) { _directorBase[n] = cur / _tunedCountMult; changed = true; }
            }
            foreach (var n in ScareWaits)
            {
                if (!R.Has(_director, n)) continue;
                double cur = R.Get<float>(_director, n);
                if (!_directorWritten.TryGetValue(n, out double w) || Math.Abs(cur - w) > 0.001) { _directorBase[n] = cur * _tunedMult; changed = true; }
            }
            if (!changed) return;
            _tunedDirector = R.Ptr(_director);
            _tunedMult = mult;
            _tunedCountMult = countMult;
            var parts = new List<string>();
            foreach (var n in ScareCounts)
            {
                if (!_directorBase.TryGetValue(n, out var b0)) continue;
                double bv = Convert.ToDouble(b0);
                int nv = (int)Math.Round(bv * countMult); R.Set(_director, n, nv); _directorWritten[n] = nv;
                parts.Add($"{n} {bv:0.#} -> {nv}");
            }
            foreach (var n in ScareWaits)
            {
                if (!_directorBase.TryGetValue(n, out var b0)) continue;
                double bv = Convert.ToDouble(b0);
                float nv = (float)(bv / mult); R.Set(_director, n, nv); _directorWritten[n] = nv;
                parts.Add($"{n} {bv:0.#} -> {nv:0.#}");
            }
            string countNote = Math.Abs(countMult - mult) > 0.01f ? $", counts x{countMult:F2} in the event run" : "";
            Plugin.Log.LogInfo($"[Scares] daytime scares x{mult:F1} ({_scarePlayers} in the world{countNote}): " + string.Join(", ", parts));
        }

        // one time scares come back in co-op, the multiplier burns through them too fast
        private const int ScareComebackDays = 4;
        private const float CueCheckEvery = 7.3f;
        private const string CueTypeName = "TwoPixels.EasterEgg.HorrorCue";
        private const string CutsceneTypeName = "TwoPixels.EasterEgg.HorrorCutsceneAction";

        private static readonly Dictionary<IntPtr, ReopenedScare> _reopenedScares = new Dictionary<IntPtr, ReopenedScare>();
        private static float _nextCueCheck;
        private static bool _cutsceneTypeMissingLogged;

        private class ReopenedScare
        {
            public object Cue;
            public int OldCooldownDays;
        }

        private static void ReopenOneTimeScares(float now, float mult)
        {
            if (now < _nextCueCheck) return;
            _nextCueCheck = now + CueCheckEvery;

            bool wanted = Plugin.RepeatScaresInCoop.Value && mult > 1.01f;
            if (!wanted)
            {
                PutScaresBack();
                return;
            }

            var cueType = R.T(CueTypeName);
            if (cueType == null) return;

            int reopened = 0;
            foreach (var cue in R.FindAll(cueType))
            {
                IntPtr key = R.Ptr(cue);
                if (_reopenedScares.ContainsKey(key)) continue;
                if (R.Get<bool>(cue, "repeatable")) continue;
                if (PlaysCutscene(cue)) continue;

                var saved = new ReopenedScare();
                saved.Cue = cue;
                saved.OldCooldownDays = R.Get<int>(cue, "repeatCooldownDays");
                _reopenedScares[key] = saved;

                R.Set(cue, "repeatable", true);
                R.Set(cue, "repeatCooldownDays", ScareComebackDays);
                reopened++;
            }

            RefreshReopenedScares();

            if (reopened > 0) Plugin.Log.LogInfo($"[Scares] {reopened} one time scares can come back every {ScareComebackDays} days while in co-op");
        }

        private static void RefreshReopenedScares()
        {
            foreach (var saved in _reopenedScares.Values)
            {
                if (!Alive(saved.Cue)) continue;
                R.Call(saved.Cue, "RefreshFiredState");
            }
        }

        private static bool PlaysCutscene(object cue)
        {
            var cutsceneType = R.T(CutsceneTypeName);
            if (cutsceneType == null)
            {
                if (!_cutsceneTypeMissingLogged) Plugin.Log.LogWarning("[Scares] cutscene scare type not found, leaving one time scares alone");
                _cutsceneTypeMissingLogged = true;
                return true;
            }

            var actions = R.Get(cue, "actions");
            if (actions == null) return false;

            foreach (var action in R.Items(actions))
            {
                if (action == null) continue;
                if (cutsceneType.IsInstanceOfType(action)) return true;

                var castMethod = action.GetType().GetMethod("TryCast");
                if (castMethod == null) continue;
                var asCutscene = castMethod.MakeGenericMethod(cutsceneType).Invoke(action, null);
                if (asCutscene != null) return true;
            }
            return false;
        }

        private static void PutScaresBack()
        {
            if (_reopenedScares.Count == 0) return;

            int putBack = 0;
            foreach (var saved in _reopenedScares.Values)
            {
                if (!Alive(saved.Cue)) continue;
                R.Set(saved.Cue, "repeatable", false);
                R.Set(saved.Cue, "repeatCooldownDays", saved.OldCooldownDays);
                R.Call(saved.Cue, "RefreshFiredState");
                putBack++;
            }

            _reopenedScares.Clear();
            Plugin.Log.LogInfo($"[Scares] one time scares are one time again ({putBack})");
        }

        private static void RestoreDirector()
        {
            PutScaresBack();
            if (_tunedDirector == IntPtr.Zero) return;
            if (Alive(_director) && R.Ptr(_director) == _tunedDirector)
                foreach (var kv in _directorBase)
                {
                    double bv = Convert.ToDouble(kv.Value);
                    if (Array.IndexOf(ScareCounts, kv.Key) >= 0) R.Set(_director, kv.Key, (int)Math.Round(bv));
                    else R.Set(_director, kv.Key, (float)bv);
                }
            _tunedDirector = IntPtr.Zero; _tunedMult = 1f; _tunedCountMult = 1f;
            _directorBase.Clear(); _directorWritten.Clear();
        }

        private static void ClientCaught()
        {
            var enemy = FindEnemy(Time.realtimeSinceStartup);
            if (enemy == null) return;
            var go = ((Component)enemy).gameObject;
            if (!go.activeSelf) go.SetActive(true);
            Plugin.Log.LogInfo("Caught by the entity (host's)");
            var es = EnemyService();
            if (es != null && Respawn.Enabled) { try { R.Call(es, "OnPlayerCaught", enemy); return; } catch (Exception e) { Plugin.Log.LogWarning("[Respawn] client catch: " + e.Message); } }
            R.Call(enemy, "PlayJumpscare", new object[] { null });
        }

        private const string DoorT = "TwoPixels.Interactables.DoorInteractable";
        private static readonly Dictionary<string, object> _doors = new Dictionary<string, object>();
        private static readonly Dictionary<string, bool> _doorLast = new Dictionary<string, bool>();
        private static readonly Dictionary<string, float> _doorIgnoreUntil = new Dictionary<string, float>();
        private static float _nextDoorPoll, _lastDoorScan = -99f;

        private static string DoorKey(object door)
        {
            var c = (Component)door;
            var p = c.transform.position;
            string lead = "";
            try { lead = R.Get<string>(door, "leadsToRoomId") ?? ""; } catch { }
            return $"{lead}|{c.gameObject.name}|{(int)Math.Round(p.x * 2)}|{(int)Math.Round(p.y * 2)}|{(int)Math.Round(p.z * 2)}";
        }

        private static void ScanDoors(float now)
        {
            _lastDoorScan = now;
            _doors.Clear();
            foreach (var d in R.FindAll(R.T(DoorT))) _doors[DoorKey(d)] = d;
            ScanPortals();
            ScanLockers();
            ScanHotel();
        }

        private static void PollDoors(float now)
        {
            if (now - _lastDoorScan > 5f) ScanDoors(now);
            DoorWaitTick(now);
            KeptPairsTick();
            PollLockers(now);
            PollHotel(now);
            foreach (var kv in _doors)
            {
                if (!Alive(kv.Value)) continue;
                bool open = Convert.ToBoolean(R.Get(kv.Value, "IsOpen"));
                bool known = _doorLast.TryGetValue(kv.Key, out bool last);
                _doorLast[kv.Key] = open;
                if (!known || open == last) continue;
                if (_doorIgnoreUntil.TryGetValue(kv.Key, out float until) && now < until) continue;
                var w = Protocol.W.Begin(Msg.DoorState); w.Str(kv.Key); w.U8(open ? (byte)1 : (byte)0);
                w.SendAll(SteamNet.SendReliable);
            }
        }

        private static void ApplyDoor(string key, bool open)
        {
            float now = Time.realtimeSinceStartup;
            if (key.StartsWith(LockerPrefix, StringComparison.Ordinal)) { ApplyLocker(key, open, now); return; }
            if (key.StartsWith(HotelPrefix, StringComparison.Ordinal)) { ApplyHotel(key, open, now); return; }
            if (!_doors.TryGetValue(key, out var door) || !Alive(door))
            {
                ScanDoors(now);
                if (!_doors.TryGetValue(key, out door)) return;
            }
            _doorCloseWait.Remove(key);
            bool cur = Convert.ToBoolean(R.Get(door, "IsOpen"));
            if (cur == open) return;
            if (!open && PlayerInDoorway(door)) { _doorCloseWait[key] = now; return; }
            _doorIgnoreUntil[key] = now + 1.5f;
            if (_coupledDoor.TryGetValue(key, out var coupled)) _doorIgnoreUntil[coupled] = now + 1.5f;
            if (open) R.Call(door, "OpenForNavigation");
            else R.Call(door, "RequestClose");
        }

        private static bool _hubCascade;
        internal static void OnHubDoorChange(bool start) => _hubCascade = start;

        internal static bool OnDoorRequestClose()
        {
            if (!_hubCascade || !_connected || !Plugin.KeepDoorsOpen.Value) return true;
            return false;
        }

        private static readonly Dictionary<string, float> _doorCloseWait = new Dictionary<string, float>();

        private static bool PlayerInDoorway(object door)
        {
            var body = PlayerBody();
            if (body == null) return false;
            var d = ((Component)door).transform.position; var p = body.position;
            return HDist(d, p) < 1.8f && Math.Abs(d.y - p.y) < 2.5f;
        }

        private static void DoorWaitTick(float now)
        {
            if (_doorCloseWait.Count == 0) return;
            foreach (var key in new List<string>(_doorCloseWait.Keys))
            {
                if (now - _doorCloseWait[key] > 20f || !_doors.TryGetValue(key, out var door) || !Alive(door)) { _doorCloseWait.Remove(key); continue; }
                if (PlayerInDoorway(door)) continue;
                _doorCloseWait.Remove(key);
                _doorIgnoreUntil[key] = now + 1.5f;
                if (Convert.ToBoolean(R.Get(door, "IsOpen"))) R.Call(door, "RequestClose");
            }
        }

        private static int _dayLastPhase = -1, _dayLastDay = -1;
        private static float _nextDayPoll, _dayIgnoreUntil;

        private static void PollDay(float now)
        {
            var dts = FindDayTime(now);
            if (dts == null) return;
            int phase = Convert.ToInt32(R.Get(dts, "_phase"));
            int day = Convert.ToInt32(R.Get(dts, "CurrentDay"));
            if (_dayLastPhase < 0) { _dayLastPhase = phase; _dayLastDay = day; return; }
            if (phase == _dayLastPhase && day == _dayLastDay) return;
            if (day != _dayLastDay) RespawnNewDay();
            bool nightEnded = _dayLastPhase == NightPhase && phase != NightPhase;
            bool dayWentUp = day > _dayLastDay;
            if (nightEnded || dayWentUp) Clock.Try(() => OpenCoffee(day), "open coffee");
            _dayLastPhase = phase; _dayLastDay = day;
            if (now < _dayIgnoreUntil) return;
            var w = Protocol.W.Begin(Msg.DayState); w.I32(phase); w.I32(day);
            w.SendAll(SteamNet.SendReliable);
            Plugin.Log.LogInfo($"Day cycle moved on here: day {day}, phase {phase}");
        }

        private static int _pendPhase = -1, _pendDay = -1;
        private static float _pendSince, _pendCloseAt = -1f;
        private static bool _pendClosedEndsNight;
        private const string BedT = "TwoPixels.Interactables.BedInteractable";

        private static object Terminal(out object bed)
        {
            bed = null;
            object best = null, bestBed = null; float bestD = float.MaxValue;
            var me = PlayerBody();
            foreach (var b in R.FindAll(R.T(BedT)))
            {
                object t = null;
                try { t = R.Get(b, "windows95Terminal"); } catch { }
                if (t != null && TerminalBusy(t)) { bed = b; return t; }
                float d = me != null ? Dist(((Component)b).transform.position, me.position) : 0f;
                if (d < bestD) { bestD = d; best = t; bestBed = b; }
            }
            bed = bestBed;
            if (best != null) return best;
            foreach (var t in R.FindAll(R.T("TwoPixels.Windows95.Windows95Terminal"))) return t;
            return null;
        }

        private static float _surfaceCloseAt = -1f;

        private static bool CloseSurfaces(float now)
        {
            bool any = false;
            foreach (var f in R.FindAll(R.T("TwoPixels.Interactables.FocusedSurfaceInteractable")))
            {
                bool open = false, closing = false;
                try { open = Convert.ToBoolean(R.Get(f, "IsOpen")); closing = Convert.ToBoolean(R.Get(f, "IsClosing")); } catch { }
                if (!open && !closing) continue;
                any = true;
                if (_surfaceCloseAt < 0f) { try { R.Call(f, "Close"); } catch { } }
                else if (now - _surfaceCloseAt > 2.5f) { try { R.Call(f, "AbandonQuietly", true); } catch { } }
            }
            if (!any) { _surfaceCloseAt = -1f; return false; }
            if (_surfaceCloseAt < 0f) { _surfaceCloseAt = now; CoopBehaviour.Notify("The day moved on: closing the board"); }
            return true;
        }

        private static bool TerminalBusy(object term)
        {
            if (term == null || !Alive(term)) return false;
            bool open = false, closing = false;
            try { open = Convert.ToBoolean(R.Get(term, "IsOpen")); } catch { }
            try { closing = Convert.ToBoolean(R.Get(term, "_isClosing")); } catch { }
            return open || closing;
        }

        private static ulong _pendFrom;

        // moving to the others day one step at a time: end the shift, wait for night, wake up
        private const float DayStepEvery = 0.225f;
        private const float NightSettle = 1.5f;
        private const float WakeAgainAfter = 12.85f;
        private const float StuckDayLogAfter = 26.35f;

        private static float _nextDayStep, _stepSince, _wakeAskedAt = -1f;
        private static int _stepPhase = -1, _stepDay = -1;
        private static bool _shiftEndedHere, _pausedDayLogged, _stuckDayLogged;

        // started over on every message, so one lights out could wake you up twice
        // private static void ApplyDay(int phase, int day)
        // {
        //     _pendFrom = Net.Sender;
        //     if (_pendFrom == Net.HostId)
        //     {
        //         _hostPhase = phase;
        //         _hostDay = day;
        //         _hostClockAt = Time.realtimeSinceStartup;
        //     }
        //     _pendPhase = phase; _pendDay = day; _pendSince = Time.realtimeSinceStartup;
        //     _pendCloseAt = -1f; _pendClosedEndsNight = false;
        //     _dayIgnoreUntil = _pendSince + 8f;
        //     DayPendingTick(_pendSince);
        // }
        private static void ApplyDay(int phase, int day)
        {
            float now = Time.realtimeSinceStartup;
            if (Net.Sender == Net.HostId)
            {
                _hostPhase = phase;
                _hostDay = day;
                _hostClockAt = now;
            }

            bool alreadyChanging = _pendDay >= 0;
            if (alreadyChanging && day < _pendDay) return;

            _pendFrom = Net.Sender;
            _pendPhase = phase; _pendDay = day;
            _dayIgnoreUntil = now + 8f;
            if (!alreadyChanging) StartDayChange(now);

            DayPendingTick(now);
        }

        private static void StartDayChange(float now)
        {
            _pendSince = now;
            _nextDayStep = 0f;
            _stepPhase = -1; _stepDay = -1;
            _shiftEndedHere = false;
            _pausedDayLogged = false;
        }

        private static void StartDayStep(int phase, int day, float now)
        {
            _stepPhase = phase; _stepDay = day;
            _stepSince = now;
            _wakeAskedAt = -1f;
            _pendCloseAt = -1f; _pendClosedEndsNight = false;
            _stuckDayLogged = false;
            if (phase == DayPhase) _shiftEndedHere = false;
        }

        private static bool GameIsPaused() => Convert.ToSingle(R.GetStatic(typeof(Time), "timeScale")) <= 0.01f;

        // asked for the new day once and forgot about it, so pausing in the day left you a day behind for good
        // private static void DayPendingTick(float now)
        // {
        //     if (_pendDay < 0) return;
        //     var dts = FindDayTime(now);
        //     if (dts == null) { if (now - _pendSince > 10f) _pendDay = -1; return; }
        //     int lp = Convert.ToInt32(R.Get(dts, "_phase"));
        //     int ld = Convert.ToInt32(R.Get(dts, "CurrentDay"));
        //     bool endsNight = _pendDay > ld || (_pendDay == ld && lp == 2 && (_pendPhase == 3 || _pendPhase == 0));
        //     bool lightsOut = _pendDay == ld && lp == 0 && (_pendPhase == 1 || _pendPhase == 2);
        //     if (!endsNight && !lightsOut) { _pendDay = -1; return; }
        //     _dayIgnoreUntil = now + 8f;
        //
        //     if (CloseSurfaces(now)) return;
        //
        //     var term = Terminal(out var bed);
        //     if (TerminalBusy(term))
        //     {
        //         if (_pendCloseAt < 0f)
        //         {
        //             _pendCloseAt = now;
        //             bool night = false;
        //             try { night = Convert.ToBoolean(R.Call(term, "IsNight")); } catch { }
        //             // closing the computer ends a normal night, not an event night
        //             // if (endsNight && night)
        //             if (endsNight && night && !InEventRun())
        //             {
        //                 _pendClosedEndsNight = true;
        //                 try { R.Call(term, "CloseAndEndNight"); } catch (Exception e) { Plugin.Log.LogWarning("[Day] close-and-end-night failed: " + e.Message); _pendClosedEndsNight = false; }
        //             }
        //             else
        //             {
        //                 try { R.Call(term, "Close"); } catch (Exception e) { Plugin.Log.LogWarning("[Day] closing the computer failed: " + e.Message); }
        //             }
        //             if (endsNight) CoopBehaviour.Notify($"{Net.NameOf(_pendFrom)} clicked Lights out: closing your computer");
        //             return;
        //         }
        //         if (now - _pendCloseAt < 4f) return;
        //         Plugin.Log.LogWarning("[Day] the computer didn't close in time; forcing it");
        //         try { R.Call(term, "FinishClose"); } catch { }
        //         try { R.Call(term, "ReleaseCamera"); } catch { }
        //         try { R.Call(term, "RestoreInput"); } catch { }
        //     }
        //     if (_pendCloseAt >= 0f && now - _pendCloseAt < 0.6f) return;
        //
        //     if (endsNight)
        //     {
        //         if (!_pendClosedEndsNight)
        //         {
        //             // only knew the bed and the computer, the event night has its own ending
        //             // bool done = false;
        //             // if (bed != null) { try { R.Call(bed, "OnTerminalClosed", true); done = true; } catch { } }
        //             bool done = EndEventNightHere();
        //             // moved everyone next to whoever ended the night, didnt fit how the event sets up the day
        //             // if (done) FollowNightEnder(_pendFrom);
        //             if (!done && bed != null) { try { R.Call(bed, "OnTerminalClosed", true); done = true; } catch { } }
        //             if (!done) R.Call(dts, "WakeUp");
        //         }
        //         Plugin.Log.LogInfo($"{Net.NameOf(_pendFrom)} clicked Lights out: starting day {_pendDay} here too");
        //         _bedCheckAt = now + 6f;
        //         _stationCheckAt = now + StationCheckAfter;
        //     }
        //     else
        //     {
        //         float rem0 = R.Get<float>(dts, "RemainingTime");
        //         float dur = R.Get<float>(dts, "CurrentPhaseDuration");
        //         R.Set(dts, "_timer", dur + 0.5f);
        //         if (R.Get<float>(dts, "RemainingTime") > rem0 + 0.01f) R.Set(dts, "_timer", 0f);
        //         Plugin.Log.LogInfo($"{Net.NameOf(_pendFrom)}'s shift ended: ending the shift here too");
        //     }
        //     _pendDay = -1;
        // }
        private static void DayPendingTick(float now)
        {
            if (_pendDay < 0 || now < _nextDayStep) return;
            _nextDayStep = now + DayStepEvery;

            var dts = FindDayTime(now);
            if (dts == null) { if (now - _pendSince > 10f) _pendDay = -1; return; }
            int lp = Convert.ToInt32(R.Get(dts, "_phase"));
            int ld = Convert.ToInt32(R.Get(dts, "CurrentDay"));
            bool endsNight = _pendDay > ld || (_pendDay == ld && lp == NightPhase && (_pendPhase == ToDayPhase || _pendPhase == DayPhase));
            bool lightsOut = _pendDay == ld && lp == DayPhase && (_pendPhase == ToNightPhase || _pendPhase == NightPhase);
            if (!endsNight && !lightsOut) { _pendDay = -1; return; }
            _dayIgnoreUntil = now + 8f;

            if (lp != _stepPhase || ld != _stepDay) StartDayStep(lp, ld, now);
            LogStuckDay(dts, now);

            if (lp == ToNightPhase || lp == ToDayPhase) return;
            if (CloseSurfaces(now)) return;

            var term = Terminal(out var bed);
            if (TerminalBusy(term))
            {
                CloseTerminalForDay(term, endsNight, now);
                return;
            }
            if (_pendCloseAt >= 0f && now - _pendCloseAt < 0.6f) return;

            if (GameIsPaused())
            {
                WaitForUnpause(endsNight, now);
                return;
            }

            if (lp == DayPhase)
            {
                EndShiftHere(dts);
                return;
            }

            if (_shiftEndedHere && now - _stepSince < NightSettle) return;
            if (_wakeAskedAt >= 0f && now - _wakeAskedAt < WakeAgainAfter) return;
            WakeUpHere(dts, bed, ld, now);
        }

        private static void CloseTerminalForDay(object term, bool endsNight, float now)
        {
            if (_pendCloseAt < 0f)
            {
                _pendCloseAt = now;
                bool night = false;
                try { night = Convert.ToBoolean(R.Call(term, "IsNight")); } catch { }
                // closing the computer ends a normal night, not an event night
                if (endsNight && night && !InEventRun())
                {
                    _pendClosedEndsNight = true;
                    try { R.Call(term, "CloseAndEndNight"); } catch (Exception e) { Plugin.Log.LogWarning("[Day] close-and-end-night failed: " + e.Message); _pendClosedEndsNight = false; }
                }
                else
                {
                    try { R.Call(term, "Close"); } catch (Exception e) { Plugin.Log.LogWarning("[Day] closing the computer failed: " + e.Message); }
                }
                if (endsNight) CoopBehaviour.Notify($"{Net.NameOf(_pendFrom)} clicked Lights out: closing your computer");
                return;
            }
            if (now - _pendCloseAt < 4f) return;

            Plugin.Log.LogWarning("[Day] the computer didn't close in time; forcing it");
            try { R.Call(term, "FinishClose"); } catch { }
            try { R.Call(term, "ReleaseCamera"); } catch { }
            try { R.Call(term, "RestoreInput"); } catch { }
        }

        private static void WaitForUnpause(bool endsNight, float now)
        {
            _stepSince = now;
            if (_wakeAskedAt >= 0f) _wakeAskedAt = now;
            if (_pausedDayLogged) return;

            _pausedDayLogged = true;
            string whatHappened = endsNight ? "The others moved on to the next day" : "The shift ended for the others";
            CoopBehaviour.Notify(whatHappened + ". Unpause to catch up");
            Plugin.Log.LogInfo($"[Day] paused here while the others went to day {_pendDay} phase {_pendPhase}; catching up after the pause");
        }

        private static void EndShiftHere(object dts)
        {
            float rem0 = R.Get<float>(dts, "RemainingTime");
            float dur = R.Get<float>(dts, "CurrentPhaseDuration");
            R.Set(dts, "_timer", dur + 0.5f);
            if (R.Get<float>(dts, "RemainingTime") > rem0 + 0.01f) R.Set(dts, "_timer", 0f);
            if (_shiftEndedHere) return;

            _shiftEndedHere = true;
            Plugin.Log.LogInfo($"{Net.NameOf(_pendFrom)}'s shift ended: ending the shift here too");
        }

        private static void WakeUpHere(object dts, object bed, int day, float now)
        {
            if (_wakeAskedAt >= 0f) Plugin.Log.LogWarning($"[Day] still night on day {day}, asking for the new day again");
            _wakeAskedAt = now;

            if (!_pendClosedEndsNight)
            {
                // only knew the bed and the computer, the event night has its own ending
                // bool done = false;
                // if (bed != null) { try { R.Call(bed, "OnTerminalClosed", true); done = true; } catch { } }
                bool done = EndEventNightHere();
                // moved everyone next to whoever ended the night, didnt fit how the event sets up the day
                // if (done) FollowNightEnder(_pendFrom);
                if (!done && bed != null) { try { R.Call(bed, "OnTerminalClosed", true); done = true; } catch (Exception e) { Plugin.Log.LogWarning("[Day] waking up through the bed failed: " + e.Message); } }
                if (!done) R.Call(dts, "WakeUp");
            }
            _pendClosedEndsNight = false;

            Plugin.Log.LogInfo($"{Net.NameOf(_pendFrom)} clicked Lights out: ending the night of day {day} here too");
            _bedCheckAt = now + 6f;
            _stationCheckAt = now + StationCheckAfter;
        }

        private static void LogStuckDay(object dts, float now)
        {
            if (_stuckDayLogged || now - _stepSince < StuckDayLogAfter) return;
            _stuckDayLogged = true;
            bool clockStopped = Convert.ToBoolean(R.Get(dts, "_paused"));
            Plugin.Log.LogWarning($"[Day] waiting on day {_stepDay} phase {_stepPhase} to reach day {_pendDay} (paused {GameIsPaused()}, clock stopped {clockStopped})");
        }

        private static float _bedCheckAt = -1f;

        // fruit and coffee still thought you had them today after someone else ended the night
        private const float StationCheckAfter = 5.35f;
        private static float _stationCheckAt = -1f;

        private static void StationCheckTick(float now)
        {
            if (_stationCheckAt < 0f || now < _stationCheckAt) return;
            _stationCheckAt = -1f;

            var dts = FindDayTime(now);
            int day = dts != null ? Convert.ToInt32(R.Get(dts, "CurrentDay")) : -1;
            CheckStations("TwoPixels.Coffee.FruitBasketStation", "fruit", "HasEatenToday", day);
            CheckStations("TwoPixels.Coffee.CoffeeStation", "coffee", "HasHadCoffeeToday", day);
        }

        private static void CheckStations(string typeName, string what, string hadTodayCheck, int day)
        {
            foreach (var station in R.FindAll(R.T(typeName)))
            {
                bool hadToday = Convert.ToBoolean(R.Call(station, hadTodayCheck));
                bool busy = R.Get<bool>(station, "_busy");
                bool sequenceRunning = R.Get(station, "_sequence") != null;

                if (busy && !sequenceRunning)
                {
                    R.Set(station, "_busy", false);
                    Plugin.Log.LogInfo($"[Day] the {what} was still marked busy from last night, freed it");
                }

                R.Call(station, "RefreshState", true);
                Plugin.Log.LogInfo($"[Day] {what} checked on day {day}: had today {hadToday}, busy {busy}, using it {sequenceRunning}");
            }
        }

        // coffee still said thats enough after a normal night, so it gets opened by hand every morning
        private const string CoffeeStationT = "TwoPixels.Coffee.CoffeeStation";
        private const string LastCoffeeDay = "coffee_last_day";

        private static void OpenCoffee(int day)
        {
            foreach (var station in R.FindAll(R.T(CoffeeStationT)))
            {
                var statistics = R.Call(station, "GetStatisticService");
                if (statistics == null)
                {
                    Plugin.Log.LogWarning($"[Day] couldn't open coffee on day {day}: no statistics yet");
                    return;
                }

                int lastDay = LastCoffee(statistics);
                bool locked = lastDay >= day;
                if (locked) R.Call(statistics, "SetStatistic", LastCoffeeDay, day - 1);

                string result = locked ? "was locked, opened it" : "already open";
                Plugin.Log.LogInfo($"[Day] coffee on day {day}: last had on day {lastDay}, {result}");
                return;
            }
        }

        private static int LastCoffee(object statistics)
        {
            object lastDay = R.Call(statistics, "GetStatistic", LastCoffeeDay, null);
            return Convert.ToInt32(lastDay);
        }

        // what the game thought when it said no to a coffee
        private static void CoffeeHooks()
        {
            R.Patch(R.T(CoffeeStationT), "TryDrink", 0, typeof(Hooks), null, nameof(Hooks.TryDrinkPostfix));
        }

        internal static void CoffeeAsked(object station, bool gotCoffee)
        {
            if (gotCoffee) return;

            Clock.Try(() =>
            {
                var statistics = R.Call(station, "GetStatisticService");
                var clock = R.Call(station, "GetDayTimeService");
                if (statistics == null || clock == null)
                {
                    Plugin.Log.LogWarning($"[Day] coffee refused: statistics found {statistics != null}, day clock found {clock != null}");
                    return;
                }

                int day = Convert.ToInt32(R.Get(clock, "CurrentDay"));
                int phase = Convert.ToInt32(R.Get(clock, "_phase"));
                bool busy = R.Get<bool>(station, "_busy");
                Plugin.Log.LogInfo($"[Day] coffee refused on day {day} phase {phase}: last had on day {LastCoffee(statistics)}, busy {busy}");
            }, "coffee refused");
        }

        private static void BedCheckTick(float now)
        {
            StationCheckTick(now);
            if (_bedCheckAt < 0f || now < _bedCheckAt) return;
            var term = Terminal(out var bed);
            object popup = null; bool interactable = true, open = false, transitioning = false;
            try { popup = R.Get(bed, "_openDayPopup"); } catch { }
            try { interactable = Convert.ToBoolean(R.Get(bed, "IsInteractable")); } catch { }
            try { open = Convert.ToBoolean(R.Get(term, "IsOpen")); } catch { }
            try { transitioning = Convert.ToBoolean(R.Get(FindDayTime(now), "IsTransitioning")); } catch { }
            if (popup != null || transitioning) { _bedCheckAt = now + 2f; return; }
            _bedCheckAt = -1f;
            Plugin.Log.LogInfo($"[Day] after wake-up: computer open={open}, bed usable={interactable}");
            if (open)
            {
                try { R.Call(term, "FinishClose"); } catch { }
                try { R.Call(term, "ReleaseCamera"); } catch { }
                try { R.Call(term, "RestoreInput"); } catch { }
            }
            try { if (bed != null) R.Call(bed, "RefreshInteractable"); } catch { }
        }

        // keeping guest clocks in step with the host
        private const float HostClockEvery = 1.15f;
        private const float ClockSlack = 0.85f;
        private const float ShiftHoldLeft = 1.1f;
        private const float BehindWait = 3.4f;
        private const float HostClockFresh = 5f;
        private const int DayPhase = 0, ToNightPhase = 1, NightPhase = 2, ToDayPhase = 3;

        private static int _hostPhase = -1, _hostDay = -1;
        private static float _hostClockAt = -99f, _behindSince = -1f, _nextCatchUp;
        private static bool _shiftHoldLogged;

        private static bool HostClockIsFresh(float now) => !_isHost && _hostPhase >= 0 && now - _hostClockAt < HostClockFresh;

        // only held the shift on the same day, so a guest could run ahead of a paused host
        // private static void HoldGuestShift(float now)
        // {
        //     if (!HostClockIsFresh(now) || _hostPhase != DayPhase) { _shiftHoldLogged = false; return; }
        //
        //     var dts = FindDayTime(now);
        //     if (dts == null || !DayRunning(dts)) return;
        //     if (Convert.ToInt32(R.Get(dts, "_phase")) != DayPhase) return;
        //
        //     int myDay = Convert.ToInt32(R.Get(dts, "CurrentDay"));
        //     if (_hostDay >= 0 && myDay != _hostDay) return;
        //
        //     float left = R.Get<float>(dts, "RemainingTime");
        //     if (left >= ShiftHoldLeft) return;
        //
        //     float shiftLength = R.Get<float>(dts, "CurrentPhaseDuration");
        //     R.Set(dts, "_timer", shiftLength - ShiftHoldLeft);
        //     if (_shiftHoldLogged) return;
        //     _shiftHoldLogged = true;
        //     Plugin.Log.LogInfo("[Day] my shift ran out first; waiting for the host's clock to end it");
        // }
        private static void HoldGuestShift(float now)
        {
            if (!HostClockIsFresh(now)) { _shiftHoldLogged = false; return; }

            var dts = FindDayTime(now);
            if (dts == null || !DayRunning(dts)) return;
            if (Convert.ToInt32(R.Get(dts, "_phase")) != DayPhase) return;

            int myDay = Convert.ToInt32(R.Get(dts, "CurrentDay"));
            if (_hostDay > myDay) return;

            bool hostIsBehind = _hostDay >= 0 && _hostDay < myDay;
            if (_hostPhase != DayPhase && !hostIsBehind) { _shiftHoldLogged = false; return; }

            float left = R.Get<float>(dts, "RemainingTime");
            if (left >= ShiftHoldLeft) return;

            float shiftLength = R.Get<float>(dts, "CurrentPhaseDuration");
            R.Set(dts, "_timer", shiftLength - ShiftHoldLeft);
            if (_shiftHoldLogged) return;
            _shiftHoldLogged = true;
            if (hostIsBehind) CoopBehaviour.Notify($"Waiting for {Net.NameOf(Net.HostId)} to reach day {myDay}");
            Plugin.Log.LogInfo($"[Day] my shift ran out first; waiting for the host's clock to end it (host day {_hostDay}, mine day {myDay})");
        }

        private static void CatchUpWithHost(object dts, int myPhase, float now)
        {
            if (_hostDay < 0) return;
            int myDay = Convert.ToInt32(R.Get(dts, "CurrentDay"));
            bool hostOnLaterDay = _hostDay > myDay;
            bool hostShiftOver = _hostDay == myDay && myPhase == DayPhase && (_hostPhase == ToNightPhase || _hostPhase == NightPhase);
            if (!hostOnLaterDay && !hostShiftOver) { _behindSince = -1f; return; }

            if (_behindSince < 0f) _behindSince = now;
            if (now - _behindSince < BehindWait || now < _nextCatchUp || _pendDay >= 0) return;

            _nextCatchUp = now + 10f;
            _behindSince = -1f;
            Plugin.Log.LogInfo($"[Day] behind the host (host day {_hostDay} phase {_hostPhase}, mine day {myDay} phase {myPhase}); catching up");
            ApplyDay(_hostPhase, _hostDay);
        }

        private static object _dayTime;
        private static float _lastDaySearch = -99f;

        private static object FindDayTime(float now)
        {
            if (Alive(_dayTime)) return _dayTime;
            if (now - _lastDaySearch < 3f) return null;
            _lastDaySearch = now;
            foreach (var d in R.FindAll(R.T(DayTimeServiceT))) { _dayTime = d; break; }
            return _dayTime;
        }

        // sent every 2 s, guests drifted too far between sends when someone lagged
        // _nextClockSend = now + 2f;
        // didnt send the day number so guests a whole day off never caught up
        // w.I32(Convert.ToInt32(R.Get(dts, "_phase"))); w.F32(R.Get<float>(dts, "_timer"));
        private static void HostClock(float now)
        {
            if (!Clock.Enabled || now < _nextClockSend) return;
            _nextClockSend = now + HostClockEvery;
            Clock.Try(() =>
            {
                var dts = FindDayTime(now);
                if (dts == null || !DayRunning(dts)) return;
                var w = Protocol.W.Begin(Msg.DayTime);
                w.I32(Convert.ToInt32(R.Get(dts, "_phase")));
                w.F32(R.Get<float>(dts, "_timer"));
                w.I32(Convert.ToInt32(R.Get(dts, "CurrentDay")));
                w.SendAll(SteamNet.SendUnreliable);
            }, "host clock");
        }

        internal static bool DayRunning(object dts)
        {
            try { return !R.Has(dts, "HasStarted") || Convert.ToBoolean(R.Get(dts, "HasStarted")); }
            catch { return true; }
        }

        // only fixed the clock when it was 2 s off and in the same phase, so a guest could end the shift on its own
        // private static void ApplyClock(int phase, float timer)
        // {
        //     var dts = FindDayTime(Time.realtimeSinceStartup);
        //     if (dts == null || !DayRunning(dts)) return;
        //     if (Convert.ToInt32(R.Get(dts, "_phase")) != phase) return;
        //     if (Math.Abs(R.Get<float>(dts, "_timer") - timer) > 2f) R.Set(dts, "_timer", timer);
        // }
        private static void ApplyClock(int phase, float timer, int day)
        {
            float now = Time.realtimeSinceStartup;
            _hostPhase = phase;
            _hostDay = day;
            _hostClockAt = now;

            var dts = FindDayTime(now);
            if (dts == null || !DayRunning(dts)) return;

            int myPhase = Convert.ToInt32(R.Get(dts, "_phase"));
            int myDay = Convert.ToInt32(R.Get(dts, "CurrentDay"));
            bool hostOnLaterDay = day > myDay;
            // day 3 and day 4 looked the same as long as both were in the day, so nobody caught up
            // if (myPhase == phase)
            if (myPhase == phase && !hostOnLaterDay)
            {
                _behindSince = -1f;
                if (Math.Abs(R.Get<float>(dts, "_timer") - timer) > ClockSlack) R.Set(dts, "_timer", timer);
                return;
            }

            CatchUpWithHost(dts, myPhase, now);
        }
    }
}
