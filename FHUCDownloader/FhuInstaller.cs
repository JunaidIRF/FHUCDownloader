using SharpCompress.Archives.SevenZip;

namespace FHUCDownloader;

/// <summary>Extracts the For Honor: Unchained package into the game folder.</summary>
static class FhuInstaller
{
    /// <summary>The package for Steam build 70.737 (what the app downloads): the mod + the files Steam doesn't have.</summary>
    public const string ArchiveName = "FHUnchained_Steam70737.7z";

    /// <summary>Looks next to the app, in the folders above it, the game folder and Downloads.</summary>
    public static string FindArchive(string gameDir)
    {
        var dirs = new List<string>();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 4 && d != null; i++, d = d.Parent) dirs.Add(d.FullName);
        if (!string.IsNullOrEmpty(gameDir))
        {
            dirs.Add(gameDir);
            var parent = Directory.GetParent(gameDir);
            if (parent != null) dirs.Add(parent.FullName);
        }
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
        foreach (var dir in dirs)
        {
            var p = Path.Combine(dir, ArchiveName);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>The patch's folder: FHUnchained (release), or localOfflineREA (older/dev installs, same files).</summary>
    public static string ModDir(string gameDir)
    {
        if (string.IsNullOrEmpty(gameDir)) return null;
        foreach (var name in new[] { "FHUnchained", "localOfflineREA" })
        {
            var d = Path.Combine(gameDir, name);
            if (File.Exists(Path.Combine(d, "launch_offline.bat"))) return d;
        }
        return null;
    }

    public static bool IsInstalled(string gameDir) =>
        ModDir(gameDir) != null && File.Exists(Path.Combine(gameDir, "version.dll"));

    public static string LauncherPath(string gameDir) =>
        Path.Combine(ModDir(gameDir) ?? Path.Combine(gameDir, "FHUnchained"), "launch_offline.bat");

    public static string OfflineToolPath(string gameDir)
    {
        var d = ModDir(gameDir);
        return d == null ? null : Path.Combine(d, "OfflineTool.exe");
    }

    /// <summary>
    /// Files the package ships fresh (name "Gamer", new user ID) that a player has already set up:
    /// offline.ini always, uplay_r2.ini only if it is already the FHU one (a Steam/Ubisoft one is replaced).
    /// </summary>
    static bool KeepExisting(string key, string target)
    {
        if (!File.Exists(target)) return false;
        var k = key.Replace('/', '\\');
        if (k.Equals(@"FHUnchained\offline.ini", StringComparison.OrdinalIgnoreCase)) return true;
        if (k.Equals("uplay_r2.ini", StringComparison.OrdinalIgnoreCase))
        {
            try { return File.ReadAllText(target).Contains(@"SavePath=FHUnchained\saves", StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }
        return false;
    }

    /// <summary>
    /// If "&lt;archive&gt;.sha256" sits next to the patch (pack_release.py writes it, build_release.bat copies it),
    /// the archive must match it: a damaged copy is refused before anything in the game folder is touched.
    /// </summary>
    static void CheckSha256(string archive)
    {
        var shaFile = archive + ".sha256";
        if (!File.Exists(shaFile)) return;
        var want = File.ReadAllText(shaFile).Split([' ', '\t', '\r', '\n', '*'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (want.Length != 64) return; // not a checksum file
        string got;
        using (var fs = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            got = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
        if (!got.Equals(want, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{Path.GetFileName(archive)} is damaged (checksum doesn't match). Get a fresh copy.");
    }

    /// <summary>For Honor (or a scimitar build of it) is running.</summary>
    public static bool GameRunning() =>
        new[] { "ForHonor", "scimitar_memtagfinal_x64", "scimitar_release_x64", "scimitar_qcfinal_x64", "scimitar_profile_x64" }
            .Any(n => System.Diagnostics.Process.GetProcessesByName(n).Length > 0);

    /// <summary>
    /// Takes Unchained out of a game folder it was installed into directly (older versions of this app): every file the
    /// package puts there (Assets\patch_files.txt), the mod's folder (saves included) and the downloader's state move to
    /// dest, keeping their paths. Nothing is deleted; folders left empty by the move are removed. The game files the
    /// conversion rewrote stay: Steam's / Ubisoft's verify puts their official versions back.
    /// </summary>
    public static void MoveOut(string gameDir, string dest)
    {
        var root = Path.GetFullPath(gameDir).TrimEnd('\\');
        var list = PatchFiles;
        void Move(string rel)
        {
            var from = Path.Combine(root, rel);
            var to = Path.Combine(dest, rel);
            if (Directory.Exists(from)) MoveFolder(root, dest, rel);
            else if (File.Exists(from))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.SetAttributes(from, File.GetAttributes(from) & ~FileAttributes.ReadOnly);
                File.Move(from, to, overwrite: true);
            }
        }
        // whole folders first (they hold what the mod made while it ran: saves, logs, settings)
        foreach (var d in new[] { "FHUnchained", "localOfflineREA", ".DepotDownloader", ".unchained-original" }) Move(d);
        foreach (var f in list) Move(f);
        RemoveEmptyFolders(root, list);
    }

    /// <summary>Every file the package puts in a game folder (Assets\patch_files.txt).</summary>
    public static List<string> PatchFiles => System.Text.Encoding.UTF8.GetString(SteamEngine.ReadResource("patch_files.txt"))
        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith('#')).ToList();

    /// <summary>Moves a folder of the game folder to dest; one that's there already keeps its name, the new one gets the time.</summary>
    public static void MoveFolder(string gameDir, string dest, string name)
    {
        var from = Path.Combine(gameDir, name);
        var to = Path.Combine(dest, name);
        if (!Directory.Exists(from)) return;
        if (Directory.Exists(to)) to = to + " " + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.Move(from, to);
    }

    /// <summary>Removes the folders of these files that are empty now.</summary>
    public static void RemoveEmptyFolders(string root, IEnumerable<string> files)
    {
        static IEnumerable<string> Ancestors(string f)
        {
            for (var d = Path.GetDirectoryName(f); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d)) yield return d;
        }
        foreach (var dir in files.SelectMany(Ancestors).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(d => d.Length))
        {
            var p = Path.Combine(root, dir);
            if (Directory.Exists(p) && !Directory.EnumerateFileSystemEntries(p).Any()) Directory.Delete(p);
        }
    }

    /// <summary>Before files go into a game folder. In a folder patched directly its own files are kept, not replaced (DirectInstall): these are their names.</summary>
    public static HashSet<string> BeginPatch(string gameDir, IEnumerable<string> keys)
    {
        if (!DirectInstall.IsDirect(gameDir)) return null;
        DirectInstall.WillPatch(gameDir, keys);
        return DirectInstall.Had(gameDir);
    }

    /// <summary>One file of a package or an update, by its path in the game folder.</summary>
    public static void PutFile(string gameDir, HashSet<string> had, string key, Action<Stream> write)
    {
        var root = Path.GetFullPath(gameDir) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(Path.Combine(root, key.Replace('/', '\\')));
        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsafe path in archive: " + key);
        if (KeepExisting(key, target)) return; // the player's own settings: keep them on a reinstall
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target) && !(had != null && DirectInstall.KeepForPatch(gameDir, had, key.Replace('/', '\\'))))
        {
            // a new file, never written through: in an Unchained folder that shares a retail install's files
            // (LinkedInstall), writing into an existing name could change the retail file behind it
            File.SetAttributes(target, FileAttributes.Normal);
            File.Delete(target);
        }
        using var fs = File.Create(target);
        write(fs);
    }

    public static Task InstallAsync(string archive, string gameDir, IProgress<(double Fraction, string File)> progress)
    {
        return Task.Run(() =>
        {
            CheckSha256(archive);
            // our package is packed with a 256 MB dictionary (maximum 7-Zip compression);
            // SharpCompress refuses more than 64 MB unless allowed (it caps memory for unknown archives)
            SharpCompress.Common.DictionarySizeLimits.Lzma2 = Math.Max(SharpCompress.Common.DictionarySizeLimits.Lzma2, 512L * 1024 * 1024);
            SharpCompress.Common.DictionarySizeLimits.Lzma = Math.Max(SharpCompress.Common.DictionarySizeLimits.Lzma, 512L * 1024 * 1024);
            using var a = SevenZipArchive.OpenArchive(archive);
            var total = Math.Max(1L, a.Entries.Where(e => !e.IsDirectory).Sum(e => e.Size));
            long done = 0;
            var had = BeginPatch(gameDir, a.Entries.Where(e => !e.IsDirectory).Select(e => e.Key));
            using var reader = a.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                var e = reader.Entry;
                if (e.IsDirectory) continue;
                progress.Report((done / (double)total, e.Key));
                PutFile(gameDir, had, e.Key, reader.WriteEntryTo);
                done += e.Size;
            }
            progress.Report((1.0, ""));
        });
    }
}
