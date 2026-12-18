using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.Common;
using Il2CppInterop.Common;
using Il2CppInterop.Generator;
using Il2CppInterop.Generator.Runners;
using Microsoft.Extensions.Logging;

namespace PlayroomsPatcher
{
    internal static class InteropBuild
    {
        private static readonly Type Manager = Type.GetType("BepInEx.Unity.IL2CPP.Il2CppInteropManager, BepInEx.Unity.IL2CPP");

        private static T Get<T>(string name, T fallback)
        {
            const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var p = Manager?.GetProperty(name, all);
                if (p != null) return (T)p.GetValue(null);
            }
            catch { }
            return fallback;
        }

        public static string InteropDir => Get("IL2CPPInteropAssemblyPath", Path.Combine(Paths.BepInExRootPath, "interop"));
        public static string UnityLibsDir => Get("UnityBaseLibsDirectory", Path.Combine(Paths.BepInExRootPath, "unity-libs"));
        public static string GameAssembly => Get("GameAssemblyPath", Path.Combine(Paths.GameRootPath, "GameAssembly.dll"));
        private static string StampPath => Path.Combine(InteropDir, "playrooms-patcher-stamp.txt");
        private static string BepInExHashPath => Path.Combine(InteropDir, "assembly-hash.txt");

        public static bool IsUpToDate() =>
            Directory.Exists(InteropDir) && Directory.EnumerateFiles(InteropDir, "*.dll").Any() &&
            File.Exists(StampPath) && File.ReadAllText(StampPath).Trim() == Stamp();

        // only change this when the generated files change
        private const string InteropStampVersion = "1.0.1";

        private static string Stamp()
        {
            using var md5 = MD5.Create();
            void File(string path)
            {
                if (!System.IO.File.Exists(path)) return;
                using var fs = System.IO.File.OpenRead(path);
                var buf = new byte[81920];
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0) md5.TransformBlock(buf, 0, n, null, 0);
            }
            void Text(string s) { var b = Encoding.UTF8.GetBytes(s); md5.TransformBlock(b, 0, b.Length, null, 0); }
            File(GameAssembly);
            File(Path.Combine(Paths.GameDataPath, "il2cpp_data", "Metadata", "global-metadata.dat"));
            // a new patcher version made every player rebuild, even when the files came out the same
            // Text(Entry.Version);
            Text(InteropStampVersion);
            Text(typeof(InteropAssemblyGenerator).Assembly.GetName().Version.ToString());
            Text(typeof(AsmResolver.DotNet.AssemblyDefinition).Assembly.GetName().Version.ToString());
            md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return BitConverter.ToString(md5.Hash).Replace("-", "");
        }

        public static void Build(ManualLogSource log, bool writeDummies)
        {
            var total = Stopwatch.StartNew();
            EnsureUnityLibs(log);

            // one go with every file written at once, failed for good when an antivirus blocked a write
            // log.LogMessage("Reading the game's types from the running game...");
            // var sw = Stopwatch.StartNew();
            // var dumper = new Dumper(log);
            // var assemblies = dumper.Dump();
            // log.LogInfo($"Read {assemblies.Count} assemblies, {dumper.TypeCount} types, {dumper.MethodCount} methods in {sw.Elapsed.TotalSeconds:F1}s" +
            //             (dumper.Skipped > 0 ? $" ({dumper.Skipped} members skipped, see playrooms-patcher.log)" : ""));
            // WriteProblems(dumper.Problems);
            // if (writeDummies) WriteDummies(log, assemblies);
            //
            // string staging = InteropDir + ".staging";
            // if (Directory.Exists(staging)) Directory.Delete(staging, true);
            // Directory.CreateDirectory(staging);
            //
            // log.LogMessage("Generating interop assemblies...");
            // sw.Restart();
            // var opts = new GeneratorOptions
            // {
            //     Source = assemblies,
            //     OutputDir = staging,
            //     UnityBaseLibsDir = Directory.Exists(UnityLibsDir) && Directory.EnumerateFiles(UnityLibsDir, "*.dll").Any() ? UnityLibsDir : null,
            //     GameAssemblyPath = GameAssembly,
            //     NoXrefCache = true,
            // };
            // Il2CppInteropGenerator.Create(opts).AddLogger(new Forward(log)).AddInteropAssemblyGenerator().Run();
            // log.LogInfo($"Generated in {sw.Elapsed.TotalSeconds:F1}s");
            string staging = InteropDir + ".staging";
            bool built = TryGenerate(log, staging, writeDummies, true);
            if (!built)
            {
                log.LogWarning($"Writing the interop files failed, trying again in {RetryAfterSeconds} s with one file at a time");
                System.Threading.Thread.Sleep(TimeSpan.FromSeconds(RetryAfterSeconds));
                string firstStaging = staging;
                staging = InteropDir + ".staging2";
                built = TryGenerate(log, staging, false, false);
                if (built) TryDelete(log, firstStaging);
            }
            if (!built)
            {
                log.LogError("Writing the interop files failed again. Add the Playrooms folder as an exclusion in your antivirus (and allow Playrooms.exe in Windows ransomware protection), then start the game again.");
                return;
            }

            SwapIn(log, staging);
            File.WriteAllText(StampPath, Stamp());
            WriteBepInExHash(log);
            log.LogMessage($"Interop assemblies ready ({total.Elapsed.TotalSeconds:F1}s)");
        }

        // reads the game's types and writes the interop files into staging, false when a file couldnt be written
        private const float RetryAfterSeconds = 2.65f;

        private static bool TryGenerate(ManualLogSource log, string staging, bool writeDummies, bool allAtOnce)
        {
            log.LogMessage("Reading the game's types from the running game...");
            var sw = Stopwatch.StartNew();
            var dumper = new Dumper(log);
            var assemblies = dumper.Dump();
            log.LogInfo($"Read {assemblies.Count} assemblies, {dumper.TypeCount} types, {dumper.MethodCount} methods in {sw.Elapsed.TotalSeconds:F1}s" +
                        (dumper.Skipped > 0 ? $" ({dumper.Skipped} members skipped, see playrooms-patcher.log)" : ""));
            WriteProblems(dumper.Problems);
            if (writeDummies) WriteDummies(log, assemblies);

            if (!TryDelete(log, staging)) return false;
            Directory.CreateDirectory(staging);

            log.LogMessage(allAtOnce ? "Generating interop assemblies..." : "Generating interop assemblies, one file at a time...");
            sw.Restart();
            var opts = new GeneratorOptions
            {
                Source = assemblies,
                OutputDir = staging,
                UnityBaseLibsDir = Directory.Exists(UnityLibsDir) && Directory.EnumerateFiles(UnityLibsDir, "*.dll").Any() ? UnityLibsDir : null,
                GameAssemblyPath = GameAssembly,
                NoXrefCache = true,
                Parallel = allAtOnce,
            };

            try
            {
                Il2CppInteropGenerator.Create(opts).AddLogger(new Forward(log)).AddInteropAssemblyGenerator().Run();
            }
            catch (Exception e) when (IsFileWriteProblem(e))
            {
                log.LogWarning("Couldn't write an interop file: " + FirstFileProblem(e).Message);
                return false;
            }
            log.LogInfo($"Generated in {sw.Elapsed.TotalSeconds:F1}s");
            return true;
        }

        private static bool TryDelete(ManualLogSource log, string folder)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                return true;
            }
            catch (Exception e) when (IsFileWriteProblem(e))
            {
                log.LogWarning($"Couldn't clear {Path.GetFileName(folder)}: {e.Message}");
                return false;
            }
        }

        private static bool IsFileWriteProblem(Exception e) => FirstFileProblem(e) != null;

        private static Exception FirstFileProblem(Exception e)
        {
            if (e is IOException || e is UnauthorizedAccessException) return e;
            if (e is AggregateException many)
            {
                foreach (var inner in many.Flatten().InnerExceptions)
                {
                    var found = FirstFileProblem(inner);
                    if (found != null) return found;
                }
                return null;
            }
            if (e.InnerException != null) return FirstFileProblem(e.InnerException);
            return null;
        }

        // first version, only asked bepinex for the exact unity version, menus broke when that pack wasnt on the server yet
        // private static void EnsureUnityLibs(ManualLogSource log)
        // {
        //     if (Directory.Exists(UnityLibsDir) && Directory.EnumerateFiles(UnityLibsDir, "*.dll").Any()) return;
        //     try
        //     {
        //         log.LogInfo("Unity base libraries missing, asking BepInEx to fetch them");
        //         Manager?.GetMethod("DownloadUnityAssemblies", BindingFlags.Static | BindingFlags.NonPublic)?.Invoke(null, null);
        //     }
        //     catch (Exception e)
        //     {
        //         log.LogWarning("Couldn't get Unity's base libraries: " + (e.InnerException ?? e).Message +
        //                        ". Interop will be built without them; some mods may hit MissingMethodException.");
        //     }
        // }

        // unity's base libraries, or the closest pack if the exact one isnt out yet
        private const string LibrariesUrl = "https://unity.bepinex.dev/libraries/{0}.zip";
        private const int FurthestBuildBack = 15;
        private const float DownloadTimeoutSeconds = 17.35f;

        private static void EnsureUnityLibs(ManualLogSource log)
        {
            if (HasUnityLibs()) return;

            try
            {
                log.LogInfo("Unity base libraries missing, asking BepInEx to fetch them");
                Manager?.GetMethod("DownloadUnityAssemblies", BindingFlags.Static | BindingFlags.NonPublic)?.Invoke(null, null);
            }
            catch (Exception e)
            {
                log.LogWarning("BepInEx couldn't get Unity's base libraries for this version: " + (e.InnerException ?? e).Message);
            }
            if (HasUnityLibs()) return;

            string usedVersion = UseNearestLibs(log);
            if (usedVersion != null)
            {
                log.LogWarning($"Using Unity {usedVersion} base libraries instead, the closest pack available for Unity {UnityInfo.Version}");
                return;
            }

            log.LogWarning("Couldn't get any Unity base libraries. Interop will be built without them; some mods may hit MissingMethodException.");
        }

        private static bool HasUnityLibs()
        {
            if (!Directory.Exists(UnityLibsDir)) return false;
            return Directory.EnumerateFiles(UnityLibsDir, "*.dll").Any();
        }

        private static string UseNearestLibs(ManualLogSource log)
        {
            var current = UnityInfo.Version;
            string family = $"{current.Major}.{current.Minor}.";
            Directory.CreateDirectory(UnityLibsDir);

            string localZip = NearestLocalPack(family, current.Build);
            if (localZip != null && TryExtract(log, localZip)) return Path.GetFileNameWithoutExtension(localZip);

            int lowestBuild = Math.Max(0, current.Build - FurthestBuildBack);
            for (int build = current.Build - 1; build >= lowestBuild; build--)
            {
                string version = family + build;
                string zipPath = Path.Combine(UnityLibsDir, version + ".zip");
                if (!TryDownload(log, version, zipPath)) continue;
                if (TryExtract(log, zipPath)) return version;
            }
            return null;
        }

        private static string NearestLocalPack(string family, int currentBuild)
        {
            string best = null;
            int bestGap = int.MaxValue;
            foreach (var zip in Directory.EnumerateFiles(UnityLibsDir, family + "*.zip"))
            {
                string buildText = Path.GetFileNameWithoutExtension(zip).Substring(family.Length);
                if (!int.TryParse(buildText, out int build)) continue;

                int gap = Math.Abs(currentBuild - build);
                if (gap >= bestGap) continue;
                best = zip;
                bestGap = gap;
            }
            return best;
        }

        private static bool TryDownload(ManualLogSource log, string version, string zipPath)
        {
            string url = string.Format(LibrariesUrl, version);
            string partPath = zipPath + ".part";
            try
            {
                float timeout = DownloadTimeoutSeconds;
                using var client = new HttpClient();
                client.Timeout = TimeSpan.FromSeconds(timeout);

                using var response = client.GetAsync(url).GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode) return false;

                using (var file = File.Create(partPath))
                {
                    response.Content.CopyToAsync(file).GetAwaiter().GetResult();
                }
                if (File.Exists(zipPath)) File.Delete(zipPath);
                File.Move(partPath, zipPath);

                log.LogInfo($"Downloaded Unity {version} base libraries");
                return true;
            }
            catch (Exception e)
            {
                log.LogWarning($"Couldn't download Unity {version} base libraries: {e.Message}");
                if (File.Exists(partPath)) File.Delete(partPath);
                return false;
            }
        }

        private static bool TryExtract(ManualLogSource log, string zipPath)
        {
            try
            {
                foreach (var oldDll in Directory.EnumerateFiles(UnityLibsDir, "*.dll").ToList()) File.Delete(oldDll);

                using var archive = ZipFile.OpenRead(zipPath);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    string target = Path.Combine(UnityLibsDir, entry.Name);
                    entry.ExtractToFile(target, true);
                }
                return HasUnityLibs();
            }
            catch (Exception e)
            {
                log.LogWarning($"Couldn't unpack {Path.GetFileName(zipPath)}: {e.Message}");
                return false;
            }
        }

        // copied every file over, a write blocked on one file left the folder half done
        // private static void SwapIn(ManualLogSource log, string staging)
        // {
        //     Directory.CreateDirectory(InteropDir);
        //     int renamed = 0;
        //     foreach (var old in Directory.EnumerateFiles(InteropDir, "*.dll").ToList())
        //     {
        //         try { File.Delete(old); }
        //         catch
        //         {
        //             try { File.Move(old, old + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".old"); renamed++; }
        //             catch { }
        //         }
        //     }
        //     foreach (var f in Directory.EnumerateFiles(staging))
        //         File.Copy(f, Path.Combine(InteropDir, Path.GetFileName(f)), true);
        //     Directory.Delete(staging, true);
        //     if (renamed > 0) log.LogWarning($"{renamed} old interop files were in use; restart the game once so everything uses the new ones");
        // }

        private static void SwapIn(ManualLogSource log, string staging)
        {
            if (SwapFolders(log, staging)) return;

            log.LogWarning("Couldn't swap the interop folder in one go, copying the files instead");
            Directory.CreateDirectory(InteropDir);
            int renamed = 0;
            foreach (var old in Directory.EnumerateFiles(InteropDir, "*.dll").ToList())
            {
                try { File.Delete(old); }
                catch
                {
                    try { File.Move(old, old + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".old"); renamed++; }
                    catch { }
                }
            }

            var stuck = new List<string>();
            foreach (var file in Directory.EnumerateFiles(staging).ToList())
            {
                string target = Path.Combine(InteropDir, Path.GetFileName(file));
                if (MoveOrCopy(file, target)) continue;
                stuck.Add(Path.GetFileName(file));
            }
            if (stuck.Count > 0)
            {
                throw new IOException($"{stuck.Count} interop files couldn't be put in place ({string.Join(", ", stuck)}); your antivirus may be blocking them");
            }

            TryDelete(log, staging);
            if (renamed > 0) log.LogWarning($"{renamed} old interop files were in use; restart the game once so everything uses the new ones");
        }

        // renames the old folder away and the new one into place, no file gets written again
        private static bool SwapFolders(ManualLogSource log, string staging)
        {
            string parked = null;
            try
            {
                if (Directory.Exists(InteropDir))
                {
                    parked = InteropDir + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                    Directory.Move(InteropDir, parked);
                }
                Directory.Move(staging, InteropDir);
            }
            catch (Exception e) when (IsFileWriteProblem(e))
            {
                log.LogWarning("Interop folder swap: " + e.Message);
                if (parked != null && !Directory.Exists(InteropDir))
                {
                    try { Directory.Move(parked, InteropDir); } catch { }
                }
                return false;
            }

            if (parked != null) TryDelete(log, parked);
            return true;
        }

        private static bool MoveOrCopy(string from, string to)
        {
            try
            {
                if (File.Exists(to)) File.Delete(to);
                File.Move(from, to);
                return true;
            }
            catch { }

            try
            {
                File.Copy(from, to, true);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void CleanupOld()
        {
            try
            {
                string parent = Path.GetDirectoryName(InteropDir);
                string name = Path.GetFileName(InteropDir);
                foreach (var parked in Directory.EnumerateDirectories(parent, name + ".old-*")) { try { Directory.Delete(parked, true); } catch { } }
                if (!Directory.Exists(InteropDir)) return;
                foreach (var f in Directory.EnumerateFiles(InteropDir, "*.old")) { try { File.Delete(f); } catch { } }
            }
            catch { }
        }

        private static void WriteBepInExHash(ManualLogSource log)
        {
            try
            {
                var compute = Manager?.GetMethod("ComputeHash", BindingFlags.Static | BindingFlags.NonPublic);
                if (compute == null) { log.LogWarning("Couldn't find BepInEx's interop hash; it may try to rebuild on the next start"); return; }
                File.WriteAllText(BepInExHashPath, (string)compute.Invoke(null, null));
            }
            catch (Exception e) { log.LogWarning("Couldn't write BepInEx's interop hash: " + (e.InnerException ?? e).Message); }
        }

        private static void WriteProblems(List<string> problems)
        {
            try
            {
                var path = Path.Combine(Paths.BepInExRootPath, "playrooms-patcher.log");
                File.WriteAllLines(path, problems.Count == 0 ? new[] { "No problems." } : problems);
            }
            catch { }
        }

        private static void WriteDummies(ManualLogSource log, List<AsmResolver.DotNet.AssemblyDefinition> assemblies)
        {
            var dir = Path.Combine(Paths.BepInExRootPath, "dummy");
            Directory.CreateDirectory(dir);
            foreach (var a in assemblies)
            {
                try { a.ManifestModule.Write(Path.Combine(dir, a.ManifestModule.Name)); }
                catch (Exception e) { log.LogWarning($"[dummy] {a.Name}: {e.Message}"); }
            }
            log.LogInfo("Dummy assemblies written to " + dir);
        }

        private sealed class Forward : ILogger
        {
            private readonly ManualLogSource _log;
            public Forward(ManualLogSource log) { _log = log; }
            public IDisposable BeginScope<TState>(TState state) => null;
            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => level >= Microsoft.Extensions.Logging.LogLevel.Information;
            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, EventId id, TState state, Exception e, Func<TState, Exception, string> fmt)
            {
                if (!IsEnabled(level)) return;
                string msg = fmt(state, e);
                if (level >= Microsoft.Extensions.Logging.LogLevel.Error) _log.LogError(msg);
                else if (level == Microsoft.Extensions.Logging.LogLevel.Warning) _log.LogWarning(msg);
                else _log.LogDebug(msg);
            }
        }
    }
}
