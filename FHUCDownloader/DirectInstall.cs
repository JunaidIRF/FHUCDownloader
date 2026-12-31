using System.Text.Json;

namespace FHUCDownloader;

/// <summary>
/// Unchained patched straight into the game folder the player picked (meant for a copy of the game).
///
/// The folder is brought to build 70.737 and the patch goes into it. Nothing is ever written into a file that was
/// there before: a game file that differs is moved to ".unchained-original\files" first, and a new one is built from it
/// (ContentDownloader.FhuKeepOriginal). So a file the folder shares with another one (a hard link) can't change there,
/// and until the setup is complete it can always be taken back. After that:
/// - undo wanted: the originals stay, and Undo puts every one back;
/// - no undo: the originals are deleted.
///
/// Newer builds have game data that 70.737 doesn't know (21 .forge files and 38 videos in December 2026). Left in the
/// folder the game could load it, so it's set aside the same way.
/// </summary>
static class DirectInstall
{
    const string DirName = ".unchained-original";
    /// <summary>Game data a newer build may have more of.</summary>
    static readonly HashSet<string> DataExtensions = new(StringComparer.OrdinalIgnoreCase) { ".forge", ".bik", ".pck", ".webm" };
    /// <summary>Files nothing but an update of the game writes: watched before every Play.</summary>
    static readonly HashSet<string> WatchedExtensions = new(DataExtensions, StringComparer.OrdinalIgnoreCase) { ".exe", ".dll" };

    sealed class Info
    {
        /// <summary>The player wants to be able to undo it: the originals stay after the setup.</summary>
        public bool Undo { get; set; }
        /// <summary>Build 70.737 and the patch are in place.</summary>
        public bool Complete { get; set; }
        /// <summary>An undo has begun: it has to be finished before anything else.</summary>
        public bool Undoing { get; set; }
        /// <summary>Every file the folder had before.</summary>
        public HashSet<string> Had { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Every file the patch put there.</summary>
        public HashSet<string> Patched { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Size and date of the watched files when the setup was complete.</summary>
        public Dictionary<string, long[]> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Watched files this app has rebuilt since then, in a repair that isn't finished yet.</summary>
        public HashSet<string> Renewed { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    static string Home(string dir) => Path.Combine(dir, DirName);
    static string InfoPath(string dir) => Path.Combine(Home(dir), "info.json");
    static string Originals(string dir) => Path.Combine(Home(dir), "files");
    static string Original(string dir, string rel) => Path.Combine(Originals(dir), rel);
    static string Rel(string name) => name.Replace('/', '\\');

    /// <summary>A folder this app has patched directly, or has begun to.</summary>
    public static bool IsDirect(string dir) =>
        !string.IsNullOrEmpty(dir) && Path.IsPathFullyQualified(dir) && File.Exists(InfoPath(dir));

    public static bool IsComplete(string dir) => Ask(dir, i => i.Complete);

    /// <summary>The folder can be put back as it was: the originals are kept, or the setup isn't complete yet.</summary>
    public static bool CanUndo(string dir) => Ask(dir, i => i.Undo || !i.Complete);

    /// <summary>An undo was interrupted (the app closed, a file was in use).</summary>
    public static bool UndoPending(string dir) => Ask(dir, i => i.Undoing);

    static bool Ask(string dir, Func<Info, bool> what)
    {
        try { return IsDirect(dir) && what(Load(dir)); }
        catch { return false; } // the drive went away, or the file can't be read
    }

    static Info Load(string dir)
    {
        var i = JsonSerializer.Deserialize<Info>(File.ReadAllText(InfoPath(dir))) ?? throw new InvalidDataException("info.json is empty");
        // the serializer makes sets that look at upper and lower case
        i.Had = new HashSet<string>(i.Had ?? [], StringComparer.OrdinalIgnoreCase);
        i.Patched = new HashSet<string>(i.Patched ?? [], StringComparer.OrdinalIgnoreCase);
        i.Files = new Dictionary<string, long[]>(i.Files ?? [], StringComparer.OrdinalIgnoreCase);
        i.Renewed = new HashSet<string>(i.Renewed ?? [], StringComparer.OrdinalIgnoreCase);
        return i;
    }

    static void Save(string dir, Info i)
    {
        var tmp = InfoPath(dir) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(i));
        File.Move(tmp, InfoPath(dir), overwrite: true);
    }

    static IEnumerable<string> FilesIn(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(root, p));

    static bool InFolder(string rel, string folder) => rel.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Begins the setup: writes down what the folder has now. Nothing is changed yet. Again on a folder whose setup is
    /// under way, only the choice about the undo counts: what it had before was noted the first time.
    /// </summary>
    public static void Create(string dir, bool undo)
    {
        if (IsDirect(dir) && (SteamEngine.HasStarted(dir) || Directory.Exists(Originals(dir))))
        {
            var i = Load(dir);
            i.Undo = undo;
            Save(dir, i);
            return;
        }
        var had = FilesIn(dir).Where(f => !InFolder(f, DirName) && !InFolder(f, ".DepotDownloader"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(Home(dir));
        try { File.SetAttributes(Home(dir), File.GetAttributes(Home(dir)) | FileAttributes.Hidden); } catch { }
        Save(dir, new Info { Undo = undo, Had = had });
    }

    /// <summary>Space the setup needs: what 70.737 has more, room for the files that differ (the old ones stay until the end), the patch.</summary>
    public static ulong SpaceNeeded(string dir, IEnumerable<string> files)
    {
        ulong need = 0;
        foreach (var f in files)
        {
            var size = SteamEngine.FileSizes.TryGetValue(f, out var s) ? s : 0;
            var fi = new FileInfo(Path.Combine(dir, f));
            if (!fi.Exists || (ulong)fi.Length != size) need += size;
        }
        return need + 1024UL * 1024 * 1024; // files of the same size that differ, and the patch
    }

    /// <summary>What keeping the originals costs: the files that differ and the ones 70.737 doesn't know.</summary>
    public static ulong UndoSize(string dir, IEnumerable<string> files)
    {
        ulong sum = 0;
        foreach (var f in files)
        {
            var fi = new FileInfo(Path.Combine(dir, f));
            if (fi.Exists && SteamEngine.FileSizes.TryGetValue(f, out var s) && (ulong)fi.Length != s) sum += (ulong)fi.Length;
        }
        foreach (var f in Unknown(dir, [])) sum += (ulong)new FileInfo(Path.Combine(dir, f)).Length;
        return sum;
    }

    /// <summary>Game data that build 70.737 doesn't have (from a newer build), in the folders the game's data is in.</summary>
    static List<string> Unknown(string dir, HashSet<string> patched)
    {
        var folders = SteamEngine.FileSizes.Keys.Where(f => DataExtensions.Contains(Path.GetExtension(f)))
            .Select(f => Path.GetDirectoryName(f) ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();
        foreach (var folder in folders)
        {
            var p = Path.Combine(dir, folder);
            if (!Directory.Exists(p)) continue;
            foreach (var file in Directory.EnumerateFiles(p))
            {
                var rel = Path.GetRelativePath(dir, file);
                if (DataExtensions.Contains(Path.GetExtension(rel)) && !SteamEngine.FileSizes.ContainsKey(rel) && !patched.Contains(rel)) found.Add(rel);
            }
        }
        return found;
    }

    /// <summary>Moves the game data that 70.737 doesn't know out of the game's sight. Safe to run again at any time.</summary>
    public static void SetAside(string dir)
    {
        foreach (var rel in Unknown(dir, Load(dir).Patched)) MoveFile(Path.Combine(dir, rel), Original(dir, rel));
    }

    /// <summary>
    /// For the downloader (called from many threads): a file is about to be rebuilt. Moves what is there now out of the way
    /// and says where it is, to copy the matching parts from; null = the file is this app's own, it's changed in place.
    /// </summary>
    public static Func<string, string, string> Keeper(string dir)
    {
        var i = Load(dir);
        var gate = new object();
        return (name, path) =>
        {
            var rel = Rel(name);
            var kept = Original(dir, rel);
            lock (gate)
            {
                if (i.Complete && i.Files.TryGetValue(rel, out var st) && !i.Renewed.Contains(rel) && !LinkedInstall.Same(LinkedInstall.Stat(path), st))
                {
                    // the game was updated: this is the newest official version, so it takes the kept original's place. Noted,
                    // because from here on the file is this app's own, also when the repair is interrupted and goes on later
                    MoveFile(path, kept);
                    i.Renewed.Add(rel);
                    Save(dir, i);
                    return kept;
                }
                if (!i.Had.Contains(rel) || i.Renewed.Contains(rel) || File.Exists(kept)) return null;
                if (i.Complete)
                {
                    // it was right when the setup was complete and isn't now: a damaged file, nothing to put back later
                    kept = Path.Combine(Home(dir), "damaged", rel);
                }
                MoveFile(path, kept);
                return kept;
            }
        };
    }

    /// <summary>The patch is about to write rel: a file of the player's goes to the originals. False = there's nothing to keep.</summary>
    public static bool KeepForPatch(string dir, HashSet<string> had, string rel)
    {
        if (!had.Contains(rel) || File.Exists(Original(dir, rel))) return false;
        MoveFile(Path.Combine(dir, rel), Original(dir, rel));
        return true;
    }

    public static HashSet<string> Had(string dir) => Load(dir).Had;

    /// <summary>What the patch puts into the folder. Noted before it does, so an install that stops part way can be undone too.</summary>
    public static void WillPatch(string dir, IEnumerable<string> files)
    {
        var i = Load(dir);
        i.Patched.UnionWith(files.Select(Rel));
        Save(dir, i);
    }

    /// <summary>Build 70.737 and the patch are in place: from now on an update of the game is noticed. Without the undo the originals go.</summary>
    public static void Completed(string dir)
    {
        var i = Load(dir);
        i.Files = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in SteamEngine.FileSizes.Keys)
        {
            if (!SteamEngine.IsInLanguages(f) || !WatchedExtensions.Contains(Path.GetExtension(f)) || i.Patched.Contains(f)) continue;
            if (LinkedInstall.Stat(Path.Combine(dir, f)) is { } st) i.Files[f] = st;
        }
        i.Complete = true;
        i.Renewed.Clear();
        Save(dir, i);
        DeleteFolder(Path.Combine(Home(dir), "damaged"));
        if (!i.Undo) DeleteFolder(Originals(dir));
    }

    /// <summary>What an update of the game changed since the setup: watched files that are different or gone, and new game data.</summary>
    public static List<string> Changed(string dir)
    {
        if (!IsComplete(dir)) return [];
        var i = Load(dir);
        return i.Files.Where(kv => !LinkedInstall.Same(LinkedInstall.Stat(Path.Combine(dir, kv.Key)), kv.Value)).Select(kv => kv.Key)
            .Concat(Unknown(dir, i.Patched)).ToList();
    }

    /// <summary>
    /// Puts the folder back as it was: every original returns to its place, and what the setup added moves to dest, saves
    /// included. Nothing is deleted. A file the game has updated since stays as it is (its original goes to dest): false
    /// then, the folder is a mix of versions that Steam's / Ubisoft's own check has to complete. Interrupted at any point it
    /// can be run again.
    /// </summary>
    public static bool Undo(string dir, string dest)
    {
        var i = Load(dir);
        i.Undoing = true;
        Save(dir, i);
        var whole = true;
        bool ByUpdate(string rel) => i.Complete && !i.Renewed.Contains(rel) && i.Files.TryGetValue(rel, out var st) &&
            !LinkedInstall.Same(LinkedInstall.Stat(Path.Combine(dir, rel)), st);
        void Out(string rel) => MoveFile(Path.Combine(dir, rel), Path.Combine(dest, rel));

        if (Directory.Exists(Originals(dir)))
            foreach (var rel in FilesIn(Originals(dir)).ToList())
            {
                var here = Path.Combine(dir, rel);
                if (File.Exists(here))
                {
                    // game data 70.737 doesn't know was set aside: if it's there again, an update brought it
                    var again = !SteamEngine.FileSizes.ContainsKey(rel) && !i.Patched.Contains(rel);
                    if (again || ByUpdate(rel))
                    {
                        MoveFile(Original(dir, rel), Path.Combine(dest, "Older originals", rel));
                        whole = false;
                        continue;
                    }
                    Out(rel);
                }
                MoveFile(Original(dir, rel), here);
            }
        // what wasn't there before: the files only 70.737 has, and the patch
        var added = SteamEngine.FileSizes.Keys.Concat(i.Patched).Concat(FhuInstaller.PatchFiles)
            .Where(f => !i.Had.Contains(f) && !InFolder(f, "FHUnchained")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var rel in added)
        {
            if (!File.Exists(Path.Combine(dir, rel))) continue;
            if (ByUpdate(rel)) { whole = false; continue; }
            Out(rel);
        }
        FhuInstaller.RemoveEmptyFolders(dir, added);
        FhuInstaller.MoveFolder(dir, dest, "FHUnchained");
        FhuInstaller.MoveFolder(dir, dest, ".DepotDownloader");
        // last: from here on it's the player's own folder again
        if (Directory.Exists(Originals(dir)) && FilesIn(Originals(dir)).Any()) throw new IOException("Some original files couldn't be put back.");
        DeleteFolder(Home(dir));
        return whole;
    }

    static void DeleteFolder(string p)
    {
        if (!Directory.Exists(p)) return;
        foreach (var f in Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(p, true);
    }

    static void MoveFile(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (File.Exists(to)) File.SetAttributes(to, FileAttributes.Normal);
        File.Move(from, to, overwrite: true);
    }
}
