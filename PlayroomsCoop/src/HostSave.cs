using System;
using System.Collections.Generic;
using System.IO;

namespace PlayroomsCoop
{
    internal static class HostSave
    {
        private const string HelperT = "TwoPixels.Utilities.TwoPixelsEasyAutoSaveHelper";
        private const string MarkerExt = ".coopmarker";
        private const string BackupExt = ".coopbackup";
        private const string LastEventExt = ".cooplastevent";
        private const int ChunkSize = 100 * 1024;
        private const int MaxSave = 32 * 1024 * 1024;

        private sealed class Xfer { public uint Id; public readonly Queue<int> Queue = new Queue<int>(); }
        private static byte[] _outData;
        private static readonly Dictionary<ulong, Xfer> _xfers = new Dictionary<ulong, Xfer>();
        private static readonly Dictionary<ulong, IntPtr> _sentTo = new Dictionary<ulong, IntPtr>();
        private static float _nextPump;
        private static uint _inXfer;
        private static float _lastChunkAt;

        public static bool Enabled => Plugin.UseHostSave.Value;

        private static bool _saveRequested;
        private static IntPtr _requestFor;
        private static float _sendAt;

        private static byte[] _incoming;
        private static bool[] _got;
        private static int _gotCount;
        private static byte[] _pendingLoad;
        private static bool _returnRequested;
        private static float _menuSince = -1f;
        public static bool GuestLoaded { get; private set; }
        private static bool _sessionActive;
        private static float _outOfWorldSince = -1f;

        // which kind of run the save is, normal or an event run
        private sealed class RunInfo
        {
            public bool IsEvent;
            public string EventId;
            public int Mode;
        }

        private const byte NormalRun = 0;
        private const byte EventRun = 1;
        private static RunInfo _incomingRun;
        private static RunInfo _pendingRun;

        public static void ResendToEveryone()
        {
            _sentTo.Clear();
            _saveRequested = false;
        }

        public static void ResendTo(ulong peer)
        {
            _sentTo.Remove(peer);
            _saveRequested = false;
        }

        private static void WriteRunInfo(Writer message)
        {
            if (!World.InEventRun())
            {
                message.U8(NormalRun);
                return;
            }
            message.U8(EventRun);
            message.Str(World.ActiveEventId() ?? "");
            message.I32(World.CurrentGameMode());
        }

        private static RunInfo ReadRunInfo(Reader reader)
        {
            var run = new RunInfo();
            if (reader.Remaining < 1) return run;

            run.IsEvent = reader.U8() == EventRun;
            if (!run.IsEvent) return run;

            run.EventId = reader.Str();
            run.Mode = reader.I32();
            return run;
        }

        public static void OnConnected()
        {
            _sentTo.Clear(); _requestFor = IntPtr.Zero; _saveRequested = false;
            _incoming = null; _got = null; _gotCount = 0; _pendingLoad = null; _returnRequested = false;
            _xfers.Clear(); _outData = null;
            _sessionActive = true;
        }

        public static void OnHostStartGame()
        {
            _sentTo.Clear(); _saveRequested = false;
        }

        public static void OnPeerLeft(ulong id) { _xfers.Remove(id); _sentTo.Remove(id); }

        public static void OnClientBackInMenu()
        {
            _returnRequested = false; _menuSince = -1f;
        }

        public static void OnDisconnected()
        {
            _sessionActive = false;
            _pendingLoad = null; _incoming = null;
        }

        private static Type Helper => R.T(HelperT);

        private static string SlotPath(int slot)
        {
            var settings = R.CallStatic(Helper, "GetSlotSettings", slot);
            return settings == null ? null : R.Get<string>(settings, "FullPath");
        }

        private static object GameManager()
        {
            foreach (var g in R.FindAll(R.T("TwoPixels.BackroomCleaner.GameManager"))) return g;
            return null;
        }

        public static void HostTick(float now, bool playing, List<ulong> clients)
        {
            PumpChunks(now);
            if (!Enabled || !playing || !World.InGameWorld()) return;
            IntPtr world = World.WorldId();
            if (world == IntPtr.Zero) return;
            var pending = new List<ulong>();
            foreach (var c in clients) if (!_sentTo.TryGetValue(c, out var w0) || w0 != world) pending.Add(c);
            if (pending.Count == 0) return;
            if (_saveRequested && world != _requestFor) _saveRequested = false;
            if (!_saveRequested)
            {
                _saveRequested = true; _requestFor = world; _sendAt = now + 1.5f;
                var inst = R.GetStatic(Helper, "Instance");
                if (inst != null) R.Call(inst, "SaveGame");
                return;
            }
            if (now < _sendAt) return;
            _saveRequested = false;
            foreach (var c in pending) _sentTo[c] = world;

            var helper = R.GetStatic(Helper, "Instance");
            int slot = helper != null ? R.Get<int>(helper, "ActiveSlot") : -1;
            string path = slot >= 0 ? SlotPath(slot) : null;
            if (path == null || !File.Exists(path))
            {
                Plugin.Log.LogWarning($"[HostSave] couldn't find the host's save file (slot {slot}, path {path})");
                CoopBehaviour.Notify("Couldn't send your save: the other players keep their own world");
                return;
            }
            byte[] data = File.ReadAllBytes(path);
            int chunks = (data.Length + ChunkSize - 1) / ChunkSize;
            _outData = data;
            var rng = new Random();
            foreach (var c in pending)
            {
                var x = new Xfer { Id = (uint)rng.Next(1, int.MaxValue) };
                for (int i = 0; i < chunks; i++) x.Queue.Enqueue(i);
                _xfers[c] = x;
                var w = Protocol.W.Begin(Msg.SaveOffer); w.I32(data.Length); w.I32(chunks); w.U32(x.Id);
                WriteRunInfo(w);
                w.SendTo(c, SteamNet.SendReliable);
                // Plugin.Log.LogInfo($"[HostSave] sending the host's save to {Net.NameOf(c)} (slot {slot}, {data.Length / 1024} KB in {chunks} parts)");
                // named the event in the log
                // string runName = World.InEventRun() ? "event run " + World.ActiveEventId() : "normal run";
                string runName = World.InEventRun() ? "event run" : "normal run";
                Plugin.Log.LogInfo($"[HostSave] sending the host's save to {Net.NameOf(c)} ({runName}, slot {slot}, {data.Length / 1024} KB in {chunks} parts)");
            }
        }

        private static void PumpChunks(float now)
        {
            if (_xfers.Count == 0 || _outData == null || now < _nextPump) return;
            int budget = 2;
            foreach (var kv in _xfers)
            {
                var x = kv.Value;
                while (budget > 0 && x.Queue.Count > 0)
                {
                    int i = x.Queue.Peek();
                    int chunks = (_outData.Length + ChunkSize - 1) / ChunkSize;
                    int off = i * ChunkSize, n = Math.Min(ChunkSize, _outData.Length - off);
                    var c = Protocol.W.Begin(Msg.SaveChunk); c.U32(x.Id); c.I32(i); c.I32(n);
                    c.Bytes(_outData.AsSpan(off, n).ToArray(), n);
                    if (!c.SendTo(kv.Key, SteamNet.SendReliable)) { _nextPump = now + 0.2f; return; }
                    x.Queue.Dequeue(); budget--;
                    if (x.Queue.Count == 0) Plugin.Log.LogInfo($"[HostSave] sent the host's save to {Net.NameOf(kv.Key)} ({chunks} parts)");
                }
                if (budget == 0) return;
            }
        }

        public static void HandleResend(ulong from, byte[] buf, int len)
        {
            var r = new Reader(buf, len, Protocol.HeaderSize);
            uint xfer = r.U32(); int n = r.U16();
            if (!_xfers.TryGetValue(from, out var x) || xfer != x.Id || _outData == null) return;
            var have = new HashSet<int>(x.Queue);
            for (int i = 0; i < n; i++) { int idx = r.I32(); if (have.Add(idx)) x.Queue.Enqueue(idx); }
            Plugin.Log.LogInfo($"[HostSave] resending {n} missing parts to {Net.NameOf(from)}");
        }

        public static void ClientResendTick(float now, ulong peer)
        {
            if (_incoming == null || _got == null || now - _lastChunkAt < 3f) return;
            _lastChunkAt = now;
            var missing = new List<int>();
            for (int i = 0; i < _got.Length; i++) if (!_got[i]) missing.Add(i);
            if (missing.Count == 0) return;
            var w = Protocol.W.Begin(Msg.SaveResend); w.U32(_inXfer); w.U16((ushort)missing.Count);
            foreach (int i in missing) w.I32(i);
            w.SendTo(peer, SteamNet.SendReliable);
            Plugin.Log.LogInfo($"[HostSave] asking the host for {missing.Count} missing parts");
        }

        public static void Handle(Msg type, byte[] buf, int len)
        {
            if (!Enabled) return;
            var r = new Reader(buf, len, Protocol.HeaderSize);
            if (type == Msg.SaveOffer)
            {
                int size = r.I32(), chunks = r.I32();
                _inXfer = r.Remaining >= 4 ? r.U32() : 0;
                _incomingRun = ReadRunInfo(r);
                if (size <= 0 || size > MaxSave || chunks != (size + ChunkSize - 1) / ChunkSize) { Plugin.Log.LogWarning($"[HostSave] ignored a save offer with a bad size ({size} bytes, {chunks} parts)"); return; }
                _incoming = new byte[size]; _got = new bool[chunks]; _gotCount = 0;
                _lastChunkAt = UnityEngine.Time.realtimeSinceStartup;
                Plugin.Log.LogInfo($"[HostSave] receiving host save: {size / 1024} KB");
                return;
            }
            if (_incoming == null) return;
            uint xfer = r.U32();
            if (xfer != _inXfer) return;
            int idx = r.I32(), n = r.I32();
            if (idx < 0 || idx >= _got.Length || _got[idx] || n <= 0 || n > ChunkSize) return;
            var bytes = r.Bytes(n);
            int off = idx * ChunkSize;
            if (off + n > _incoming.Length) return;
            bytes.CopyTo(new Span<byte>(_incoming, off, n));
            _got[idx] = true; _gotCount++;
            _lastChunkAt = UnityEngine.Time.realtimeSinceStartup;
            if (_gotCount == _got.Length)
            {
                _pendingLoad = _incoming; _incoming = null;
                _pendingRun = _incomingRun;
                Plugin.Log.LogInfo("[HostSave] host save received");
            }
        }

        private static bool _selfChecked;
        private static float _selfCheckAt = -1f;

        public static void SelfCheck(float now)
        {
            if (_selfChecked || !Plugin.CheckHostSave.Value || !World.InGameWorld()) { if (!World.InGameWorld()) _selfCheckAt = -1f; return; }
            if (_selfCheckAt < 0f) { _selfCheckAt = now + 10f; return; }
            if (now < _selfCheckAt) return;
            _selfChecked = true;
            try
            {
                var helper = R.GetStatic(Helper, "Instance");
                int slot = helper != null ? R.Get<int>(helper, "ActiveSlot") : -1;
                string path = slot >= 0 ? SlotPath(slot) : null;
                if (path == null || !File.Exists(path)) { Plugin.Log.LogInfo("[SaveCheck] no save file yet to test"); return; }
                object settings = null;
                try { settings = R.CallStatic(Helper, "GetSlotSettings", slot); } catch { }
                string why = SaveGuard.Check(File.ReadAllBytes(path), settings);
                if (why == null) Plugin.Log.LogInfo($"[SaveCheck] OK: your own save (slot {slot}) passes the host save check");
                else Plugin.Log.LogWarning($"[SaveCheck] FAILED on your own save (slot {slot}): {why}. Please report this; set CheckHostSave = false meanwhile");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[SaveCheck] couldn't run: " + e.Message); }
        }

        public static void ClientTick(float now)
        {
            bool inWorld = World.InGameWorld();

            if (_pendingLoad != null && Enabled)
            {
                if (inWorld)
                {
                    if (!_returnRequested)
                    {
                        _returnRequested = true;
                        CoopBehaviour.Notify("Switching to the host's world...");
                        try { R.Call(GameManager(), "ReturnToMainMenu"); }
                        catch (Exception e) { Plugin.Log.LogWarning("[HostSave] couldn't return to the main menu: " + e.Message); }
                    }
                    _menuSince = -1f;
                    return;
                }
                if (R.FindAll(R.T("TwoPixels.UserInterfaces.MainMenuCanvas")).Count == 0) { _menuSince = -1f; return; }
                if (_menuSince < 0f) { _menuSince = now; return; }
                if (now - _menuSince < 1.5f) return;
                var data = _pendingLoad; _pendingLoad = null; _returnRequested = false;
                // LoadHostCopy(data);
                var run = _pendingRun ?? new RunInfo();
                _pendingRun = null;
                LoadHostCopy(data, run);
                return;
            }

            if (!inWorld) { if (_outOfWorldSince < 0f) _outOfWorldSince = now; }
            else _outOfWorldSince = -1f;
            if (!_sessionActive && GuestLoaded && !inWorld && now - _outOfWorldSince > 2f)
            {
                RestoreAll();
                GuestLoaded = false;
            }
        }

        // first version, every save loaded as a normal game, so an event run would load wrong
        // private static void LoadHostCopy(byte[] data)
        // {
        //     try
        //     {
        //         var gm = GameManager();
        //         int slot = 0;
        //         try { if (gm != null && Convert.ToBoolean(R.Call(gm, "HasAnySave"))) slot = Math.Max(0, Convert.ToInt32(R.Call(gm, "GetContinueSlot"))); } catch { }
        //         string path = SlotPath(slot);
        //         if (string.IsNullOrEmpty(path)) throw new Exception("no save path for slot " + slot);

        //         if (Plugin.CheckHostSave.Value)
        //         {
        //             object settings = null;
        //             try { settings = R.CallStatic(Helper, "GetSlotSettings", slot); } catch { }
        //             string why = SaveGuard.Check(data, settings);
        //             if (why != null)
        //             {
        //                 Plugin.Log.LogError("[HostSave] refused the host's save: " + why);
        //                 CoopBehaviour.Notify("The host's save was refused (see the log). Your own save is untouched.");
        //                 return;
        //             }
        //         }
        //         Directory.CreateDirectory(Path.GetDirectoryName(path));

        //         string marker = path + MarkerExt, backup = path + BackupExt;
        //         if (!File.Exists(marker))
        //         {
        //             bool existed = File.Exists(path);
        //             if (existed) File.Copy(path, backup, true);
        //             File.WriteAllText(marker, (existed ? "1" : "0") + "\n" + path);
        //         }
        //         File.WriteAllBytes(path, data);
        //         RefreshCache(path);
        //         GuestLoaded = true;
        //         Plugin.Log.LogInfo($"[HostSave] your own save is backed up; loading the host's world in slot {slot}");
        //         CoopBehaviour.Notify("Loading the host's world (your own save is safe)");

        //         object canvas = null;
        //         foreach (var c in R.FindAll(R.T("TwoPixels.UserInterfaces.MainMenuCanvas"))) { canvas = c; break; }
        //         try { R.Call(canvas, "StartGame", slot, false, null); }
        //         catch { R.Call(gm, "ActivateSlot", slot, false, null); }
        //     }
        //     catch (Exception e)
        //     {
        //         Plugin.Log.LogError("[HostSave] couldn't load the host's save: " + ((e as System.Reflection.TargetInvocationException)?.InnerException ?? e).Message);
        //         CoopBehaviour.Notify("Couldn't load the host's world. Your own save is untouched.");
        //         RestoreAll();
        //     }
        // }

        private static void LoadHostCopy(byte[] data, RunInfo run)
        {
            try
            {
                var gm = GameManager();
                int ownerSlot = 0;
                try { if (gm != null && Convert.ToBoolean(R.Call(gm, "HasAnySave"))) ownerSlot = Math.Max(0, Convert.ToInt32(R.Call(gm, "GetContinueSlot"))); } catch { }

                int slot = ownerSlot;
                object eventDefinition = null;
                if (run.IsEvent)
                {
                    eventDefinition = World.FindEventDefinition(run.EventId);
                    if (eventDefinition == null) throw new Exception("this copy of the game doesn't have the event " + run.EventId);
                    slot = Convert.ToInt32(R.Call(eventDefinition, "SaveSlotFor", ownerSlot));
                }

                string path = SlotPath(slot);
                if (string.IsNullOrEmpty(path)) throw new Exception("no save path for slot " + slot);

                if (Plugin.CheckHostSave.Value)
                {
                    object settings = null;
                    try { settings = R.CallStatic(Helper, "GetSlotSettings", slot); } catch { }
                    string why = SaveGuard.Check(data, settings);
                    if (why != null)
                    {
                        Plugin.Log.LogError("[HostSave] refused the host's save: " + why);
                        CoopBehaviour.Notify("The host's save was refused (see the log). Your own save is untouched.");
                        return;
                    }
                }

                BackUpAndWrite(path, data);
                GuestLoaded = true;

                if (run.IsEvent)
                {
                    // named the event in the log
                    // Plugin.Log.LogInfo($"[HostSave] your own event run is backed up; loading the host's event run {run.EventId} in slot {slot}");
                    Plugin.Log.LogInfo($"[HostSave] your own event run is backed up; loading the host's event run in slot {slot}");
                    // popped up in game and named event stuff, the log line is enough
                    // CoopBehaviour.Notify("Loading the host's event (your own saves are safe)");
                    CoopBehaviour.Notify("Loading the host's world (your own saves are safe)");
                    R.CallStatic(R.T("TwoPixels.BackroomCleaner.SeasonalEventAccess"), "StartRun", eventDefinition, ownerSlot, false, run.Mode);
                    return;
                }

                Plugin.Log.LogInfo($"[HostSave] your own save is backed up; loading the host's world in slot {slot}");
                CoopBehaviour.Notify("Loading the host's world (your own save is safe)");

                PauseLastEvent(path, slot);

                object canvas = null;
                foreach (var c in R.FindAll(R.T("TwoPixels.UserInterfaces.MainMenuCanvas"))) { canvas = c; break; }
                try { R.Call(canvas, "StartGame", slot, false, null); }
                catch { R.Call(gm, "ActivateSlot", slot, false, null); }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[HostSave] couldn't load the host's save: " + ((e as System.Reflection.TargetInvocationException)?.InnerException ?? e).Message);
                CoopBehaviour.Notify("Couldn't load the host's world. Your own save is untouched.");
                RestoreAll();
            }
        }

        // the game reopens the event run you were last in when you continue a slot, so park that until your save is back
        private static string LastEventKey(int slot)
        {
            var gameManagerType = R.T("TwoPixels.BackroomCleaner.GameManager");
            string prefix = Convert.ToString(R.GetStatic(gameManagerType, "LAST_EVENT_KEY_PREFIX"));
            return prefix + slot;
        }

        private static void PauseLastEvent(string path, int slot)
        {
            try
            {
                var prefs = R.T("UnityEngine.PlayerPrefs");
                string key = LastEventKey(slot);
                string lastEvent = Convert.ToString(R.CallStatic(prefs, "GetString", key, ""));
                if (string.IsNullOrEmpty(lastEvent)) return;

                string note = path + LastEventExt;
                if (!File.Exists(note)) File.WriteAllText(note, key + "\n" + lastEvent);

                R.CallStatic(prefs, "DeleteKey", key);
                R.CallStatic(prefs, "Save");
                Plugin.Log.LogInfo($"[HostSave] slot {slot} was set to reopen an event run; paused that so the host's world loads");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[HostSave] couldn't pause the event run reopen: " + ((e as System.Reflection.TargetInvocationException)?.InnerException ?? e).Message);
            }
        }

        private static void PutBackLastEvents(string root)
        {
            var prefs = R.T("UnityEngine.PlayerPrefs");
            foreach (var note in Directory.GetFiles(root, "*" + LastEventExt, SearchOption.AllDirectories))
            {
                try
                {
                    string[] lines = File.ReadAllLines(note);
                    if (lines.Length >= 2) R.CallStatic(prefs, "SetString", lines[0], lines[1]);
                    R.CallStatic(prefs, "Save");
                    File.Delete(note);
                    Plugin.Log.LogInfo("[HostSave] your own event run reopens on continue again");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"[HostSave] couldn't put back the event run reopen from {note}: {((e as System.Reflection.TargetInvocationException)?.InnerException ?? e).Message}");
                }
            }
        }

        private static void BackUpAndWrite(string path, byte[] data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));

            string marker = path + MarkerExt;
            string backup = path + BackupExt;
            if (!File.Exists(marker))
            {
                bool existed = File.Exists(path);
                if (existed) File.Copy(path, backup, true);
                File.WriteAllText(marker, (existed ? "1" : "0") + "\n" + path);
            }

            File.WriteAllBytes(path, data);
            RefreshCache(path);
        }

        public static void RestoreAll()
        {
            try
            {
                string root = null;
                try { root = Convert.ToString(R.GetStatic(typeof(UnityEngine.Application), "persistentDataPath")); } catch { }
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
                foreach (var marker in Directory.GetFiles(root, "*" + MarkerExt, SearchOption.AllDirectories))
                {
                    try
                    {
                        string path = marker.Substring(0, marker.Length - MarkerExt.Length);
                        string backup = path + BackupExt;
                        bool existed = File.ReadAllText(marker).StartsWith("1");
                        if (existed && File.Exists(backup)) File.Copy(backup, path, true);
                        else if (!existed && File.Exists(path)) File.Delete(path);
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Delete(marker);
                        RefreshCache(path);
                        Plugin.Log.LogInfo($"[HostSave] your own save is back: {Path.GetFileName(path)}");
                    }
                    catch (Exception e) { Plugin.Log.LogError($"[HostSave] couldn't restore {marker}: {e.Message} (your save is in the .coopbackup file next to it)"); }
                }

                PutBackLastEvents(root);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[HostSave] restore check failed: " + e.Message); }
        }

        private static void RefreshCache(string path)
        {
            try { var es3 = R.T("ES3"); if (es3 != null && File.Exists(path)) R.CallStatic(es3, "CacheFile", path); } catch { }
        }
    }
}
