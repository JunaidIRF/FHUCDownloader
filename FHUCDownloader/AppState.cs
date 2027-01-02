using System.Text.Json;

namespace FHUCDownloader;

/// <summary>What the app remembers between runs (%LOCALAPPDATA%\FHUCDownloader\state.json).</summary>
sealed class AppState
{
    /// <summary>(FHUC_DEV_DATA: another folder, so a test never touches the player's own state)</summary>
    public static readonly string DataDir = Environment.GetEnvironmentVariable("FHUC_DEV_DATA") is { Length: > 0 } dev ? dev :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FHUCDownloader");
    static string FilePath => Path.Combine(DataDir, "state.json");

    public const string PhaseNone = "", PhaseDownloading = "downloading", PhasePaused = "paused",
        PhaseDownloaded = "downloaded", PhaseInstalled = "installed";

    public string InstallDir { get; set; } = "";
    /// <summary>downloading = it was running when the app closed: continue automatically.</summary>
    public string Phase { get; set; } = PhaseNone;
    public string Account { get; set; } = "";
    /// <summary>"steam" = signed in with a Steam account, "ubisoft" = Ubisoft owner, anonymous Steam session.</summary>
    public string Mode { get; set; } = "";
    public bool Remember { get; set; } = true;
    public string ArchivePath { get; set; } = "";
    /// <summary>Set after "Check all game files": that puts Steam's files back, so FHU must be installed again.</summary>
    public bool ReinstallFhu { get; set; }
    /// <summary>The files came from a verify or an existing install: ask before applying the patch (instead of doing it by itself).</summary>
    public bool AskBeforePatch { get; set; }
    /// <summary>The patch is being applied: if the app closes during the install, the next start does it again.</summary>
    public bool PatchPending { get; set; }
    /// <summary>
    /// A "Verify game files" was started and hasn't completed (paused, stopped, the app closed). If it left files that
    /// aren't whole, the launcher offers Finish verify instead of Play.
    /// </summary>
    public bool VerifyActive { get; set; }
    /// <summary>false = English voices only (default, like a Ubisoft install).</summary>
    public bool AllLanguages { get; set; }
    /// <summary>Look for a new version when the app opens (only a line in the footer).</summary>
    public bool UpdateNotice { get; set; } = true;

    public static AppState Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppState>(File.ReadAllText(FilePath)) ?? new AppState();
        }
        catch { /* broken file: start fresh */ }
        return new AppState();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }
}
