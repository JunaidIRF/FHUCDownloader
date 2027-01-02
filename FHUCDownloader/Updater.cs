using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace FHUCDownloader;

/// <summary>
/// New versions, from this app's releases on GitHub. It only looks; nothing is downloaded before the player says so.
///
/// A release "vX.Y.Z" has, beside the full packages, the small files an update needs:
///   FHUnchained_update.zip               Unchained's own files, with their paths in the game folder (no game files)
///   FHUCDownloader_app_standalone.zip    this app's exe, and _app_small.zip the one that needs the .NET runtime
/// The update is kept in the app's data folder: a later "Reinstall patch" puts it on top of the older full package.
/// </summary>
static class Updater
{
    const string Repo = "JunaidIRF/FHUCDownloader";
    const string ModAsset = "FHUnchained_update.zip", AppAsset = "FHUCDownloader_app_standalone.zip", AppAssetSmall = "FHUCDownloader_app_small.zip";
    public const string VersionFile = @"FHUnchained\version.txt";

    public sealed record Asset(string Name, string Url, long Size, string Sha256);
    public sealed record Release(Version Version, string Notes, string Page, Asset Mod, Asset App)
    {
        /// <summary>This app can put it in by itself. Otherwise the player gets its page.</summary>
        public bool CanInstall => Mod != null;
    }

#if DEBUG
    /// <summary>(a developer check: another address for the newest release, and files from there)</summary>
    static readonly string Dev = Environment.GetEnvironmentVariable("FHUC_DEV_FEED");
#else
    const string Dev = null;
#endif
    static string Feed => string.IsNullOrEmpty(Dev) ? $"https://api.github.com/repos/{Repo}/releases/latest" : Dev;

    static readonly HttpClient http = MakeClient();
    static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("FHUCDownloader"); // GitHub wants a name
        return c;
    }

    // ================================================================= versions

    public static Version AppVersion { get; } = Short(typeof(Updater).Assembly.GetName().Version);

    /// <summary>The installed Unchained; null = none. Version 0.0.1 had no version.txt.</summary>
    public static Version ModVersion(string gameDir)
    {
        if (!FhuInstaller.IsInstalled(gameDir)) return null;
        try { return Parse(File.ReadAllText(Path.Combine(gameDir, VersionFile))) ?? new Version(0, 0, 1); }
        catch { return new Version(0, 0, 1); }
    }

    /// <summary>What counts for "is there a newer one": the older one of the app and Unchained.</summary>
    public static Version Current(string gameDir)
    {
        var mod = ModVersion(gameDir);
        return mod != null && mod < AppVersion ? mod : AppVersion;
    }

    static Version Short(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>"v0.0.2", "0.0.2\r\n" ... null = not a version.</summary>
    public static Version Parse(string s) =>
        Version.TryParse((s ?? "").Trim().TrimStart('v', 'V'), out var v) ? Short(v) : null;

    // ================================================================= looking

    /// <summary>The newest release. null = none that can be read (no internet, GitHub says no).</summary>
    public static async Task<Release> LatestAsync(CancellationToken ct = default)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            return Read(await http.GetStringAsync(Feed, limit.Token));
        }
        catch { return null; }
    }

    /// <summary>GitHub's answer. Drafts and previews are not in "latest".</summary>
    public static Release Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var version = Parse(Text(r, "tag_name"));
        if (version == null) return null;
        Asset mod = null, app = null;
        if (r.TryGetProperty("assets", out var list))
            foreach (var a in list.EnumerateArray())
            {
                var asset = ReadAsset(a);
                if (asset?.Name == ModAsset) mod = asset;
                if (asset?.Name == (Standalone ? AppAsset : AppAssetSmall)) app = asset;
            }
        return new Release(version, Plain(Text(r, "body")), Text(r, "html_url"), mod, app);
    }

    static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";

    /// <summary>Only files of this repo's releases, and only with the checksum GitHub made of them.</summary>
    static Asset ReadAsset(JsonElement a)
    {
        string url = Text(a, "browser_download_url"), digest = Text(a, "digest");
        var from = string.IsNullOrEmpty(Dev) ? $"https://github.com/{Repo}/releases/download/" : Dev[..(Dev.LastIndexOf('/') + 1)];
        if (!url.StartsWith(from, StringComparison.OrdinalIgnoreCase) || !digest.StartsWith("sha256:") || digest.Length != 7 + 64) return null;
        return new Asset(Text(a, "name"), url, a.TryGetProperty("size", out var s) ? s.GetInt64() : 0, digest[7..]);
    }

    /// <summary>The release's text without Markdown signs, for the small dialog.</summary>
    public static string Plain(string md)
    {
        // what is new comes first; under a line "---" is how to install it, which nobody needs who reads it here
        var lines = (md ?? "").Replace("\r", "").Split('\n').TakeWhile(l => l.Trim() != "---").Select(l =>
        {
            l = System.Text.RegularExpressions.Regex.Replace(l, @"!\[[^\]]*\]\([^)]*\)", "");
            l = System.Text.RegularExpressions.Regex.Replace(l, @"\[([^\]]*)\]\([^)]*\)", "$1");
            l = l.Replace("**", "").Replace("`", "").TrimStart('#', ' ').TrimEnd();
            return l.StartsWith("* ") ? "- " + l[2..] : l;
        });
        return System.Text.RegularExpressions.Regex.Replace(string.Join("\n", lines), @"\n{3,}", "\n\n").Trim();
    }

    // ================================================================= downloading

    static string Home => Path.Combine(AppState.DataDir, "update");

    /// <summary>Downloads a file of a release and compares its checksum. A damaged one is never used.</summary>
    public static async Task<string> DownloadAsync(Asset asset, IProgress<double> progress, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Home);
        string file = Path.Combine(Home, asset.Name), part = file + ".part";
        if (File.Exists(file) && Sha256(file) == asset.Sha256) return file;
        using (var answer = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            answer.EnsureSuccessStatusCode();
            await using var from = await answer.Content.ReadAsStreamAsync(ct);
            await using var to = File.Create(part);
            var buffer = new byte[1 << 17];
            long done = 0, total = Math.Max(1, answer.Content.Headers.ContentLength ?? asset.Size);
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct); // a connection that hangs
                idle.CancelAfter(TimeSpan.FromSeconds(30));
                var n = await from.ReadAsync(buffer, idle.Token);
                if (n == 0) break;
                await to.WriteAsync(buffer.AsMemory(0, n), ct);
                progress?.Report(Math.Min(1, (done += n) / (double)total));
            }
        }
        if (Sha256(part) != asset.Sha256)
        {
            File.Delete(part);
            throw new InvalidDataException("The download is damaged. Try again.");
        }
        File.Move(part, file, overwrite: true);
        return file;
    }

    static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    // ================================================================= Unchained

    /// <summary>The version inside an update file; null = it isn't one.</summary>
    static Version VersionIn(string zip)
    {
        try
        {
            using var z = ZipFile.OpenRead(zip);
            using var r = new StreamReader(z.GetEntry(VersionFile.Replace('\\', '/'))!.Open());
            return Parse(r.ReadToEnd());
        }
        catch { return null; }
    }

    /// <summary>Puts an update into a game folder that has Unchained. The player's settings, saves, move changes and own mods aren't in it, so they stay.</summary>
    public static Task InstallAsync(string zip, string gameDir, IProgress<double> progress) => Task.Run(() =>
    {
        if (VersionIn(zip) == null) throw new InvalidDataException("That isn't an update of Unchained.");
        using (var z = ZipFile.OpenRead(zip))
        {
            var files = z.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
            // version.txt last: a stopped update counts as not done and is offered again
            files = [.. files.OrderBy(e => e.FullName.EndsWith("/version.txt", StringComparison.OrdinalIgnoreCase))];
            var had = FhuInstaller.BeginPatch(gameDir, files.Select(e => e.FullName));
            for (var i = 0; i < files.Count; i++)
            {
                FhuInstaller.PutFile(gameDir, had, files[i].FullName, to => { using var from = files[i].Open(); from.CopyTo(to); });
                progress?.Report((i + 1) / (double)files.Count);
            }
        }
        if (DirectInstall.IsDirect(gameDir)) DirectInstall.Completed(gameDir);
    });

    /// <summary>After the full package was installed: the kept update goes on top if it's newer than that package.</summary>
    public static async Task InstallKeptAsync(string gameDir)
    {
        var zip = Path.Combine(Home, ModAsset);
        if (File.Exists(zip) && VersionIn(zip) is { } kept && ModVersion(gameDir) is { } now && kept > now) await InstallAsync(zip, gameDir, null);
    }

    // ================================================================= this app

    /// <summary>The exe brings .NET along. (The small one uses the PC's, which is a file there.)</summary>
    static bool Standalone { get; } = IsStandalone();
#pragma warning disable IL3000 // empty in a single file: that is what's asked here
    static bool IsStandalone() => string.IsNullOrEmpty(typeof(object).Assembly.Location);
#pragma warning restore IL3000

    static string Exe => Environment.ProcessPath ?? "";
    static string OldExe => Path.ChangeExtension(Exe, ".old.exe");

    /// <summary>Puts the new exe in this one's place (a running exe can be renamed, not overwritten). It starts with the next opening.</summary>
    public static void ReplaceApp(string zip)
    {
        var fresh = Path.Combine(Home, "app");
        if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
        ZipFile.ExtractToDirectory(zip, fresh);
        var exe = Path.Combine(fresh, "FHUCDownloader.exe");
        if (!File.Exists(exe)) throw new InvalidDataException("The update has no FHUCDownloader.exe.");
        var next = Exe + ".new";
        File.Copy(exe, next, overwrite: true); // on the app's own drive first: the two renames can't stop half way
        if (File.Exists(OldExe)) File.Delete(OldExe);
        File.Move(Exe, OldExe);
        try { File.Move(next, Exe); }
        catch { File.Move(OldExe, Exe); throw; }
        Directory.Delete(fresh, true);
    }

    /// <summary>The exe of before, left by ReplaceApp. It may still be closing: then the next opening takes it away.</summary>
    public static void CleanUp()
    {
        try { if (File.Exists(OldExe)) File.Delete(OldExe); } catch { }
    }

    public static void Restart() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Exe) { UseShellExecute = true });
}
