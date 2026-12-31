using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace FHUCDownloader;

/// <summary>
/// Unchained from a game the player already has, without ever touching that install.
///
/// The app builds a separate Unchained folder next to the retail one (Steam / Ubisoft), on the same NTFS drive:
/// - the big read-only game data (.forge, videos, sound banks: about 118 of 119 GB) is hard-linked: the same file
///   on disk under two names, so it costs no space;
/// - the small files (exe, dll, ini, ...) are copied, so nothing the Unchained game writes can reach retail;
/// - files that differ in build 70.737 are rebuilt in the Unchained folder by the downloader (their link is
///   dropped first and the matching parts are copied from the retail file, read-only: ContentDownloader.FhuKeepOriginal);
/// - the 70.737-only files and the patch are the Unchained folder's own.
/// Extra space is only what differs (about 3.5 GB). Steam can launch, update, verify, move or uninstall the retail
/// game as usual: it never contains anything of ours.
///
/// One thing can reach the Unchained folder: Steam patching a linked file in place (rather than writing a new file,
/// which leaves the link with its old 70.737 content). That changes the shared file's size or date, which is checked
/// before every Play: those files are downloaded again as the Unchained folder's own (Repair).
/// </summary>
static class LinkedInstall
{
    const string InfoName = ".fhu-link.json";
    /// <summary>Read-only game data: shared by a hard link. Everything else is copied.</summary>
    static readonly HashSet<string> LinkedExtensions = new(StringComparer.OrdinalIgnoreCase) { ".forge", ".bik", ".pck", ".webm" };

    sealed class Info
    {
        /// <summary>The retail install this folder shares its game data with.</summary>
        public string Source { get; set; } = "";
        /// <summary>Size and date of every shared file when the folder was last complete.</summary>
        public Dictionary<string, long[]> Shared { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    static string InfoPath(string twin) => Path.Combine(twin, InfoName);

    /// <summary>A linked Unchained folder made by this app.</summary>
    public static bool IsLinked(string dir) =>
        !string.IsNullOrEmpty(dir) && Path.IsPathFullyQualified(dir) && File.Exists(InfoPath(dir));

    static Info Load(string twin)
    {
        var i = JsonSerializer.Deserialize<Info>(File.ReadAllText(InfoPath(twin))) ?? new Info();
        i.Shared = new Dictionary<string, long[]>(i.Shared ?? [], StringComparer.OrdinalIgnoreCase);
        return i;
    }

    static void Save(string twin, Info i)
    {
        var p = InfoPath(twin);
        var tmp = p + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(i));
        File.Move(tmp, p, overwrite: true);
        try { File.SetAttributes(p, FileAttributes.Hidden); } catch { }
    }

    public static string SourceOf(string twin) => IsLinked(twin) ? Load(twin).Source : null;

    /// <summary>Where the Unchained folder goes by default: next to the game ("For Honor Unchained").</summary>
    public static string DefaultFolder(string retail)
    {
        var r = retail.TrimEnd('\\');
        return Path.Combine(Path.GetDirectoryName(r) ?? r, Path.GetFileName(r) + " Unchained");
    }

    /// <summary>Why the Unchained folder can't share the game's files from there, or null when it can.</summary>
    public static string CannotLink(string retail, string twin)
    {
        var a = Path.GetPathRoot(Path.GetFullPath(retail)) ?? "";
        var b = Path.GetPathRoot(Path.GetFullPath(twin)) ?? "";
        if (!a.Equals(b, StringComparison.OrdinalIgnoreCase))
            return $"The Unchained folder has to be on the same drive as the game ({a.TrimEnd('\\')}) to share its files.";
        try
        {
            if (!string.Equals(new DriveInfo(a).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                return $"{a.TrimEnd('\\')} isn't an NTFS drive, so files can't be shared there.";
        }
        catch { return $"{a.TrimEnd('\\')} isn't available."; }
        var full = Path.GetFullPath(twin).TrimEnd('\\') + "\\";
        var src = Path.GetFullPath(retail).TrimEnd('\\') + "\\";
        if (full.StartsWith(src, StringComparison.OrdinalIgnoreCase) || src.StartsWith(full, StringComparison.OrdinalIgnoreCase))
            return "The Unchained folder can't be inside the game's folder (or the other way round).";
        if (Directory.Exists(twin) && !IsLinked(twin) && Directory.EnumerateFileSystemEntries(twin).Any())
            return "That folder isn't empty. Choose a new or empty folder for Unchained.";
        if (IsLinked(twin) && !string.Equals(SourceOf(twin)?.TrimEnd('\\'), retail.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return "That Unchained folder belongs to another install.";
        return null;
    }

    /// <summary>The Unchained folder can't share files from there at all (another drive, or not NTFS): only a separate copy works.</summary>
    public static bool DriveProblem(string retail, string twin)
    {
        var a = Path.GetPathRoot(Path.GetFullPath(retail)) ?? "";
        var b = Path.GetPathRoot(Path.GetFullPath(twin)) ?? "";
        if (!a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
        try { return !string.Equals(new DriveInfo(a).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase); }
        catch { return true; }
    }

    /// <summary>Space the Unchained folder needs: the copied small files, the 70.737-only files, and room for what differs.</summary>
    public static ulong SpaceNeeded(string retail, IEnumerable<string> files)
    {
        ulong need = 2UL * 1024 * 1024 * 1024; // files that differ get their own 70.737 version (1–1.4 GB measured)
        foreach (var f in files)
        {
            var size = SteamEngine.FileSizes.TryGetValue(f, out var s) ? s : 0;
            var src = Path.Combine(retail, f);
            if (!File.Exists(src)) need += size;                                   // only in 70.737
            else if (!LinkedExtensions.Contains(Path.GetExtension(f))) need += size; // copied
        }
        return need + 512UL * 1024 * 1024; // the patch
    }

    /// <summary>Starts an Unchained folder for retail (empty but marked, so the download knows to share and to protect).</summary>
    public static void Create(string retail, string twin)
    {
        Directory.CreateDirectory(twin);
        if (!IsLinked(twin)) Save(twin, new Info { Source = Path.GetFullPath(retail).TrimEnd('\\') });
    }

    /// <summary>
    /// Makes (or tops up) the Unchained folder: every 70.737 file the retail install has is linked or copied in, unless
    /// the folder already has its own. Safe to run again at any time (a resume, a language change).
    /// </summary>
    public static void Prepare(string retail, string twin, IEnumerable<string> files, IProgress<(double, string)> progress = null)
    {
        Directory.CreateDirectory(twin);
        var info = IsLinked(twin) ? Load(twin) : new Info { Source = Path.GetFullPath(retail).TrimEnd('\\') };
        Save(twin, info);
        var list = files.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var f = list[i];
            var src = Path.Combine(retail, f);
            var dst = Path.Combine(twin, f);
            if (i % 25 == 0) progress?.Report((i / (double)list.Count, f));
            if (File.Exists(dst) || !File.Exists(src)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            if (LinkedExtensions.Contains(Path.GetExtension(f)))
            {
                if (!CreateHardLink(dst, src, IntPtr.Zero))
                    throw new IOException($"Couldn't share {f} ({Marshal.GetLastPInvokeErrorMessage()}).");
            }
            else
            {
                File.Copy(src, dst);
                File.SetAttributes(dst, FileAttributes.Normal);
            }
        }
        progress?.Report((1, ""));
    }

    /// <summary>
    /// The downloader is about to change a file in the Unchained folder (ContentDownloader.FhuKeepOriginal). A file still
    /// shared with retail must never be written: its link is dropped and the retail file is returned, to copy the
    /// matching parts from (read-only). The folder's own files are changed in place (null).
    /// </summary>
    public static string KeepOriginal(string twin, string name, string path)
    {
        var retail = Path.Combine(SourceOf(twin) ?? "", name);
        if (!File.Exists(retail) || !SameFile(path, retail)) return null;
        File.Delete(path); // only this name goes: the data stays, under the retail name
        return retail;
    }

    /// <summary>The download finished: the Unchained folder is complete. Record the shared files as they are now.</summary>
    public static void Completed(string twin)
    {
        var info = Load(twin);
        info.Shared = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in SteamEngine.FileSizes.Keys)
        {
            var p = Path.Combine(twin, f);
            var retail = Path.Combine(info.Source, f);
            if (File.Exists(p) && File.Exists(retail) && SameFile(p, retail) && Stat(p) is { } st) info.Shared[f] = st;
        }
        Save(twin, info);
    }

    /// <summary>Shared files Steam changed in place since the folder was complete: they need a Repair (their 70.737 version again).</summary>
    public static List<string> ChangedShared(string twin)
    {
        if (!IsLinked(twin)) return [];
        var info = Load(twin);
        return info.Shared.Where(kv => !Same(Stat(Path.Combine(twin, kv.Key)), kv.Value)).Select(kv => kv.Key).ToList();
    }

    /// <summary>"Steam install", "Ubisoft Connect install" or "game folder", for what the Unchained folder shares with.</summary>
    public static string SourceKind(string retail) =>
        retail.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) ? "Steam install"
        : retail.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase) ? "Ubisoft Connect install" : "game folder";

    public const string AboutFileName = "About this folder.txt";

    /// <summary>
    /// What the Unchained folder really takes: its own files (everything not shared with retail, the patch included).
    /// Explorer can't show this (it counts a shared file in both folders), so it's measured here and written, with what
    /// the folder is, into "About this folder.txt" in it. A few thousand file lookups: run it off the UI thread.
    /// </summary>
    public static long Describe(string twin)
    {
        if (!IsLinked(twin)) return 0;
        var source = SourceOf(twin);
        long own = 0, all = 0;
        foreach (var p in Directory.EnumerateFiles(twin, "*", SearchOption.AllDirectories))
        {
            var len = new FileInfo(p).Length;
            all += len;
            var rp = Path.Combine(source, Path.GetRelativePath(twin, p));
            if (!File.Exists(rp) || !SameFile(p, rp)) own += len;
        }
        static string G(long b) => b >= 1L << 30 ? $"{b / 1073741824.0:0.0} GB" : $"{b / 1048576.0:0} MB";
        var kind = SourceKind(source);
        var text =
            $"About this folder\r\n\r\n" +
            $"This is For Honor: Unchained, set up by the FHUC Downloader next to your {kind}:\r\n  {source}\r\n\r\n" +
            $"To save space it shares the game's big files with that install: the same data on disk under two names\r\n" +
            $"(NTFS hard links). Windows counts a shared file in both folders, so this folder shows as {G(all)},\r\n" +
            $"but only {G(own)} of it is its own. The drive's free space shows what's really used.\r\n\r\n" +
            $"- Your {kind} isn't changed by Unchained. Its launcher can update, verify, move or uninstall it as usual.\r\n" +
            $"- To remove Unchained, delete this folder. The {kind} keeps all of its files.\r\n" +
            $"- If an update changes a file this folder shares, the downloader notices and offers Repair before you play.\r\n";
        var about = Path.Combine(twin, AboutFileName);
        try { if (!File.Exists(about) || File.ReadAllText(about) != text) File.WriteAllText(about, text); } catch { }
        return own;
    }

    public static ulong SizeOf(IEnumerable<string> files) =>
        files.Aggregate(0UL, (s, f) => s + (SteamEngine.FileSizes.TryGetValue(f, out var z) ? z : 0));

    // ---- file identity, read through a handle (a directory listing can show a hard link's old size and date)

    internal static long[] Stat(string path)
    {
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(h, out var fi)) return null;
            var size = ((long)fi.FileSizeHigh << 32) | fi.FileSizeLow;
            var time = ((long)fi.LastWriteTimeHigh << 32) | fi.LastWriteTimeLow;
            return [size, time];
        }
        catch { return null; }
    }

    internal static bool Same(long[] a, long[] b) => a != null && b != null && a[0] == b[0] && a[1] == b[1];

    /// <summary>Two names of one file on disk (a hard link): same volume and file index.</summary>
    public static bool SameFile(string a, string b)
    {
        try
        {
            using var ha = File.OpenHandle(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var hb = File.OpenHandle(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(ha, out var x) || !GetFileInformationByHandle(hb, out var y)) return false;
            return x.VolumeSerialNumber == y.VolumeSerialNumber && x.FileIndexHigh == y.FileIndexHigh && x.FileIndexLow == y.FileIndexLow;
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public uint CreationTimeLow, CreationTimeHigh, LastAccessTimeLow, LastAccessTimeHigh, LastWriteTimeLow, LastWriteTimeHigh;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION info);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern bool CreateHardLink(string newFile, string existingFile, IntPtr security);
}
