using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FHUCDownloader;

/// <summary>Developer checks run from the command line (no visible window, nothing clicked).</summary>
static class DevChecks
{
    /// <summary>Extracts an FHU package with the app's own extractor and writes a report.</summary>
    public static int TestInstall(string archive, string dir)
    {
        var log = Path.Combine(dir, "_test_install.txt");
        Directory.CreateDirectory(dir);
        try
        {
            var last = -1;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            FhuInstaller.InstallAsync(archive, dir, new SyncProgress(p =>
            {
                var pct = (int)(p.Fraction * 100);
                if (pct / 10 != last / 10) { last = pct; File.AppendAllText(log, $"{pct}% {p.File}\n"); }
            })).GetAwaiter().GetResult();
            File.AppendAllText(log, $"OK in {sw.Elapsed.TotalSeconds:0} s\n");
            return 0;
        }
        catch (Exception ex)
        {
            File.AppendAllText(log, "FAILED: " + ex + "\n");
            return 1;
        }
    }

    /// <summary>
    /// Resume test (anonymous session, like the command-line tool): download one file, stop it
    /// part way, resume, and compare the file's SHA-1 with the manifest. Then run once more to
    /// check that a finished file is skipped.
    /// </summary>
    public static int TestResume(string dir, string file)
    {
        var log = Path.Combine(dir, "_test_resume.txt");
        Directory.CreateDirectory(dir);
        void L(string s) { File.AppendAllText(log, $"[{DateTime.Now:HH:mm:ss}] {s}\n"); }
        try
        {
            SteamEngine.Init();
            if (!DepotDownloader.ContentDownloader.InitializeSteam3(null, null)) { L("sign-in failed"); return 1; }
            SteamEngine.OnlyFile = file;
            var size = SteamEngine.FileSizes[file];
            var target = Path.Combine(dir, file);

            // 1) start, stop at ~40 %
            using (var cts = new CancellationTokenSource())
            {
                var t = SteamEngine.DownloadAsync(dir, false, cts.Token);
                while (!t.IsCompleted && SteamEngine.SizeDone < (long)(size * 0.4)) Thread.Sleep(50);
                cts.Cancel();
                var r1 = t.GetAwaiter().GetResult();
                L($"run 1: {r1.Result} at {SteamEngine.SizeDone}/{size} bytes; file on disk {new FileInfo(target).Length} bytes");
            }
            var journal = Path.Combine(dir, ".DepotDownloader", $"fhu_done_{SteamEngine.ManifestId}.txt");
            L("journal has file after stop: " + (File.Exists(journal) && File.ReadAllText(journal).Contains(file)));
            // the pause has to let go of the half-written file right away (not whenever .NET happens to clean up),
            // or a Resume in the same run can't open it ("being used by another process")
            bool free;
            try { using (File.Open(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) free = true; }
            catch (IOException) { free = false; }
            L("file closed right after the pause: " + free);

            // 2) resume
            var r2 = SteamEngine.DownloadAsync(dir, false, CancellationToken.None).GetAwaiter().GetResult();
            L($"run 2: {r2.Result} {r2.Error} ({SteamEngine.NetBytes} network bytes in total)");

            // 3) hash check against the manifest
            var m = SteamKit2.DepotManifest.LoadFromFile(SteamEngine.ManifestPath);
            m.DecryptFilenames(DepotDownloader.DepotKeyStore.Get(SteamEngine.DepotId));
            var want = m.Files.First(f => f.FileName.Equals(file, StringComparison.OrdinalIgnoreCase)).FileHash;
            using (var fs = File.OpenRead(target))
            {
                var got = System.Security.Cryptography.SHA1.HashData(fs);
                L("SHA-1 matches manifest: " + got.AsSpan().SequenceEqual(want));
            }

            // 4) once more: should skip the finished file
            var before = SteamEngine.NetBytes;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r3 = SteamEngine.DownloadAsync(dir, false, CancellationToken.None).GetAwaiter().GetResult();
            L($"run 3: {r3.Result} in {sw.Elapsed.TotalSeconds:0.0} s, {SteamEngine.NetBytes - before} new network bytes");
            SteamEngine.Disconnect();
            return 0;
        }
        catch (Exception ex)
        {
            L("FAILED: " + ex);
            return 1;
        }
    }

    // ================================================================= Unchained folder sharing a retail install (LinkedInstall)

    static string Sha(string path)
    {
        if (!File.Exists(path)) return "(missing)";
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(fs))[..12];
    }

    /// <summary>
    /// The linked Unchained folder for real (anonymous Steam session), on copies of real retail files from E:'s Steam
    /// library: a changed small file (copied), a changed .forge (shared, then rebuilt), two unchanged .forge (stay
    /// shared). The retail files must never change; then Steam "replaces" one shared file and "patches" another in place,
    /// and a Repair. Last, "Remove Unchained from this folder" on a made-up in-place install. Writes _test_linked.txt.
    /// </summary>
    public static int TestLinked(string root, string retailLibrary)
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        var log = Path.Combine(root, "_test_linked.txt");
        var fails = 0;
        void L(string s) => File.AppendAllText(log, $"[{DateTime.Now:HH:mm:ss}] {s}\n");
        void Check(string what, bool ok) { L((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
        try
        {
            SteamEngine.Init();
            if (!DepotDownloader.ContentDownloader.InitializeSteam3(null, null)) { L("sign-in failed"); return 1; }
            var m = SteamKit2.DepotManifest.LoadFromFile(SteamEngine.ManifestPath);
            m.DecryptFilenames(DepotDownloader.DepotKeyStore.Get(SteamEngine.DepotId));
            string Want(string n) => Convert.ToHexString(m.Files.First(x => x.FileName.Equals(n, StringComparison.OrdinalIgnoreCase)).FileHash)[..12];

            const string small = "ForHonor.bin", changed = "gamedatapc_00.forge",
                same1 = "gameassetpc_00_ac_sound_de.forge", same2 = "gameassetpc_00_ac_sound_es.forge";
            var files = new[] { small, changed, same1, same2 };
            var retail = Path.Combine(root, "common", "For Honor");
            var twin = LinkedInstall.DefaultFolder(retail);
            // the ones that library doesn't have (it's in another language, or already 70.737) come from Steam
            var missing = files.Where(n => !File.Exists(Path.Combine(retailLibrary, n))).ToList();
            var library = Path.Combine(root, "library");
            if (missing.Count > 0)
            {
                SteamEngine.OnlyFiles = new HashSet<string>(missing, StringComparer.OrdinalIgnoreCase);
                var r0 = SteamEngine.DownloadAsync(library, false, CancellationToken.None).GetAwaiter().GetResult();
                SteamEngine.OnlyFiles = null;
                L($"downloaded first: {string.Join(", ", missing)}: {r0.Result} {r0.Error}");
            }
            foreach (var n in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(retail, n))!);
                File.Copy(Path.Combine(missing.Contains(n) ? library : retailLibrary, n), Path.Combine(retail, n));
                // as in another build
                if (n is small or changed)
                {
                    using var fs = new FileStream(Path.Combine(retail, n), FileMode.Open);
                    fs.Seek(1000, SeekOrigin.Begin);
                    fs.Write("another build"u8);
                }
            }
            var before = files.ToDictionary(n => n, n => Sha(Path.Combine(retail, n)));
            L($"retail {string.Join(", ", files.Select(n => $"{n} {before[n]}"))}");
            Check("can share there", LinkedInstall.CannotLink(retail, twin) == null);

            L("== set up the Unchained folder");
            SteamEngine.OnlyFiles = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            LinkedInstall.Create(retail, twin);
            var r1 = SteamEngine.DownloadAsync(twin, false, CancellationToken.None).GetAwaiter().GetResult();
            L($"download: {r1.Result} {r1.Error} ({SteamEngine.NetBytes} network bytes)");
            foreach (var n in files) Check($"Unchained {n} is build 70.737", Sha(Path.Combine(twin, n)) == Want(n));
            foreach (var n in files) Check($"retail {n} untouched", Sha(Path.Combine(retail, n)) == before[n]);
            Check($"{changed} is the Unchained folder's own now", !LinkedInstall.SameFile(Path.Combine(twin, changed), Path.Combine(retail, changed)));
            Check($"{same1} and {same2} still shared", LinkedInstall.SameFile(Path.Combine(twin, same1), Path.Combine(retail, same1)) &&
                                                     LinkedInstall.SameFile(Path.Combine(twin, same2), Path.Combine(retail, same2)));
            Check("nothing to repair", LinkedInstall.ChangedShared(twin).Count == 0);

            L("== Steam replaces a shared file with a new one (an update that writes a new file)");
            var r = Path.Combine(retail, same1);
            var bytes = File.ReadAllBytes(r);
            bytes[^1] ^= 0x5A;
            File.Delete(r);
            File.WriteAllBytes(r, bytes);
            Check("Unchained keeps the 70.737 version", Sha(Path.Combine(twin, same1)) == Want(same1));
            Check("nothing to repair", LinkedInstall.ChangedShared(twin).Count == 0);

            L("== Steam patches a shared file in place");
            var r2 = Path.Combine(retail, same2);
            using (var fs = new FileStream(r2, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                fs.Seek(-1, SeekOrigin.End);
                var b = fs.ReadByte();
                fs.Seek(-1, SeekOrigin.End);
                fs.WriteByte((byte)(b ^ 0x5A));
            }
            File.SetLastWriteTimeUtc(r2, DateTime.UtcNow);
            var patched = Sha(r2);
            var changedNow = LinkedInstall.ChangedShared(twin);
            Check($"noticed: {string.Join(", ", changedNow)}", changedNow.Count == 1 && changedNow[0].Equals(same2, StringComparison.OrdinalIgnoreCase));

            L("== Repair");
            SteamEngine.ForgetDone(twin, changedNow);
            SteamEngine.OnlyFiles = new HashSet<string>(changedNow, StringComparer.OrdinalIgnoreCase);
            var r3 = SteamEngine.DownloadAsync(twin, false, CancellationToken.None).GetAwaiter().GetResult();
            L($"repair: {r3.Result} {r3.Error}");
            Check($"Unchained {same2} is build 70.737 again", Sha(Path.Combine(twin, same2)) == Want(same2));
            Check($"retail {same2} keeps Steam's version", Sha(r2) == patched);
            Check("its own file now", !LinkedInstall.SameFile(Path.Combine(twin, same2), r2));
            Check("nothing left to repair", LinkedInstall.ChangedShared(twin).Count == 0);
            SteamEngine.OnlyFiles = null;
            SteamEngine.Disconnect();

            L("== Remove Unchained from a folder patched in place (an older version of this app)");
            var old = Path.Combine(root, "common", "Old For Honor");
            foreach (var (rel, text) in new[]
                     {
                         ("forhonor.exe", "retail exe"), ("version.dll", "fhu"), (@"FHUnchained\launch_offline.bat", "fhu"),
                         (@"FHUnchained\saves\slot1.sav", "my save"), (@"EKShaders\ekaafilter.fx", "fhu"),
                         (@"Helix\online_capture\configs\midi\Platform M+ V2.05.json", "fhu"), (@".DepotDownloader\x", "state"),
                     })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(old, rel))!);
                File.WriteAllText(Path.Combine(old, rel), text);
            }
            var dest = old + " (Unchained files)";
            FhuInstaller.MoveOut(old, dest);
            var left = Directory.EnumerateFileSystemEntries(old, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(old, p)).ToList();
            Check("only the game's own file is left: " + string.Join(", ", left), left.SequenceEqual(new[] { "forhonor.exe" }));
            Check("save moved, not deleted", File.ReadAllText(Path.Combine(dest, @"FHUnchained\saves\slot1.sav")) == "my save");
            Check("version.dll moved", File.Exists(Path.Combine(dest, "version.dll")));
        }
        catch (Exception ex)
        {
            L("EXCEPTION " + ex);
            fails++;
        }
        L(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
        return fails == 0 ? 0 : 1;
    }
    /// <summary>
    /// A folder patched directly (DirectInstall), for real (anonymous Steam session): a made-up copy of a newer build from a
    /// few real 70.737 files (gameDir, only read), and a small package (archive). Set up, cancelled half way, updated by the
    /// game, repaired (also interrupted), undone (also with a file in use), without the undo. Every time each file of the
    /// folder has to be what it should, and a folder that shares a file with it must not change. Writes _test_direct.txt.
    /// </summary>
    public static int TestDirect(string root, string gameDir, string archive)
    {
        if (Directory.Exists(root))
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
        Directory.CreateDirectory(root);
        var log = Path.Combine(root, "_test_direct.txt");
        var fails = 0;
        void L(string s) => File.AppendAllText(log, $"[{DateTime.Now:HH:mm:ss}] {s}\n");
        void Check(string what, bool ok) { L((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
        try
        {
            SteamEngine.Init();
            if (!DepotDownloader.ContentDownloader.InitializeSteam3(null, null)) { L("sign-in failed"); return 1; }
            var m = SteamKit2.DepotManifest.LoadFromFile(SteamEngine.ManifestPath);
            m.DecryptFilenames(DepotDownloader.DepotKeyStore.Get(SteamEngine.DepotId));
            string Want(string n) => Convert.ToHexString(m.Files.First(x => x.FileName.Equals(n, StringComparison.OrdinalIgnoreCase)).FileHash)[..12];

            const string small = "ForHonor.bin", changed = "gamedatapc_00.forge", same = "gameassetpc_01_bb.forge", only = @"Videos\blackscreen_60s.bik",
                loader = "upc_r2_loader64.dll", extra = "gameassetpc_00_cq.forge", extraVideo = @"Videos\ubisoft.webm";
            var files = new[] { small, changed, same, only, loader };
            var n = 0;
            // a copy of a newer build: two files differ, one is only in 70.737, two are only in the newer one, some are the player's
            (string Dir, string Other, Dictionary<string, string> Before) Make()
            {
                var d = Path.Combine(root, $"game{++n}");
                var other = Path.Combine(root, $"other{n}");
                Directory.CreateDirectory(Path.Combine(d, "Videos"));
                Directory.CreateDirectory(other);
                foreach (var f in new[] { small, changed, same }) File.Copy(Path.Combine(gameDir, f), Path.Combine(d, f));
                foreach (var f in new[] { small, changed })
                {
                    using var fs = new FileStream(Path.Combine(d, f), FileMode.Open);
                    fs.Seek(1000, SeekOrigin.Begin);
                    fs.Write("a newer build"u8);
                    fs.SetLength(fs.Length + 77);
                }
                File.WriteAllText(Path.Combine(d, "ForHonor.exe"), "newer exe");
                File.WriteAllText(Path.Combine(d, loader), "newer loader");
                File.WriteAllText(Path.Combine(d, extra), "newer data");
                File.WriteAllText(Path.Combine(d, extraVideo), "newer video");
                File.WriteAllText(Path.Combine(d, "uplay_r2.ini"), "the player's own");
                File.WriteAllText(Path.Combine(d, "my notes.txt"), "mine");
                File.SetAttributes(Path.Combine(d, small), FileAttributes.ReadOnly);
                // a file this folder shares with another one: it must never change there
                Link(Path.Combine(other, changed), Path.Combine(d, changed));
                return (d, other, Snapshot(d));
            }
            Dictionary<string, string> Snapshot(string d) => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)
                .ToDictionary(p => Path.GetRelativePath(d, p), Sha, StringComparer.OrdinalIgnoreCase);
            string Difference(Dictionary<string, string> a, Dictionary<string, string> b) => string.Join(", ",
                a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase).Where(k => a.GetValueOrDefault(k) != b.GetValueOrDefault(k)));
            void Download(string d, IEnumerable<string> what)
            {
                SteamEngine.OnlyFiles = new HashSet<string>(what, StringComparer.OrdinalIgnoreCase);
                var r = SteamEngine.DownloadAsync(d, false, CancellationToken.None).GetAwaiter().GetResult();
                SteamEngine.OnlyFiles = null;
                Check($"download: {r.Result} {r.Error}", r.Result == SteamEngine.Result.Done);
            }
            void Patch(string d)
            {
                FhuInstaller.InstallAsync(archive, d, new SyncProgress(_ => { })).GetAwaiter().GetResult();
                DirectInstall.Completed(d);
            }
            void Ready(string d)
            {
                foreach (var f in files.Where(f => f != loader)) Check($"{f} is build 70.737", Sha(Path.Combine(d, f)) == Want(f));
                Check("the newer build's data is out of the way", !File.Exists(Path.Combine(d, extra)) && !File.Exists(Path.Combine(d, extraVideo)));
                Check("the patch is in", FhuInstaller.IsInstalled(d) && File.ReadAllText(Path.Combine(d, loader)) == "patch loader" && File.ReadAllText(Path.Combine(d, "uplay_r2.ini")).Contains("FHUnchained"));
                Check("the player's own file is there", File.ReadAllText(Path.Combine(d, "my notes.txt")) == "mine");
                Check("nothing to repair", DirectInstall.Changed(d).Count == 0);
            }

            L("== set up, played, undone");
            var (dir, other, before) = Make();
            DirectInstall.Create(dir, undo: true);
            Check("nothing changed by beginning", Difference(before, Snapshot(dir)) == @".unchained-original\info.json");
            Download(dir, files);
            Patch(dir);
            Ready(dir);
            Check("the folder that shares a file didn't change", Sha(Path.Combine(other, changed)) == before[changed]);
            Check("can be undone", DirectInstall.CanUndo(dir) && DirectInstall.IsComplete(dir));
            File.WriteAllText(Path.Combine(dir, @"FHUnchained\save.txt"), "my save");
            Patch(dir); // "Reinstall patch"
            Ready(dir);
            var dest = dir + " (Unchained files)";
            Check("undo: whole", DirectInstall.Undo(dir, dest));
            Check("exactly as before: " + Difference(before, Snapshot(dir)), Difference(before, Snapshot(dir)) == "");
            Check("the save is kept", File.ReadAllText(Path.Combine(dest, @"FHUnchained\save.txt")) == "my save");
            Check("nothing of ours is left", !DirectInstall.IsDirect(dir) && !SteamEngine.HasStarted(dir) && !FhuInstaller.IsInstalled(dir));

            L("== and once more in the same folder, cancelled before the patch");
            DirectInstall.Create(dir, undo: false);
            Download(dir, files);
            Check("can be undone, also without the undo ticked", DirectInstall.CanUndo(dir));
            Check("undo: whole", DirectInstall.Undo(dir, dest));
            Check("exactly as before: " + Difference(before, Snapshot(dir)), Difference(before, Snapshot(dir)) == "");

            L("== cancelled in the middle of a file (the app closed, a power cut), then gone on with");
            (dir, other, before) = Make();
            DirectInstall.Create(dir, undo: true);
            var kept = DirectInstall.Keeper(dir)(changed, Path.Combine(dir, changed));
            Check("the original is moved, not copied over", kept != null && Sha(kept) == before[changed]);
            File.WriteAllText(Path.Combine(dir, changed), "half a file");
            Download(dir, files);
            Patch(dir);
            Ready(dir);
            Check("the folder that shares a file didn't change", Sha(Path.Combine(other, changed)) == before[changed]);

            L("== the game is updated");
            File.Delete(Path.Combine(dir, changed));
            File.WriteAllText(Path.Combine(dir, changed), "the newest official version");
            File.WriteAllText(Path.Combine(dir, extra), "newer data again");
            var now = DirectInstall.Changed(dir);
            Check("noticed: " + string.Join(", ", now), now.Count == 2 && now.Contains(changed) && now.Contains(extra));
            L("== a repair that's interrupted in the middle of the file");
            SteamEngine.ForgetDone(dir, now);
            Check("the newest version is kept", File.ReadAllText(DirectInstall.Keeper(dir)(changed, Path.Combine(dir, changed))) == "the newest official version");
            File.WriteAllText(Path.Combine(dir, changed), "half a repair");
            Check("half a repair isn't taken for the game's", DirectInstall.Keeper(dir)(changed, Path.Combine(dir, changed)) == null);
            Download(dir, now.Where(SteamEngine.FileSizes.ContainsKey));
            DirectInstall.Completed(dir);
            Ready(dir);

            L("== undone while a file is in use, then again");
            using (File.Open(Path.Combine(dir, "version.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var failed = false;
                try { DirectInstall.Undo(dir, dir + " (Unchained files)"); } catch (IOException) { failed = true; }
                Check("says so, and knows it isn't done", failed && DirectInstall.UndoPending(dir));
            }
            Check("undo: whole", DirectInstall.Undo(dir, dir + " (Unchained files)"));
            var expect = new Dictionary<string, string>(before, StringComparer.OrdinalIgnoreCase);
            var after = Snapshot(dir);
            Check("the updated files are the newest ones", File.ReadAllText(Path.Combine(dir, changed)) == "the newest official version" && File.ReadAllText(Path.Combine(dir, extra)) == "newer data again");
            expect[changed] = after[changed]; expect[extra] = after[extra];
            Check("everything else exactly as before: " + Difference(expect, after), Difference(expect, after) == "");

            L("== undone after an update, without a repair");
            (dir, other, before) = Make();
            DirectInstall.Create(dir, undo: true);
            Download(dir, files);
            Patch(dir);
            File.Delete(Path.Combine(dir, changed));
            File.WriteAllText(Path.Combine(dir, changed), "the newest official version");
            Check("undo: says that versions are mixed", !DirectInstall.Undo(dir, dir + " (Unchained files)"));
            Check("the update's file stays", File.ReadAllText(Path.Combine(dir, changed)) == "the newest official version");
            Check("the rest is back: " + Difference(before, Snapshot(dir)), Difference(before, Snapshot(dir)) == changed);

            L("== without the undo");
            (dir, other, before) = Make();
            DirectInstall.Create(dir, undo: false);
            Download(dir, files);
            Patch(dir);
            Ready(dir);
            Check("no undo offered, no originals left", !DirectInstall.CanUndo(dir) && !Directory.Exists(Path.Combine(dir, ".unchained-original", "files")));
            Check("the folder that shares a file didn't change", Sha(Path.Combine(other, changed)) == before[changed]);
            Patch(dir);
            Ready(dir);
            Check("still nothing kept", !Directory.Exists(Path.Combine(dir, ".unchained-original", "files")));
            L("== verify finds a damaged file");
            using (var fs = new FileStream(Path.Combine(dir, same), FileMode.Open)) { fs.Seek(500, SeekOrigin.Begin); fs.WriteByte(0x5A); fs.WriteByte(0xA5); }
            SteamEngine.ForgetDone(dir, [same]);
            Download(dir, [same]);
            DirectInstall.Completed(dir);
            Ready(dir);
            SteamEngine.Disconnect();
        }
        catch (Exception ex)
        {
            L("EXCEPTION " + ex);
            fails++;
        }
        L(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
        return fails == 0 ? 0 : 1;
    }

    static void Link(string name, string existing)
    {
        if (!LinkedInstall.CreateHardLink(name, existing, IntPtr.Zero)) throw new IOException("no hard link");
    }

    /// <summary>
    /// The whole setup on a real retail install, the way the app does it: an Unchained folder next to it (anonymous
    /// Steam download, English voices), every Unchained file checked against build 70.737 by SHA-1, the patch installed
    /// there, then proof the retail install wasn't touched: every file's size, date and file ID before and after, and
    /// the SHA-1 of every file the setup could have written to (the ones that differ, and the copied small files).
    /// Writes the report as it goes.
    /// </summary>
    public static int EndToEndLinked(string retail, string twin, string archive, string report)
    {
        var fails = 0;
        void L(string s) => File.AppendAllText(report, $"[{DateTime.Now:HH:mm:ss}] {s}\n");
        void Check(string what, bool ok) { L((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
        static string G(long b) => $"{b / 1073741824.0:0.00} GB";
        try
        {
            SteamEngine.Init();
            SteamEngine.AllLanguages = false;
            var m = SteamKit2.DepotManifest.LoadFromFile(SteamEngine.ManifestPath);
            m.DecryptFilenames(DepotDownloader.DepotKeyStore.Get(SteamEngine.DepotId));
            var manifest = m.Files.Where(x => !x.Flags.HasFlag(SteamKit2.EDepotFileFlag.Directory))
                .ToDictionary(x => x.FileName, StringComparer.OrdinalIgnoreCase);

            L($"retail {retail}");
            L($"Unchained folder {twin}");
            Check("can share there: " + (LinkedInstall.CannotLink(retail, twin) ?? "yes"), LinkedInstall.CannotLink(retail, twin) == null);

            // ---- retail before
            var sw = System.Diagnostics.Stopwatch.StartNew();
            (long, long, string) Id(string p)
            {
                using var h = File.OpenHandle(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var fi = new FileInfo(p);
                return (RandomAccess.GetLength(h), File.GetLastWriteTimeUtc(h).Ticks, fi.Attributes.ToString());
            }
            var retailFiles = Directory.EnumerateFiles(retail, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(retail, p)).ToList();
            var before = retailFiles.ToDictionary(r => r, r => Id(Path.Combine(retail, r)), StringComparer.OrdinalIgnoreCase);
            // the files the setup reads to build its own versions, or copies: their content, exactly
            var atRisk = retailFiles.Where(r => !manifest.TryGetValue(r, out var mf) || (long)mf.TotalSize != before[r].Item1 ||
                                                !new[] { ".forge", ".bik", ".pck", ".webm" }.Contains(Path.GetExtension(r).ToLowerInvariant()))
                .ToList();
            var shaBefore = atRisk.ToDictionary(r => r, r => Sha(Path.Combine(retail, r)), StringComparer.OrdinalIgnoreCase);
            L($"retail: {retailFiles.Count} files recorded, {atRisk.Count} hashed ({sw.Elapsed.TotalSeconds:0} s)");

            // ---- setup, as the app's Set up does it
            if (!DepotDownloader.ContentDownloader.InitializeSteam3(null, null)) { L("Steam session failed"); return 1; }
            LinkedInstall.Create(retail, twin);
            sw.Restart();
            var r1 = SteamEngine.DownloadAsync(twin, false, CancellationToken.None).GetAwaiter().GetResult();
            L($"setup download: {r1.Result} {r1.Error} in {sw.Elapsed.TotalMinutes:0.0} min, {G(SteamEngine.NetBytes)} from Steam");
            Check("download done", r1.Result == SteamEngine.Result.Done);
            SteamEngine.Disconnect();

            // ---- every Unchained file is build 70.737
            sw.Restart();
            var included = SteamEngine.IncludedFiles;
            var bad = new List<string>();
            long shared = 0, own = 0;
            foreach (var f in included)
            {
                var p = Path.Combine(twin, f);
                if (!File.Exists(p)) { bad.Add(f + " (missing)"); continue; }
                // an empty file has no normal SHA-1 in Steam's manifest (Steam's own installs "fail" it too): empty = right
                if (manifest[f].TotalSize == 0) { if (new FileInfo(p).Length != 0) bad.Add(f); continue; }
                byte[] h;
                using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20)) h = System.Security.Cryptography.SHA1.HashData(fs);
                if (!h.AsSpan().SequenceEqual(manifest[f].FileHash)) bad.Add(f);
                var len = new FileInfo(p).Length;
                if (File.Exists(Path.Combine(retail, f)) && LinkedInstall.SameFile(p, Path.Combine(retail, f))) shared += len; else own += len;
            }
            L($"Unchained folder hashed in {sw.Elapsed.TotalMinutes:0.0} min: {included.Count} files, {G(shared)} shared with retail, {G(own)} its own");
            Check("every Unchained game file matches build 70.737" + (bad.Count > 0 ? ": " + string.Join(", ", bad.Take(10)) : ""), bad.Count == 0);
            Check("nothing to repair", LinkedInstall.ChangedShared(twin).Count == 0);

            // ---- the patch, into the Unchained folder
            sw.Restart();
            FhuInstaller.InstallAsync(archive, twin, new SyncProgress(_ => { })).GetAwaiter().GetResult();
            L($"patch installed in {sw.Elapsed.TotalSeconds:0} s");
            Check("Unchained folder is a patched install", FhuInstaller.IsInstalled(twin) && File.Exists(FhuInstaller.LauncherPath(twin)));
            var ownAll = Directory.EnumerateFiles(twin, "*", SearchOption.AllDirectories)
                .Where(p => { var rel = Path.GetRelativePath(twin, p); var rp = Path.Combine(retail, rel); return !File.Exists(rp) || !LinkedInstall.SameFile(p, rp); })
                .Sum(p => new FileInfo(p).Length);
            L($"space the Unchained folder really takes (its own files, patch included): {G(ownAll)}");

            // ---- retail after: nothing changed, nothing added
            var afterFiles = Directory.EnumerateFiles(retail, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(retail, p)).ToList();
            var added = afterFiles.Except(retailFiles, StringComparer.OrdinalIgnoreCase).ToList();
            var gone = retailFiles.Except(afterFiles, StringComparer.OrdinalIgnoreCase).ToList();
            Check("no file added to retail" + (added.Count > 0 ? ": " + string.Join(", ", added.Take(10)) : ""), added.Count == 0);
            Check("no file removed from retail" + (gone.Count > 0 ? ": " + string.Join(", ", gone.Take(10)) : ""), gone.Count == 0);
            var changedMeta = retailFiles.Where(r => !gone.Contains(r) && Id(Path.Combine(retail, r)) != before[r]).ToList();
            Check($"size, date and attributes of all {retailFiles.Count} retail files unchanged" + (changedMeta.Count > 0 ? ": " + string.Join(", ", changedMeta.Take(10)) : ""), changedMeta.Count == 0);
            var changedSha = atRisk.Where(r => Sha(Path.Combine(retail, r)) != shaBefore[r]).ToList();
            Check($"content of the {atRisk.Count} retail files the setup read or copied unchanged" + (changedSha.Count > 0 ? ": " + string.Join(", ", changedSha.Take(10)) : ""), changedSha.Count == 0);
            Check("no version.dll or FHUnchained in retail", !File.Exists(Path.Combine(retail, "version.dll")) && !Directory.Exists(Path.Combine(retail, "FHUnchained")));
        }
        catch (Exception ex)
        {
            L("EXCEPTION " + ex);
            fails++;
        }
        L(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
        return fails == 0 ? 0 : 1;
    }

    /// <summary>
    /// "Verify game files" timed on an install (anonymous session): every file checked chunk by chunk against build
    /// 70.737, what was downloaded, then the patch applied again (a verify can put files the patch replaces back).
    /// </summary>
    public static int VerifyTimed(string dir, string archive, string report)
    {
        void L(string s) => File.AppendAllText(report, $"[{DateTime.Now:HH:mm:ss}] {s}\n");
        try
        {
            SteamEngine.Init();
            if (!DepotDownloader.ContentDownloader.InitializeSteam3(null, null)) { L("Steam session failed"); return 1; }
            var gb = SteamEngine.IncludedFiles.Sum(f => (long)SteamEngine.FileSizes[f]) / 1073741824.0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = SteamEngine.DownloadAsync(dir, true, CancellationToken.None).GetAwaiter().GetResult();
            var s = sw.Elapsed.TotalSeconds;
            L($"verify: {r.Result} {r.Error} in {s / 60:0.0} min ({gb:0.0} GB checked, {gb * 1024 / s:0} MB/s), {SteamEngine.NetBytes / 1048576.0:0.0} MB from Steam");
            L($"repair needed afterwards: {LinkedInstall.ChangedShared(dir).Count} files");
            SteamEngine.Disconnect();
            if (archive != null)
            {
                FhuInstaller.InstallAsync(archive, dir, new SyncProgress(_ => { })).GetAwaiter().GetResult();
                L($"patch applied again: installed = {FhuInstaller.IsInstalled(dir)}");
            }
            return r.Result == SteamEngine.Result.Done ? 0 : 1;
        }
        catch (Exception ex)
        {
            L("EXCEPTION " + ex);
            return 1;
        }
    }

    /// <summary>
    /// The update, with a made-up release on a local server (FHUC_DEV_FEED, FHUC_DEV_DATA; tests/update.py starts it): what there is, a damaged file, the install into a game folder.
    /// app: this exe is replaced too, so run it from a copy.
    /// </summary>
    public static int TestUpdate(string dir, bool app)
    {
        var log = new List<string>();
        try
        {
            Updater.CleanUp();
            var r = Updater.LatestAsync().GetAwaiter().GetResult();
            log.Add($"latest: {r?.Version} install {r?.CanInstall} app {r?.App?.Name} notes [{r?.Notes.Replace("\n", " / ")}]");
            log.Add($"here: app {Updater.AppVersion}, Unchained {Updater.ModVersion(dir)}, counts {Updater.Current(dir)}");
            if (r?.Mod == null) return 2;
            var steps = 0;
            var zip = Updater.DownloadAsync(r.Mod, new SyncFraction(_ => steps++)).GetAwaiter().GetResult();
            log.Add($"downloaded {new FileInfo(zip).Length} bytes, progress {steps > 0}");
            try { Updater.DownloadAsync(r.Mod with { Name = "damaged.zip", Sha256 = new string('0', 64) }, null).GetAwaiter().GetResult(); log.Add("damaged: TAKEN"); }
            catch (InvalidDataException) { log.Add("damaged: refused"); }
            Updater.InstallAsync(zip, dir, null).GetAwaiter().GetResult();
            log.Add($"installed: Unchained {Updater.ModVersion(dir)}");
            File.WriteAllText(Path.Combine(dir, Updater.VersionFile), "0.0.1"); // as after the older full package
            Updater.InstallKeptAsync(dir).GetAwaiter().GetResult();
            log.Add($"after a reinstall of the old package: Unchained {Updater.ModVersion(dir)}");
            if (app)
            {
                Updater.ReplaceApp(Updater.DownloadAsync(r.App, null).GetAwaiter().GetResult());
                log.Add("app replaced, old one kept until the next start: " + File.Exists(Path.ChangeExtension(Environment.ProcessPath, ".old.exe")));
            }
            return 0;
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); return 1; }
        finally { File.WriteAllLines(Path.Combine(dir, "_test_update.txt"), log); }
    }
    sealed class SyncFraction(Action<double> a) : IProgress<double> { public void Report(double v) => a(v); }

    sealed class SyncProgress(Action<(double Fraction, string File)> a) : IProgress<(double Fraction, string File)>
    {
        public void Report((double Fraction, string File) value) => a(value);
    }

    /// <summary>A developer check is drawing the window: the app's own startup (page choice, auto-resume) stays off.</summary>
    public static bool Rendering;

    /// <summary>
    /// Draws every page and state of the main window into PNG files (nothing is clicked, nothing is saved).
    /// existingGame: a For Honor folder (with the patch for the launcher shots); archive: a patch package for the package card.
    /// </summary>
    public static int Render(string outDir, string existingGame = null, string archive = null)
    {
        Rendering = true;
        Directory.CreateDirectory(outDir);
        SteamEngine.Init();
        var f = new MainWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = -5000,
            ShowInTaskbar = false, ShowActivated = false,
        };
        f.Show();
        Pump();

        var scale = double.TryParse(Environment.GetEnvironmentVariable("FHUC_RENDER_SCALE"), out var s) ? s : 1.0;
        void Shot(string name)
        {
            Pump();
            f.root.UpdateLayout();
            Pump();
            var rtb = new RenderTargetBitmap((int)(f.root.ActualWidth * scale), (int)(f.root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(f.root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(outDir, name + ".png"));
            enc.Save(fs);
        }

        // ---- sign in
        f.inUser.Text = "gamer123";
        f.inPass.Password = "password";
        f.ShowLoginPage();
        f.ShowQr("https://s.team/q/1/2650218744393912837"); // the QR session itself doesn't run in a render
        Shot("1_login");
        f.loginStatus.Set("Wrong account name or password.", Tone.Bad);
        Shot("1b_login_error");
        f.SetLoginBusy(true, "Connecting to Steam…");
        f.ShowQrState(MainWindow.QrState.Idle);
        Shot("1c_login_busy");
        f.SetLoginBusy(false);
        f.ShowQrState(MainWindow.QrState.Loading);
        Shot("1d_qr_loading");
        f.ShowQrState(MainWindow.QrState.Failed, "Can't reach Steam. Check your internet connection.");
        Shot("1e_qr_failed");

        f.ShowGuardCode(false, null, false);
        f.cells[0].Text = "K";
        f.cells[1].Text = "7";
        f.cells[2].Text = "M";
        Shot("2_steamguard_code");
        f.ShowGuardPhone();
        Shot("2b_steamguard_phone");
        f.ShowAuthView(f.viewCreds);

        // ---- ownership
        f.SetAccount("gamer123");
        f.ShowOwnerChecking("gamer123");
        Shot("3_ownership_checking");
        f.ShowOwnerNotFound("gamer123");
        Shot("3b_ownership_not_found");

        // ---- download: setup, running, paused, failed
        f.ShowPage(f.pageDownload);
        f.inDir.Text = @"D:\Games\For Honor";
        f.UpdateSizeTexts();
        f.btnMain.Content = "Download";
        f.dlStatus.Clear();
        // the two ways in: with the install this PC really has (if any), then as if none was found
        f.UpdateDock();
        Shot("4_choices");
        var found = f.foundInstall;
        f.foundInstall = null;
        f.UpdateDock();
        Shot("4_choices_none_found");
        f.foundInstall = found;
        // a fresh download picked
        f.freshChosen = true;
        f.UpdateDock();
        f.UpdateIdleButton();
        Shot("4_download_setup");
        // a game that's here: the two ways to set it up, then each of them, and the two questions of the direct one. On a made-up
        // folder, so the figures are put in by hand (the ones of a December 2026 Steam install)
        var modesDir = Path.Combine(outDir, @"_modes\steamapps\common\For Honor");
        Directory.CreateDirectory(modesDir);
        File.WriteAllText(Path.Combine(modesDir, "ForHonor.exe"), "");
        f.inDir.Text = modesDir;
        void Figures()
        {
            f.lblModePath.Text = f.lblUpdatePath.Text = f.lblDirectPath.Text = @"F:\SteamLibrary\steamapps\common\For Honor";
            f.lblTwinPath.Text = @"F:\…\common\For Honor Unchained";
            f.lblModeSeparate.Text = "Makes a separate Unchained folder that shares the big files. Takes about 5.7 GB.";
            f.lblTwinSpace.Text = "Takes 5.7 GB on F: (64.2 GB free)";
            f.lblDirectSpace.Text = "Needs 5.6 GB on F: (64.2 GB free)";
            f.lblTwinSpace.Foreground = f.lblDirectSpace.Foreground = Theme.Brush("C.Bone55");
        }
        Figures();
        Shot("4_modes");
        f.ChooseMode(MainWindow.SetupMode.Separate);
        Figures();
        Shot("4_mode_separate");
        f.ChooseMode(MainWindow.SetupMode.Direct);
        Figures();
        Shot("4_mode_direct");
        _ = f.AskAsync("Make sure this is a copy",
            "This changes the game files in this folder. Make sure it's a copy of your game and not the live game you play online.",
            "Continue", "Cancel", Tone.Warn, focusNo: true, check: "Keep the original files so I can undo it", checkNote: "   about 3.3 GB");
        Shot("7e_dialog_copy");
        f.CloseDialog(false);
        _ = f.AskAsync("Are you sure?", @"F:\SteamLibrary\steamapps\common\For Honor will be patched. You can undo it later with Remove Unchained in the settings menu.",
            "Patch it", "Cancel", Tone.Warn, focusNo: true);
        Shot("7f_dialog_sure");
        f.CloseDialog(false);
        f.ChooseMode(MainWindow.SetupMode.Ask);
        Directory.Delete(Path.Combine(outDir, "_modes"), true);
        f.inDir.Text = @"D:\Games\For Honor";
        f.dlStatus.Clear();
        // an existing, unpatched install picked: update mode (only the files that differ, then the patch)
        if (found != null && !FhuInstaller.IsInstalled(found) && !SteamEngine.HasStarted(found))
        {
            f.inDir.Text = found;
            f.ChooseMode(MainWindow.SetupMode.Separate);
            Shot("4_update_existing");
            // the Unchained folder on another drive: files can't be shared, a separate copy is offered
            f.twinChoice = (Path.GetPathRoot(found)!.StartsWith("C", StringComparison.OrdinalIgnoreCase) ? @"D:\" : @"C:\") + @"Games\For Honor Unchained";
            f.UpdateDock();
            Shot("4_update_other_drive");
            f.twinChoice = null;
            f.ChooseMode(MainWindow.SetupMode.Ask);
            f.inDir.Text = @"D:\Games\For Honor";
            f.dlStatus.Clear();
        }

        f.forceDock = true;
        f.UpdateDock();
        f.bar.Value = 0.453;
        f.lblPct.Text = "45.3";
        f.lblAmount.Text = "52.4 of 115.8 GB";
        f.SetStats("42.1 MB/s", "38.6 MB/s", "25 min");
        f.lblDockState.Text = "Downloading";
        f.lblDockFile.Text = "gameassetpc_00_aa.forge";
        var rnd = new Random(7);
        double v = 30;
        for (var i = 0; i < 120; i++)
        {
            v = Math.Clamp(v + (rnd.NextDouble() - 0.45) * 8, 18, 58);
            f.graph.Add(v * 1024 * 1024, Math.Max(0, v - 4 + rnd.NextDouble() * 6) * 1024 * 1024);
        }
        f.SetStats("42.1 MB/s", "38.6 MB/s", "25 min", $"Peak {f.graph.Peak / 1024 / 1024:0.0} MB/s");
        f.btnMain.Content = "Pause";
        f.lblDlTitle.Text = "Installing For Honor";
        f.btnMain.Style = (Style)f.FindResource("Btn.Secondary");
        f.lnkLocate.Visibility = Visibility.Collapsed;
        Shot("4b_downloading");

        // checking files before the download starts: the sliding bar, no figures yet
        f.bar.Indeterminate = true;
        f.lblDockState.Text = "Checking files";
        f.lblDockFile.Text = "Comparing the files on disk with the manifest";
        f.SetStats(null, "162 MB/s", "11 min"); // checking: the disk's read speed and the check's time left
        Shot("4b2_checking");
        f.bar.Indeterminate = false;
        f.lblDockState.Text = "Downloading";

        f.bar.Paused = true;
        f.lblDockState.Text = "Paused";
        f.SetStats(null, null, null);
        f.lblDockFile.Text = "";
        f.btnMain.Content = "Resume";
        f.lblDlTitle.Text = "Installation paused";
        f.btnMain.Style = (Style)f.FindResource("Btn.Primary");
        f.lnkLocate.Visibility = Visibility.Visible;
        f.dlStatus.Set("Paused. Resume any time; finished files are kept.", Tone.Info);
        Shot("4c_paused");

        f.lblDockState.Text = "Interrupted";
        f.dlStatus.Set("Can't connect to Steam.  Retrying in 30 s…", Tone.Bad);
        Shot("4d_failed");
        f.forceDock = false;
        f.bar.Paused = false;
        f.dlStatus.Clear();

        if (existingGame != null)
        {
            f.inDir.Text = existingGame; // runs UpdateSpace + UpdateIdleButton
            f.UpdateDock();
            Shot("4e_existing_game");
        }

        // ---- launcher, driven by real folders (state is only changed in memory, never saved)
        var st = f.state;
        var empty = Path.Combine(outDir, "_no_patch");
        Directory.CreateDirectory(empty);
        st.InstallDir = empty;
        st.PatchPending = false;
        st.ArchivePath = "";
        f.GoDone();
        Shot("5_patch_not_installed");
        if (archive != null && File.Exists(archive))
        {
            st.ArchivePath = archive;
            f.GoDone();
            Shot("5b_patch_package_found");
        }
        f.installing = true;
        f.SetInstallUi(true);
        f.bar.Value = 0.62;
        f.lblPct.Text = "62";
        f.lblAmount.Text = @"FHUnchained\data\gameassetpc_12.forge";
        Shot("5c_installing");
        f.installing = false;
        f.SetInstallUi(false);

        if (existingGame != null && FhuInstaller.IsInstalled(existingGame))
        {
            st.InstallDir = existingGame;
            st.ReinstallFhu = false;
            st.Phase = AppState.PhaseInstalled; // already set: RefreshDoneButtons has nothing to save
            f.GoDone();
            Shot("6_ready_to_play");
            f.release = Updater.Read("{\"tag_name\":\"v9.0.0\",\"html_url\":\"https://github.com/\",\"body\":\"**New**\\n- Undo and redo in the move editor\\n- Survival for up to 16 players\\n\\n**Fixed**\\n- The small freeze every few seconds\"}");
            f.ShowUpdateLine();
            Shot("6b_update_there");
            _ = f.OfferUpdateAsync();
            Shot("6c_update_dialog");
            f.CloseDialog(false);
            f.ShowUpdateLine("Downloading the update, 45 %");
            Shot("6d_update_running");
            f.release = null;
            f.ShowUpdateLine();

            // the same texts the app uses (MainWindow.xaml.cs)
            _ = f.AskAsync("Verify game files?", "Files that differ from build 70.737 are downloaded again, then the patch is reapplied.",
                "Verify", "Cancel", Tone.Info);
            Shot("7_dialog");
            f.CloseDialog(false);
            _ = f.AskAsync("Not enough space", "D: needs 117.8 GB free and has 64.2 GB. Free up space or choose another drive.", "OK", null, Tone.Warn);
            Shot("7b_dialog_notice");
            f.CloseDialog(false);
            _ = f.AskAsync("Close the launcher?", "The download continues the next time you open it.", "Close", "Keep downloading", Tone.Info, focusNo: true);
            Shot("7c_dialog_close");
            f.CloseDialog(false);

            f.ShowLog(true);
            Shot("8_details_empty");
            foreach (var line in new[]
                     {
                         "Connecting to Steam3... Done!", "Logging 'gamer123' into Steam3...", "Got depot key for 304391 result: OK",
                         "Connection to Steam failed. Trying again (#1)...", "Connecting to Steam3... Done!",
                         "Manifest 1119803872167271589 (10/15/2026 12:00:00)", "Pre-allocating D:\\Games\\For Honor\\gameassetpc_00_aa.forge",
                         " 45.31% gameassetpc_00_aa.forge", " 45.32% gameassetpc_00_ab.forge",
                     })
                f.OnLogLine(line);
            Pump();
            f.ShowLog(true);
            Shot("8_details");
            f.ShowLog(false);

            f.SetAccount(null); // signed out: the chip offers "Sign in"
            f.GoDone();
            Shot("9_signed_out");
            f.SetAccount(null, ubisoft: true);
            Shot("9b_ubisoft_owner");
            f.SetAccount("gamer123");
        }

        // ---- an Unchained folder that shares a retail install's files (LinkedInstall), on throwaway folders made here:
        // ready to play, and after Steam patched a shared file in place (Repair)
        var made = new List<string>();
        foreach (var (name, changed, shot) in new[] { ("_linked", false, "6c_linked"), ("_linked_repair", true, "6d_repair") })
        {
            var d = Path.Combine(outDir, name, "For Honor Unchained");
            Directory.CreateDirectory(Path.Combine(d, "FHUnchained"));
            File.WriteAllText(Path.Combine(d, "ForHonor.exe"), "");
            File.WriteAllText(Path.Combine(d, "version.dll"), "");
            File.WriteAllText(Path.Combine(d, "FHUnchained", "launch_offline.bat"), "");
            File.WriteAllText(Path.Combine(d, "gamedatapc_00.forge"), "x");
            // a shared file recorded with another size and date than it has now = changed by Steam
            var shared = changed ? ",\"Shared\":{\"gamedatapc_00.forge\":[1,1]}" : "";
            File.WriteAllText(Path.Combine(d, ".fhu-link.json"),
                "{\"Source\":\"E:\\\\SteamLibrary\\\\steamapps\\\\common\\\\For Honor\"" + shared + "}");
            made.Add(Path.Combine(outDir, name));
            st.InstallDir = d;
            st.ReinstallFhu = false;
            st.Phase = AppState.PhaseInstalled;
            f.GoDone();
            Shot(shot);
        }
        // a folder that's patched directly, with the undo kept
        var directDir = Path.Combine(outDir, "_direct", "For Honor copy");
        Directory.CreateDirectory(Path.Combine(directDir, "FHUnchained"));
        foreach (var name in new[] { "ForHonor.exe", "version.dll", @"FHUnchained\launch_offline.bat" }) File.WriteAllText(Path.Combine(directDir, name), "");
        DirectInstall.Create(directDir, undo: true);
        DirectInstall.Completed(directDir);
        made.Add(Path.Combine(outDir, "_direct"));
        st.InstallDir = directDir;
        f.GoDone();
        Shot("6e_direct");
        // the way out for an install an older version patched in place
        _ = f.AskAsync("Remove Unchained from this folder?",
            "The patch's files move to \"For Honor (Unchained files)\" next to it. Nothing is deleted, your Unchained saves included. " +
            "Then Steam checks the game files and puts the official versions back.", "Remove", "Cancel", Tone.Warn, icon: "log-out");
        Shot("7d_dialog_remove");
        f.CloseDialog(false);
        Directory.Delete(empty, true);
        foreach (var d in made) Directory.Delete(d, true);
        f.Close();
        return 0;
    }

    /// <summary>
    /// How far an existing install is from build 70.737: per manifest file, missing / different size / same size but
    /// different SHA-1 / identical. Writes diff.txt (one line per file that would change) and a summary.
    /// </summary>
    public static int DiffDir(string dir, string outFile)
    {
        SteamEngine.Init();
        var m = SteamKit2.DepotManifest.LoadFromFile(SteamEngine.ManifestPath);
        if (m.FilenamesEncrypted) m.DecryptFilenames(DepotDownloader.DepotKeyStore.Get(SteamEngine.DepotId));
        long nMissing = 0, nSize = 0, nHash = 0, nSame = 0, bMissing = 0, bSize = 0, bHash = 0, bSame = 0, bOld = 0;
        var lines = new List<string>();
        foreach (var f in m.Files.Where(f => !f.Flags.HasFlag(SteamKit2.EDepotFileFlag.Directory)))
        {
            var p = Path.Combine(dir, f.FileName);
            var fi = new FileInfo(p);
            var size = (long)f.TotalSize;
            if (!fi.Exists) { nMissing++; bMissing += size; lines.Add($"missing\t{size}\t0\t{f.FileName}"); continue; }
            if (fi.Length != size) { nSize++; bSize += size; bOld += fi.Length; lines.Add($"size\t{size}\t{fi.Length}\t{f.FileName}"); continue; }
            if (size == 0) { nSame++; continue; } // empty: no normal SHA-1 in the manifest
            byte[] h;
            using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20)) h = System.Security.Cryptography.SHA1.HashData(fs);
            if (h.AsSpan().SequenceEqual(f.FileHash)) { nSame++; bSame += size; }
            else { nHash++; bHash += size; bOld += fi.Length; lines.Add($"content\t{size}\t{fi.Length}\t{f.FileName}"); }
        }
        static string G(long b) => $"{b / 1073741824.0:0.00} GB";
        lines.Insert(0, $"identical {nSame} ({G(bSame)}); missing {nMissing} ({G(bMissing)}); size differs {nSize} ({G(bSize)}); content differs {nHash} ({G(bHash)}); retail bytes that would be overwritten {G(bOld)}");
        File.WriteAllLines(outFile, lines);
        return 0;
    }

    /// <summary>
    /// Build 70.737 against another Steam manifest of the same depot (e.g. a retail build from Steam's depotcache):
    /// which files a downgrade would rewrite, add, or leave alone, by the manifests' own SHA-1s. No game files needed.
    /// </summary>
    public static int DiffManifest(string otherManifest, string outFile)
    {
        SteamEngine.Init();
        var key = DepotDownloader.DepotKeyStore.Get(SteamEngine.DepotId);
        SteamKit2.DepotManifest Load(string p)
        {
            var m = SteamKit2.DepotManifest.LoadFromFile(p);
            if (m.FilenamesEncrypted) m.DecryptFilenames(key);
            return m;
        }
        var ours = Load(SteamEngine.ManifestPath);
        var retail = Load(otherManifest).Files.Where(f => !f.Flags.HasFlag(SteamKit2.EDepotFileFlag.Directory))
            .ToDictionary(f => f.FileName, StringComparer.OrdinalIgnoreCase);
        long nSame = 0, nChanged = 0, nAdded = 0, bSame = 0, bChanged = 0, bAdded = 0, bRetailReplaced = 0, bChunksReused = 0;
        var lines = new List<string>();
        var oursNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in ours.Files.Where(f => !f.Flags.HasFlag(SteamKit2.EDepotFileFlag.Directory)))
        {
            oursNames.Add(f.FileName);
            if (!retail.TryGetValue(f.FileName, out var r)) { nAdded++; bAdded += (long)f.TotalSize; lines.Add($"added\t{f.TotalSize}\t0\t{f.FileName}"); continue; }
            if (r.FileHash.AsSpan().SequenceEqual(f.FileHash)) { nSame++; bSame += (long)f.TotalSize; continue; }
            nChanged++; bChanged += (long)f.TotalSize; bRetailReplaced += (long)r.TotalSize;
            // chunks the downgrade can keep from the retail file (same content at the same offset)
            var at = r.Chunks.ToDictionary(c => c.Offset, c => c.ChunkID);
            var reused = f.Chunks.Where(c => at.TryGetValue(c.Offset, out var id) && id.AsSpan().SequenceEqual(c.ChunkID)).Sum(c => (long)c.UncompressedLength);
            bChunksReused += reused;
            lines.Add($"changed\t{f.TotalSize}\t{r.TotalSize}\t{f.FileName}\treused {reused}");
        }
        var onlyRetail = retail.Values.Where(r => !oursNames.Contains(r.FileName)).ToList();
        lines.AddRange(onlyRetail.Select(r => $"retail only\t0\t{r.TotalSize}\t{r.FileName}"));
        static string G(long b) => $"{b / 1073741824.0:0.00} GB";
        lines.Insert(0, $"identical {nSame} ({G(bSame)}); rewritten {nChanged} ({G(bChanged)} new, {G(bRetailReplaced)} of retail replaced, {G(bChunksReused)} reusable in place, {G(bChanged - bChunksReused)} to download); " +
                        $"added {nAdded} ({G(bAdded)}); retail-only files left alone {onlyRetail.Count} ({G(onlyRetail.Sum(r => (long)r.TotalSize))})");
        File.WriteAllLines(outFile, lines);
        return 0;
    }

    /// <summary>Lets WPF finish layout and rendering of what was just changed.</summary>
    static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
