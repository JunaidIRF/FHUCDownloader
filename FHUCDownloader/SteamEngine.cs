using System.Reflection;
using System.Text;
using DepotDownloader;
using SteamKit2;

namespace FHUCDownloader;

/// <summary>DepotDownloaderMod used in-process: sign in, ownership check, download with pause/resume.</summary>
static class SteamEngine
{
    public const uint AppId = 304390, DepotId = 304391;
    /// <summary>
    /// Steam build 70.737 (2026-10-15), the build For Honor: Unchained is made for. Checked file by file
    /// against the working FHU game folder. Newer Steam builds (6302343296950938487 of 10-23,
    /// 4798929216734778358 of 10-26) have different game data.
    /// </summary>
    public const ulong ManifestId = 1119803872167271589;

    /// <summary>false = English voices only (like a Ubisoft install): skips 8 voice languages, 5.2 GB.</summary>
    public static bool AllLanguages { get; set; }
    /// <summary>Developer test: download just this one file.</summary>
    public static string OnlyFile { get; set; }
    static readonly System.Text.RegularExpressions.Regex EnglishOnly = new(
        @"^(?!.*(?:_sound_|_vo_)(?:de|es|es-la|fr|it|ja|pt-br|ru)\.(?:forge|pck)$)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>A Repair: download just these files (relative paths), whatever the language choice.</summary>
    public static HashSet<string> OnlyFiles { get; set; }

    public static bool IsIncluded(string fileName) =>
        OnlyFile != null ? fileName.Replace('/', '\\').Equals(OnlyFile.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)
        : OnlyFiles != null ? OnlyFiles.Contains(fileName.Replace('/', '\\'))
        : IsInLanguages(fileName);

    /// <summary>Part of the game in the chosen voice languages, whatever a Repair or a test is limited to right now.</summary>
    public static bool IsInLanguages(string fileName) => AllLanguages || EnglishOnly.IsMatch(fileName.Replace('\\', '/'));

    public static event Action<string> LineLogged;
    public static string LastError { get; private set; }
    /// <summary>Size of what is downloaded with the current language choice.</summary>
    public static ulong DownloadSize => FileSizes.Where(f => IsIncluded(f.Key)).Aggregate(0UL, (s, f) => s + f.Value);
    public static ulong DownloadSizeAllLanguages => FileSizes.Aggregate(0UL, (s, f) => s + f.Value);
    public static Dictionary<string, ulong> FileSizes { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The build 70.737 files the current language choice downloads (relative paths).</summary>
    public static List<string> IncludedFiles => FileSizes.Keys.Where(IsIncluded).ToList();
    public static string ManifestPath => Path.Combine(AppState.DataDir, $"{DepotId}_{ManifestId}.manifest");

    static bool initialized;

    public static void Init()
    {
        if (initialized) return;
        initialized = true;

        Console.SetOut(new LineWriter(OnLine));
        Console.SetError(new LineWriter(OnLine));

        Directory.CreateDirectory(AppState.DataDir);
        if (AccountSettingsStore.Instance == null)
            AccountSettingsStore.LoadFromFile("account.config");

        var keys = ReadResource("fh.keys");
        DepotKeyStore.AddAll(Encoding.ASCII.GetString(keys).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        var manifest = ReadResource("depot.manifest");
        if (!File.Exists(ManifestPath) || new FileInfo(ManifestPath).Length != manifest.Length)
            File.WriteAllBytes(ManifestPath, manifest);

        // file sizes for the size display and the "already on disk" estimate
        var m = DepotManifest.LoadFromFile(ManifestPath);
        if (m.FilenamesEncrypted && DepotKeyStore.ContainsKey(DepotId))
            m.DecryptFilenames(DepotKeyStore.Get(DepotId));
        foreach (var f in m.Files.Where(f => !f.Flags.HasFlag(SteamKit2.EDepotFileFlag.Directory)))
            FileSizes[f.FileName] = f.TotalSize;
    }

    public static byte[] ReadResource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                      ?? throw new InvalidOperationException("missing resource " + name);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    static void OnLine(string line)
    {
        if (line.Contains('\x1b')) return; // console progress escapes
        var t = line.Trim();
        if (t.Length == 0) return;
        if (t.StartsWith("Failed to authenticate with Steam:") || t.StartsWith("Unable to login to Steam3:") ||
            t.StartsWith("Access token was rejected") || t.StartsWith("Could not connect to Steam"))
            LastError ??= FriendlyError(t);
        if (t.StartsWith("Connection to Steam failed. Trying again"))
            ConnectRetry?.Invoke(t); // offline: show the retries instead of a silent wait
        LineLogged?.Invoke(t);
    }

    /// <summary>"Connection to Steam failed. Trying again (#n)..." lines while Steam can't be reached.</summary>
    public static event Action<string> ConnectRetry;

    static string FriendlyError(string raw)
    {
        if (raw.StartsWith("Could not connect to Steam")) return "Can't reach Steam. Check your internet connection.";
        if (raw.Contains("InvalidPassword")) return "Wrong account name or password.";
        if (raw.Contains("RateLimitExceeded")) return "Too many sign-in attempts. Wait a while and try again.";
        if (raw.Contains("Access token was rejected") || raw.Contains("Expired") || raw.Contains("Revoked"))
            return "Your saved sign-in has expired. Please sign in again.";
        if (raw.Contains("ServiceUnavailable") || raw.Contains("TryAnotherCM")) return "Steam is not reachable right now. Try again in a moment.";
        if (raw.Contains("FileNotFound") || raw.Contains("Timeout")) return "Steam Guard was not confirmed in time.";
        return raw.Replace("Failed to authenticate with Steam: ", "").Replace("Unable to login to Steam3: ", "Sign-in failed: ");
    }

    // ---- sign in --------------------------------------------------------------------------

    public static bool HasSavedLogin(string account) =>
        !string.IsNullOrEmpty(account) && AccountSettingsStore.Instance.LoginTokens.ContainsKey(account);

    /// <summary>Password sign-in, or the saved token when password is null.</summary>
    public static async Task<bool> SignInAsync(string account, string password, bool remember, GuiAuthenticator auth)
    {
        LastError = null;
        ContentDownloader.Config.RememberPassword = remember;
        ContentDownloader.Config.UseQrCode = false;
        ContentDownloader.Config.SkipAppConfirmation = auth.PreferCode;
        Steam3Session.FhuAuthenticator = auth;
        Steam3Session.FhuQrChanged = null;
        Steam3Session.FhuAccountName = null;
        var ok = await Task.Run(() => ContentDownloader.InitializeSteam3(account, password));
        if (!ok) LastError ??= "Sign-in failed.";
        return ok;
    }

    public static async Task<bool> SignInQrAsync(bool remember, Action<string> showQr)
    {
        LastError = null;
        ContentDownloader.Config.RememberPassword = remember;
        ContentDownloader.Config.UseQrCode = true;
        Steam3Session.FhuAuthenticator = null;
        Steam3Session.FhuQrChanged = showQr;
        Steam3Session.FhuAccountName = null;
        var ok = await Task.Run(() => ContentDownloader.InitializeSteam3(null, null));
        ContentDownloader.Config.UseQrCode = false;
        if (!ok) LastError ??= "Sign-in failed.";
        return ok;
    }

    /// <summary>Anonymous Steam session, for players whose Ubisoft ownership was verified.</summary>
    public static async Task<bool> SignInAnonymousAsync()
    {
        LastError = null;
        ContentDownloader.Config.RememberPassword = false;
        ContentDownloader.Config.UseQrCode = false;
        Steam3Session.FhuAuthenticator = null;
        Steam3Session.FhuQrChanged = null;
        var ok = await Task.Run(() => ContentDownloader.InitializeSteam3(null, null));
        if (!ok) LastError ??= "Could not connect to Steam.";
        return ok;
    }

    public static string SignedInAccount => Steam3Session.FhuAccountName;

    /// <summary>Stops a sign-in that is waiting (QR code, phone approval) or the current session.</summary>
    public static void Disconnect()
    {
        try { ContentDownloader.ShutdownSteam3(); } catch { }
    }

    public static void ForgetLogin(string account)
    {
        if (string.IsNullOrEmpty(account)) return;
        AccountSettingsStore.Instance.LoginTokens.Remove(account);
        AccountSettingsStore.Instance.GuardData.Remove(account);
        AccountSettingsStore.Save();
    }

    public static Task<bool> OwnsForHonorAsync() => ContentDownloader.FhuAccountOwnsApp(AppId);

    // ---- download -------------------------------------------------------------------------

    public static long SizeDone => Interlocked.Read(ref ContentDownloader.FhuSizeDone);
    public static long SizeTotal => Interlocked.Read(ref ContentDownloader.FhuSizeTotal);
    public static long NetBytes => Interlocked.Read(ref ContentDownloader.FhuNetBytes);
    /// <summary>Files the last run started to write (0 = it only read: nothing in the folder changed).</summary>
    public static int FilesChanged => Volatile.Read(ref ContentDownloader.FhuFilesChanged);
    /// <summary>Bytes read so far by the check of existing files (live, per chunk).</summary>
    public static long CheckedBytes => Interlocked.Read(ref ContentDownloader.FhuCheckedBytes);
    public static string Status => ContentDownloader.FhuStatus;
    public static string CurrentFile => ContentDownloader.FhuCurrentFile;

    public enum Result { Done, Paused, Failed }

    public static async Task<(Result Result, string Error)> DownloadAsync(string installDir, bool verifyAll, CancellationToken pause)
    {
        LastError = null;
        Directory.CreateDirectory(installDir);
        var c = ContentDownloader.Config;
        c.InstallDirectory = installDir;
        c.UseManifestFile = true;
        c.ManifestFile = ManifestPath;
        c.VerifyAll = verifyAll;
        c.DownloadManifestOnly = false;
        c.MaxDownloads = 8;
        // language choice (or the one-file developer test) as DepotDownloader's file filter
        c.FilesToDownload = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        c.FilesToDownloadRegex = [];
        if (OnlyFile != null)
        {
            c.UsingFileList = true;
            c.FilesToDownload.Add(OnlyFile.Replace('\\', '/'));
        }
        else if (OnlyFiles != null)
        {
            c.UsingFileList = true;
            foreach (var f in OnlyFiles) c.FilesToDownload.Add(f.Replace('\\', '/'));
        }
        else if (!AllLanguages)
        {
            c.UsingFileList = true;
            c.FilesToDownloadRegex.Add(EnglishOnly);
        }
        else
        {
            c.UsingFileList = false;
        }
        ContentDownloader.FhuCancel = pause;
        ContentDownloader.FhuStatus = "Connecting";
        Interlocked.Exchange(ref ContentDownloader.FhuCheckedBytes, 0);
        Interlocked.Exchange(ref ContentDownloader.FhuFilesChanged, 0);
        // a hard drive: check one file at a time (reading straight through, not jumping between 8 files)
        var hdd = NativeMethods.IsHardDrive(installDir);
        ContentDownloader.FhuCheckParallelism = hdd ? 1 : 0;
        OnLine(hdd ? $"{Path.GetPathRoot(installDir)?.TrimEnd('\\')} is a hard drive: files are checked one at a time"
                   : $"{Path.GetPathRoot(installDir)?.TrimEnd('\\')} is an SSD (or unknown): files are checked in parallel");
        // an Unchained folder that shares a retail install's files (LinkedInstall): link / copy in what retail has
        // (again on every run: a resume, a language change), and never let the downloader write into a shared file
        var linked = LinkedInstall.IsLinked(installDir);
        if (linked)
        {
            ContentDownloader.FhuStatus = "Sharing game files";
            var source = LinkedInstall.SourceOf(installDir);
            try
            {
                await Task.Run(() => LinkedInstall.Prepare(source, installDir, IncludedFiles));
            }
            catch (Exception ex)
            {
                ContentDownloader.FhuCancel = CancellationToken.None;
                return (Result.Failed, ex.Message);
            }
            ContentDownloader.FhuKeepOriginal = (name, path) => LinkedInstall.KeepOriginal(installDir, name, path);
        }
        else if (DirectInstall.IsDirect(installDir))
        {
            // the player's own folder, patched directly: its files are moved aside, never written into
            try
            {
                await Task.Run(() => DirectInstall.SetAside(installDir));
                ContentDownloader.FhuKeepOriginal = DirectInstall.Keeper(installDir);
            }
            catch (Exception ex)
            {
                ContentDownloader.FhuCancel = CancellationToken.None;
                return (Result.Failed, ex.Message);
            }
        }
        else ContentDownloader.FhuKeepOriginal = null;
        ContentDownloader.FhuCurrentFile = "";
        Interlocked.Exchange(ref ContentDownloader.FhuSizeDone, 0);
        Interlocked.Exchange(ref ContentDownloader.FhuSizeTotal, (long)DownloadSize);

        try
        {
            await Task.Run(() => ContentDownloader.DownloadAppAsync(AppId, [(DepotId, ManifestId)],
                ContentDownloader.DEFAULT_BRANCH, null, null, null, false, false));
            // the downloader reports some failures only as a line and returns
            if (SizeTotal > 0 && SizeDone < SizeTotal)
                return (Result.Failed, "The download stopped before all files were complete. Press Resume to continue.");
            if (linked) LinkedInstall.Completed(installDir);
            return (Result.Done, null);
        }
        catch (OperationCanceledException) when (pause.IsCancellationRequested)
        {
            return (Result.Paused, null);
        }
        catch (Exception ex)
        {
            return (Result.Failed, ex is OperationCanceledException
                ? "The download was interrupted (network or Steam servers). Press Resume to continue."
                : ex.Message);
        }
        finally
        {
            ContentDownloader.FhuCancel = CancellationToken.None;
            ContentDownloader.FhuKeepOriginal = null;
        }
    }

    /// <summary>Takes files out of the resume journal: the next run checks them chunk by chunk instead of trusting them.</summary>
    public static void ForgetDone(string installDir, IEnumerable<string> files)
    {
        var journal = Path.Combine(installDir, ".DepotDownloader", $"fhu_done_{ManifestId}.txt");
        if (!File.Exists(journal)) return;
        var drop = new HashSet<string>(files.SelectMany(f => new[] { f, f.Replace('\\', '/') }), StringComparer.OrdinalIgnoreCase);
        var keep = File.ReadAllLines(journal).Where(l => l.Length > 0 && !drop.Contains(l)).ToList();
        var tmp = journal + ".tmp";
        File.WriteAllLines(tmp, keep);
        File.Move(tmp, journal, overwrite: true);
    }

    /// <summary>Bytes of files already complete in installDir (resume journal), for the space check.</summary>
    public static ulong BytesAlreadyComplete(string installDir)
    {
        var journal = Path.Combine(installDir, ".DepotDownloader", $"fhu_done_{ManifestId}.txt");
        if (!File.Exists(journal)) return 0;
        ulong sum = 0;
        foreach (var name in File.ReadAllLines(journal))
            if (IsIncluded(name) && FileSizes.TryGetValue(name, out var s)) sum += s;
        return sum;
    }

    /// <summary>A folder with For Honor already in it (Steam, Ubisoft or FHU install).</summary>
    public static bool IsGameFolder(string dir) =>
        File.Exists(Path.Combine(dir, "ForHonor.exe")) || File.Exists(Path.Combine(dir, "scimitar_memtagfinal_x64.exe"));

    /// <summary>Extra disk space the download needs in dir: files missing or smaller than in the manifest.</summary>
    public static ulong ExtraSpaceNeeded(string dir)
    {
        ulong need = 0;
        foreach (var (name, size) in FileSizes)
        {
            if (!IsIncluded(name)) continue;
            var fi = new FileInfo(Path.Combine(dir, name));
            var have = fi.Exists ? (ulong)fi.Length : 0;
            if (have < size) need += size - have;
        }
        return need;
    }

    public static bool HasStarted(string installDir) =>
        Directory.Exists(Path.Combine(installDir, ".DepotDownloader"));

    /// <summary>A download by this app in that folder that hasn't finished (every file is made at full size
    /// right away, so ForHonor.exe can exist before the download is done).</summary>
    public static bool IsDownloadUnfinished(string installDir) =>
        HasStarted(installDir) && BytesAlreadyComplete(installDir) < DownloadSize;

    /// <summary>Console output to lines (the downloader writes from many threads).</summary>
    sealed class LineWriter(Action<string> onLine) : TextWriter
    {
        readonly StringBuilder sb = new();
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            string line = null;
            lock (sb)
            {
                if (value == '\n')
                {
                    line = sb.ToString();
                    sb.Clear();
                }
                else if (value != '\r')
                {
                    sb.Append(value);
                }
            }
            if (line != null) onLine(line);
        }

        public override void Write(string value)
        {
            if (value == null) return;
            foreach (var ch in value) Write(ch);
        }

        public override void WriteLine(string value)
        {
            Write(value);
            Write('\n');
        }
    }
}
