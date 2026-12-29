using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace HexDesk
{
    // One running process, one immutable pair of databases. Only the next-launch
    // pointer changes when a worker publishes a version or the user rolls back.
    internal static class AkStore
    {
        private const string All = "all", High = "high";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly object Gate = new object();
        private static readonly string[] Tiers = { All, High };
        private static readonly Regex KeyPattern = new Regex(@"\A[0-9]{1,3}\.[0-9]{1,3}-[0-9]{8}-[a-f0-9]{12}\z");
        private static readonly Regex Payload = new Regex(@"\A(all|high)/(assets/book\.bin|arsenal/(arsenal\.dat|item[0-9]{1,4}\.png))\z");
        private static string app, store;
        private static bool isolated;
        private static volatile string status = "数据库尚未初始化";
        private static volatile bool automatic = true, busy, pending;
        private static long last;
        private static Snapshot live;
        private static FileStream lease;

        internal static string Root { get; private set; }
        internal static string Tier { get; private set; }
        internal static string Key { get { return live.Key; } }
        internal static string Patch { get { return live.Patch; } }
        internal static string Date { get { return live.Date; } }
        internal static long Matches { get { return Tier == High ? live.HighCount : live.AllCount; } }
        internal static bool AutoEnabled { get { return automatic; } }
        internal static bool Busy { get { return busy; } }
        internal static string Status { get { return status; } }
        internal static bool Pending { get { return pending; } }
        internal static string SeedRoot(string tier)
        {
            if (tier != All && tier != High) throw new ArgumentOutOfRangeException("tier");
            return Path.Combine(app, "database", tier);
        }

        private sealed class Snapshot
        {
            internal string Path, Key, Patch, Date, Hash;
            internal long AllCount, HighCount;
        }
        // Empty active path denotes the built-in copy. Previous is null when
        // there has not been a publication, or "" when the prior copy was built in.
        private sealed class State
        {
            public string Active { get; set; } = "";
            public string Previous { get; set; }
            public string Tier { get; set; } = All;
            public bool Auto { get; set; } = true;
            public long Last { get; set; }
            public string Skipped { get; set; }
        }
        private static void Require(bool ok)
        {
            if (!ok) throw new InvalidDataException();
        }
        private static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = 1024 * 1024, RecursionLimit = 12 };
        }
        private static void Plain(string path, bool directory)
        {
            var a = File.GetAttributes(path);
            Require((a & FileAttributes.ReparsePoint) == 0 && ((a & FileAttributes.Directory) != 0) == directory);
        }
        private static void Folder(string path)
        {
            Directory.CreateDirectory(path);
            Plain(path, true);
        }
        private static byte[] ReadSmall(string file, int maximum)
        {
            Plain(file, false);
            using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                Require(stream.Length > 0 && stream.Length <= maximum);
                using (var r = new BinaryReader(stream)) return r.ReadBytes((int)stream.Length);
            }
        }
        private static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", ""); }
        private static bool ValidId(string id) { return id == "" || (id != null && KeyPattern.IsMatch(id)); }
        private static State ReadState()
        {
            foreach (string file in new[] { "state.json", "state.bak" })
            {
                try
                {
                    var path = Path.Combine(store, file);
                    if (!File.Exists(path)) continue;
                    var s = Json().Deserialize<State>(Utf8.GetString(ReadSmall(path, 8192)));
                    Require(s != null && ValidId(s.Active) && (s.Previous == null || ValidId(s.Previous)) &&
                        (s.Tier == All || s.Tier == High));
                    return s;
                }
                catch (Exception) { }
            }
            return new State();
        }
        // Readers see a complete old or new record. Settings writers re-read it
        // under this short lock and never overwrite a concurrent publication.
        private static FileStream Take(string name)
        {
            Plain(store, true);
            string file = Path.Combine(store, name + ".lock");
            if (File.Exists(file)) Plain(file, false);
            return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        private static void Save(State s)
        {
            string file = Path.Combine(store, "state.json"), backup = Path.Combine(store, "state.bak");
            string temp = Path.Combine(store, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                byte[] raw = Utf8.GetBytes(Json().Serialize(s));
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(raw, 0, raw.Length);
                    output.Flush(true);
                }
                if (File.Exists(file))
                {
                    Plain(file, false);
                    if (File.Exists(backup)) Plain(backup, false);
                    File.Replace(temp, file, backup);
                }
                else File.Move(temp, file);
                Remember(s);
            }
            finally { try { File.Delete(temp); } catch (IOException) { } }
        }
        private static void Remember(State s)
        {
            automatic = s.Auto;
            Interlocked.Exchange(ref last, s.Last);
        }
        private static bool Due(long ticks)
        {
            long now = DateTime.UtcNow.Ticks;
            return ticks <= 0 || ticks > now || now - ticks >= TimeSpan.TicksPerDay;
        }

        private static long Count(object n)
        {
            Require(n is int || n is long);
            long value = Convert.ToInt64(n);
            Require(value > 0);
            return value;
        }
        private static Snapshot Verify(string path, string expected = null)
        {
            Plain(path, true);
            byte[] raw = ReadSmall(Path.Combine(path, "meta.json"), 256 * 1024);
            Require(raw.Length >= 2 && raw[0] != 0xEF);
            var meta = (Dictionary<string, object>)Json().DeserializeObject(Utf8.GetString(raw));
            Require((string)meta["source"] == "ARAMKit");
            var db = new Snapshot { Path = path, Key = (string)meta["key"], Patch = (string)meta["patch"],
                Date = (string)meta["date"], AllCount = Count(meta["allMatches"]), HighCount = Count(meta["highMatches"]) };
            DateTime stamp;
            Require(db.HighCount <= db.AllCount && KeyPattern.IsMatch(db.Key) && (expected == null || db.Key == expected)
                && DateTime.TryParseExact(db.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out stamp)
                && db.Key.StartsWith(db.Patch + "-" + db.Date.Replace("-", "") + "-", StringComparison.Ordinal));
            var files = (Dictionary<string, object>)meta["files"];
            Require(files.Count >= 6 && files.Count <= 256);
            // Validate each component before descent. Never concatenate an
            // untrusted manifest path into a filesystem read or cleanup request.
            foreach (var f in files)
                Require(Payload.IsMatch(f.Key) && f.Value is string && Regex.IsMatch((string)f.Value, @"\A[0-9a-fA-F]{64}\z"));
            foreach (string tier in Tiers)
                Require(files.ContainsKey(tier + "/assets/book.bin") && files.ContainsKey(tier + "/arsenal/arsenal.dat")
                    && files.Keys.Any(k => k.StartsWith(tier + "/arsenal/item", StringComparison.Ordinal)));
            long total = 0;
            using (var sha = SHA256.Create())
            {
                db.Hash = Hex(sha.ComputeHash(raw));
                Walk(path, "", files, sha, ref total);
            }
            Require(files.Count == 0);
            // Exercise the same readers as the app without replacing Book.current
            // on a running game. The domain loads only the installed executable.
            var domain = AppDomain.CreateDomain("HexDesk data check");
            try
            {
                domain.SetData("folder", path);
                domain.SetData("patch", db.Patch);
                domain.SetData("date", db.Date);
                domain.DoCallBack(TrialLoad);
            }
            finally { AppDomain.Unload(domain); }
            return db;
        }
        private static void Walk(string root, string prefix, Dictionary<string, object> files, SHA256 sha, ref long total)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(root))
            {
                string key = prefix + Path.GetFileName(path);
                if (key == "meta.json") continue;
                if (key == All || key == High || key == "all/assets" || key == "high/assets" ||
                    key == "all/arsenal" || key == "high/arsenal")
                {
                    Plain(path, true);
                    Walk(path, key + "/", files, sha, ref total);
                    continue;
                }
                Require(files.ContainsKey(key));
                Plain(path, false);
                using (var f = File.OpenRead(path))
                {
                    total += f.Length;
                    Require(f.Length > 0 && f.Length <= 64 * 1024 * 1024 && total <= 256 * 1024 * 1024);
                    Require(string.Equals((string)files[key], Hex(sha.ComputeHash(f)), StringComparison.OrdinalIgnoreCase));
                }
                files.Remove(key);
            }
        }
        private static void TrialLoad()
        {
            var domain = AppDomain.CurrentDomain;
            foreach (string tier in Tiers)
            {
                string root = Path.Combine((string)domain.GetData("folder"), tier);
                Book.Load(Path.Combine(root, "assets"));
                Require(Book.Patch == (string)domain.GetData("patch") && Book.Date == (string)domain.GetData("date"));
                string source = Path.Combine(root, "arsenal");
                using (var data = new ArsenalData(source))
                {
                    foreach (var hero in Book.Heroes) Require(data.Select(hero.Id, new int[0]));
                }
                using (var input = new StreamReader(Path.Combine(source, "arsenal.dat"), Utf8))
                {
                    var index = Json().Deserialize<ArsenalData.Index>(input.ReadLine());
                    foreach (var group in index.Equipment.Where(i => i.Sprite >= 0).GroupBy(i => i.Sprite))
                    {
                        using (var image = Image.FromFile(Path.Combine(source, "item" + group.Key.ToString(CultureInfo.InvariantCulture) + ".png")))
                            Require(group.All(i => i.X >= 0 && i.Y >= 0 && i.X <= image.Width - 48 && i.Y <= image.Height - 48));
                    }
                }
            }
        }

        private static string DirectoryFor(string id)
        {
            Require(ValidId(id));
            return id == "" ? Path.Combine(app, "database") : Path.Combine(store, id);
        }
        private static Snapshot Candidate(string id)
        {
            if (id == null) return null;
            try { return Verify(DirectoryFor(id), id == "" ? null : id); }
            catch (Exception) { return null; }
        }
        private static string Id(Snapshot db)
        {
            return db.Path == DirectoryFor("") ? "" : db.Key;
        }
        private static Snapshot Choose(State s)
        {
            Snapshot db = Candidate(s.Active);
            if (db == null && s.Previous != s.Active) db = Candidate(s.Previous);
            if (db == null && s.Active != "" && s.Previous != "") db = Candidate("");
            if (db == null) throw new InvalidDataException("没有可用的 ARAMKit 双分段数据库，请修复本机安装。");
            return db;
        }

        internal static void Initialize(string appRoot, bool checkOnly)
        {
            lock (Gate)
            {
                if (busy) throw new InvalidOperationException("数据检查尚未结束。");
                if (lease != null) { lease.Dispose(); lease = null; }
                app = Path.GetFullPath(appRoot);
                isolated = checkOnly;
                pending = false;
                store = null;
                State state = new State();
                if (!isolated)
                {
                    try
                    {
                        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                        Require(Path.IsPathRooted(local));
                        string parent = Path.Combine(local, "HexDesk");
                        Folder(parent);
                        store = Path.Combine(parent, "ARAMKit");
                        Folder(store);
                        state = ReadState();
                    }
                    catch (Exception) { store = null; }
                }
                Remember(state);
                Tier = state.Tier;
                live = Choose(state);
                if (Id(live) != "")
                {
                    try { lease = File.OpenRead(Path.Combine(live.Path, "meta.json")); }
                    catch (IOException) { live = Choose(new State()); }
                }
                Root = Path.Combine(live.Path, Tier);
                status = Id(live) != state.Active ? "所选版本校验失败，已回退至可用数据库。" :
                    !isolated && store == null ? "无法访问本机更新目录，已使用内置数据。" :
                    Id(live) == "" ? "正在使用内置 ARAMKit 数据。" : "本机 ARAMKit 数据已校验。";
                if (!isolated && Python() == null) status += " 未找到可信的 Python 3，离线数据可用。";
            }
        }

        private static bool Setting(Action<State> edit)
        {
            if (isolated || store == null) return false;
            try
            {
                using (Take("state"))
                {
                    State s = ReadState();
                    edit(s);
                    Save(s);
                }
                return true;
            }
            catch (Exception) { status = "暂时无法保存数据设置，请稍后重试。"; return false; }
        }
        internal static bool SetAuto(bool enabled) { return Setting(s => s.Auto = enabled); }
        internal static bool SetTier(string tier)
        {
            return (tier == All || tier == High) && Setting(s => s.Tier = tier);
        }

        private static string NormalizeDir(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string raw = path.Trim().Trim('"');
            if (raw.Length == 0 || !Path.IsPathRooted(raw) || raw.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            string full = Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full.Length >= 2 && full[1] == ':' ? full : null;
        }
        private static bool Under(string dir, string root)
        {
            string baseDir = NormalizeDir(root);
            if (baseDir == null) return false;
            return string.Equals(dir, baseDir, StringComparison.OrdinalIgnoreCase) ||
                dir.StartsWith(baseDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        private static bool SafeExternalDir(string dir)
        {
            string cwd = NormalizeDir(Environment.CurrentDirectory);
            if (cwd != null && string.Equals(dir, cwd, StringComparison.OrdinalIgnoreCase)) return false;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var blocked = new[] {
                app,
                store,
                Path.GetTempPath(),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                string.IsNullOrEmpty(profile) ? null : Path.Combine(profile, "Downloads"),
                string.IsNullOrEmpty(local) ? null : Path.Combine(local, "Microsoft", "WindowsApps")
            };
            if (blocked.Any(b => Under(dir, b))) return false;
            string walk = dir;
            string root = Path.GetPathRoot(dir);
            while (!string.IsNullOrEmpty(walk) && !string.Equals(walk, root, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(walk + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase))
            {
                if ((File.GetAttributes(walk) & FileAttributes.ReparsePoint) != 0) return false;
                walk = Path.GetDirectoryName(walk);
            }
            return true;
        }
        private static string TrustedPython(string rawDir, int? expectedMinor, bool external)
        {
            try
            {
                string dir = NormalizeDir(rawDir);
                if (dir == null || !Directory.Exists(dir)) return null;
                if (external && !SafeExternalDir(dir)) return null;
                string exe = Path.Combine(dir, "python.exe");
                string stdlib = Path.Combine(dir, "Lib", "os.py");
                if (!File.Exists(exe) || !File.Exists(stdlib)) return null;
                Plain(dir, true);
                Plain(exe, false);
                Plain(stdlib, false);
                var version = FileVersionInfo.GetVersionInfo(exe);
                int v = version.FileMinorPart;
                if (version.CompanyName != "Python Software Foundation" || version.ProductName != "Python" ||
                    version.FileMajorPart != 3 || (expectedMinor.HasValue ? v != expectedMinor.Value : (v < 10 || v > 19)))
                    return null;
                string dll = Path.Combine(dir, "python3" + v + ".dll");
                if (!File.Exists(dll)) return null;
                Plain(dll, false);
                return exe;
            }
            catch (Exception) { return null; }
        }

        // Prefer conventional CPython installations, then fall back to a validated
        // HEXDESK_PYTHON override or PATH entry (excluding CWD, temp, downloads,
        // app aliases and reparse points).
        private static string Python()
        {
            try
            {
                var bases = new[] {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python"),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Path.GetPathRoot(Environment.SystemDirectory)
                };
                foreach (string root in bases)
                {
                    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                    for (int v = 19; v >= 9; --v)
                    {
                        string hit = TrustedPython(Path.Combine(root, "Python3" + v), v, false);
                        if (hit != null) return hit;
                    }
                }
                string custom = Environment.GetEnvironmentVariable("HEXDESK_PYTHON");
                if (!string.IsNullOrWhiteSpace(custom))
                {
                    string trimmed = custom.Trim().Trim('"');
                    string candidateDir = trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ?
                        Path.GetDirectoryName(trimmed) : trimmed;
                    string hit = TrustedPython(candidateDir, null, true);
                    if (hit != null) return hit;
                }
                string pathEnv = Environment.GetEnvironmentVariable("PATH");
                if (!string.IsNullOrEmpty(pathEnv))
                {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string entry in pathEnv.Split(Path.PathSeparator))
                    {
                        string dir = NormalizeDir(entry);
                        if (dir == null || !seen.Add(dir)) continue;
                        string hit = TrustedPython(dir, null, true);
                        if (hit != null) return hit;
                    }
                }
            }
            catch (Exception) { }
            return null;
        }

        // Verify the exact installed scripts and manifest against this build.
        // Never consult cached or downloaded Python modules.
        internal static bool VerifyUpdater(string root)
        {
            Plain(root,true);
            string[] names={"akarsenal.py","akbook.py","akgear.py","aknet.py","sync.py","catalog.json"};
            if(Directory.GetFileSystemEntries(root).Length!=names.Length+1)return false;
            Plain(Path.Combine(root,"catalog"),true);
            using(var expected=typeof(AkStore).Assembly.GetManifestResourceStream("HexDesk.Updater"))
            using(var sha=SHA256.Create())
            {
                if(expected==null || expected.Length!=32*names.Length)return false;
                foreach(string name in names)
                {
                    string path=Path.Combine(root,name);
                    Plain(path,false);
                    using(var file=File.OpenRead(path))
                    {
                        if(file.Length==0 || file.Length>1000000)return false;
                        foreach(byte b in sha.ComputeHash(file))if(expected.ReadByte()!=b)return false;
                    }
                }
            }
            return true;
        }

        private static int Run(string exe, string dest, string current)
        {
            string folder = Path.Combine(app, "updater");
            string script = Path.Combine(folder, "sync.py");
            Require(VerifyUpdater(folder));
            Require(Path.IsPathRooted(exe) && Path.IsPathRooted(dest) && !Directory.Exists(dest));
            Require(current == null || KeyPattern.IsMatch(current));
            var start = new ProcessStartInfo {
                FileName = exe, WorkingDirectory = folder,
                Arguments = "-I -B \"" + script + "\" --dest \"" + dest + "\"" +
                    (current == null ? "" : " --current \"" + current + "\""),
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
            };
            start.EnvironmentVariables["PATH"] = Path.GetDirectoryName(exe) + ";" + Environment.SystemDirectory;
            using (var proc = Process.Start(start))
            {
                EventHandler stop = (sender, args) => Stop(proc);
                AppDomain.CurrentDomain.ProcessExit += stop;
                try
                {
                    proc.StandardInput.Close();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    int timeout = 30 * 60 * 1000;
                    if (!proc.WaitForExit(timeout)) throw new TimeoutException();
                    return proc.ExitCode;
                }
                finally
                {
                    Stop(proc);
                    AppDomain.CurrentDomain.ProcessExit -= stop;
                }
            }
        }
        private static void Stop(Process child)
        {
            try { if (!child.HasExited) { child.Kill(); child.WaitForExit(3000); } }
            catch (Exception) { }
        }
        private static void RemoveTree(string folder, int depth = 0)
        {
            Require(depth < 8);
            Plain(folder, true);
            foreach (string child in Directory.EnumerateFileSystemEntries(folder))
            {
                var flags = File.GetAttributes(child);
                if ((flags & FileAttributes.ReparsePoint) != 0) continue;
                if ((flags & FileAttributes.Directory) != 0) RemoveTree(child, depth + 1);
                else File.Delete(child);
            }
            Directory.Delete(folder);
        }
        private static void Discard(string folder)
        {
            try { if (Directory.Exists(folder)) RemoveTree(folder); } catch (Exception) { }
        }
        // Delete only the version explicitly displaced from the previous slot.
        // Another running app pins its manifest, so that tree remains readable.
        private static void Retire(string id, State next)
        {
            if (string.IsNullOrEmpty(id) || id == next.Active || id == next.Previous) return;
            try
            {
                var folder = DirectoryFor(id);
                Plain(folder, true);
                string meta = Path.Combine(folder, "meta.json");
                Plain(meta, false);
                using (File.Open(meta, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                string old = Path.Combine(store, "retired-" + Guid.NewGuid().ToString("N"));
                Directory.Move(folder, old);
                Discard(old);
            }
            catch (Exception) { }
        }
        private static bool Older(Snapshot next, Snapshot current)
        {
            int byPatch = new Version(next.Patch).CompareTo(new Version(current.Patch));
            return byPatch < 0 || (byPatch == 0 && string.CompareOrdinal(next.Date, current.Date) < 0);
        }

        internal static bool Check(bool manual)
        {
            lock (Gate)
            {
                if (busy || isolated || store == null || (!manual && (!automatic || !Due(Interlocked.Read(ref last)))))
                    return false;
                FileStream token;
                try { token = Take("update"); }
                catch (Exception) { status = "更新目录正忙或不可写，请稍后重试。"; return false; }
                try
                {
                    using (Take("state"))
                    {
                        State s = ReadState();
                        Remember(s);
                        if (!manual && (!s.Auto || !Due(s.Last))) { token.Dispose(); return false; }
                    }
                    busy = true;
                    status = "正在检查 ARAMKit 数据更新…";
                    new Thread(() => Work(token, manual)) { IsBackground = true, Name = "ARAMKit update" }.Start();
                    return true;
                }
                catch (Exception)
                {
                    token.Dispose();
                    busy = false;
                    status = "无法启动更新，请检查本机更新目录。";
                    return false;
                }
            }
        }
        private static void Work(FileStream token, bool manual)
        {
            string staging = Path.Combine(store, "incoming-" + Guid.NewGuid().ToString("N"));
            try
            {
                State start;
                using (Take("state"))
                {
                    start = ReadState();
                    if (!manual && (!start.Auto || !Due(start.Last)))
                    {
                        status = "本次无需自动检查。";
                        return;
                    }
                    start.Last = DateTime.UtcNow.Ticks;
                    Save(start);
                }
                string exe = Python();
                if (exe == null) { status = "未找到可信的 Python 3，保留现有离线数据。"; return; }
                Snapshot current;
                try { current = Choose(start); }
                catch (InvalidDataException) { current = null; }
                pending = current != null && current.Key != live.Key;
                // Let the index short-circuit a release deliberately rolled back.
                // Never compare the opaque hash suffix to infer release order.
                string probe = current == null ? null : current.Key;
                bool skipping = false;
                if (!manual && current != null && Id(current) == start.Active &&
                    !string.IsNullOrEmpty(start.Skipped) && start.Skipped == start.Previous)
                {
                    var skipped = Candidate(start.Skipped);
                    if (skipped != null && Older(current, skipped))
                    {
                        probe = skipped.Key;
                        skipping = true;
                    }
                }
                int result = Run(exe, staging, probe);
                if (result == 10)
                {
                    Require(current != null);
                    status = skipping ? (pending ? "已保留手动回滚的版本，下次启动生效。" : "已保留手动回滚的版本。") :
                        pending ? "最新数据库已就绪，下次启动生效。" : "数据已是最新版本。";
                    return;
                }
                if (result != 0) { status = "同步未完成，请检查网络或稍后重试。现有数据不变。"; return; }
                status = "正在校验全分段和高分段数据…";
                Snapshot next = Verify(staging);
                if (Older(next, current ?? live)) { status = "更新数据较旧，已保留现有版本。"; return; }
                if (current != null && next.Key == current.Key) { status = "数据版本未变化。"; return; }
                if (!manual && current != null && next.Key == start.Skipped) { status = "已保留手动回滚的版本。"; return; }

                string target = DirectoryFor(next.Key);
                if (Directory.Exists(target))
                {
                    var existing = Candidate(next.Key);
                    if (existing == null)
                    {
                        // Do not disturb a different instance reading the same version.
                        Plain(target, true);
                        string manifest = Path.Combine(target, "meta.json");
                        if (File.Exists(manifest))
                        {
                            Plain(manifest, false);
                            using (File.Open(manifest, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                        }
                        string bad = Path.Combine(store, "invalid-" + Guid.NewGuid().ToString("N"));
                        Directory.Move(target, bad);
                        Discard(bad);
                    }
                    else Require(existing.Hash == next.Hash);
                }
                if (!Directory.Exists(target)) Directory.Move(staging, target);
                State s;
                string retired;
                using (Take("state"))
                {
                    s = ReadState();
                    Require(s.Active == start.Active);
                    retired = s.Previous;
                    s.Previous = current == null ? null : Id(current);
                    s.Active = next.Key;
                    s.Skipped = null;
                    Save(s);
                }
                pending = next.Key != live.Key;
                status = pending ? "双分段校验通过，下次启动生效。" : "当前数据库已就绪。";
                Retire(retired, s);
            }
            catch (TimeoutException) { status = "同步超时，已保留现有数据库。"; }
            catch (FileNotFoundException) { status = "同步组件或数据文件缺失，已保留现有数据库。"; }
            catch (Exception) { status = "更新校验或保存失败，已保留现有数据库。"; }
            finally
            {
                Discard(staging);
                token.Dispose();
                busy = false;
            }
        }
        // The built-in slot is stored as "", never as its displayed key. Resolve
        // it from the verified manifest for both preview and commit.
        private static Snapshot RollbackTarget(State s)
        {
            if (s.Previous == null || s.Active == s.Previous) return null;
            Snapshot target = Candidate(s.Previous);
            if (target == null) return null;
            // After startup fallback the previous slot may already be the only
            // working version. Do not offer that same copy as a second version.
            string activeKey = s.Active;
            if (s.Active == "" || (!pending && target.Key == live.Key))
            {
                var active = Candidate(s.Active);
                if (active == null && !pending && target.Key == live.Key) return null;
                activeKey = active?.Key;
            }
            return target.Key == activeKey ? null : target;
        }

        // Worker thread only. No UI gate or update lock during the trial reads.
        // A concurrent publication invalidates this preview, never the active book.
        internal static string PreviousKey()
        {
            if (isolated || store == null || busy) return null;
            try
            {
                Plain(store, true);
                var s = ReadState();
                Snapshot prior = RollbackTarget(s);
                if (prior == null || busy) return null;
                using (Take("update"))
                {
                    State fresh = ReadState();
                    return fresh.Active == s.Active && fresh.Previous == s.Previous ? prior.Key : null;
                }
            }
            catch (Exception) { return null; }
        }

        internal static bool Rollback() { return CommitRollback(null); }
        internal static bool Rollback(string expectedKey)
        {
            return expectedKey != null && KeyPattern.IsMatch(expectedKey) && CommitRollback(expectedKey);
        }

        private static bool CommitRollback(string expectedKey)
        {
            lock (Gate)
            {
                if (isolated || store == null || busy) return false;
                busy = true;
            }
            try
            {
                using (Take("update"))
                {
                    var s = ReadState();
                    Snapshot prior = RollbackTarget(s);
                    if (prior == null)
                    {
                        status = "没有可回滚的完整数据库。";
                        return false;
                    }
                    using (Take("state"))
                    {
                        State fresh = ReadState();
                        if (fresh.Active != s.Active || fresh.Previous != s.Previous ||
                            (expectedKey != null && prior.Key != expectedKey))
                        {
                            status = "可用版本已变化，请刷新后重试。";
                            return false;
                        }
                        fresh.Active = s.Previous;
                        fresh.Previous = s.Active;
                        fresh.Skipped = s.Active;
                        fresh.Last = DateTime.UtcNow.Ticks;
                        Save(fresh);
                    }
                    bool undo = pending && prior.Key == live.Key;
                    pending = prior.Key != live.Key;
                    status = pending ? "已回滚，下次启动生效。" :
                        undo ? "已撤销待生效的数据版本。" : "已恢复当前版本。";
                    return true;
                }
            }
            catch (Exception) { status = "无法回滚，请稍后重试。"; return false; }
            finally { busy = false; }
        }
    }
}
