using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace FHUCDownloader;

/// <summary>New versions (Updater): a quiet line in the footer. It looks when the app opens, it never downloads by itself.</summary>
partial class MainWindow
{
    internal Updater.Release release;
    bool updating;

    void InitUpdates()
    {
        Updater.CleanUp();
        btnUpdate.Click += async (_, _) => await UpdateClickedAsync();
        ShowUpdateLine();
    }

    /// <summary>When the app opens (unless the player switched it off). No internet, no answer: nothing is said.</summary>
    async Task LookForUpdateAsync()
    {
        if (!state.UpdateNotice) return;
        release = await Updater.LatestAsync();
        ShowUpdateLine();
    }

    bool NewerThere => release != null && release.Version > Updater.Current(state.InstallDir);

    /// <summary>The line in the footer: what there is to say right now.</summary>
    internal void ShowUpdateLine(string text = null)
    {
        var news = text == null && NewerThere;
        btnUpdate.Content = text ?? (news ? $"Version {release.Version} is available" : "Check for updates");
        btnUpdate.Foreground = news ? Theme.Brush("C.Bone") : Theme.Brush("C.Bone45");
        updateDot.Visibility = news ? Visibility.Visible : Visibility.Collapsed;
        btnUpdate.ToolTip = $"You have version {Updater.Current(state.InstallDir)}";
    }

    async Task UpdateClickedAsync()
    {
        if (updating) return;
        if (!NewerThere)
        {
            updating = true;
            ShowUpdateLine("Looking…");
            release = await Updater.LatestAsync();
            updating = false;
            if (!NewerThere)
            {
                ShowUpdateLine(release == null ? "Couldn't reach GitHub" : $"You have the newest version, {Updater.Current(state.InstallDir)}");
                await Task.Delay(4000);
                if (!updating) ShowUpdateLine();
                return;
            }
            ShowUpdateLine();
        }
        await OfferUpdateAsync();
    }

    internal async Task OfferUpdateAsync()
    {
        var r = release;
        var size = Fmt((ulong)((r.Mod?.Size ?? 0) + (NeedsApp(r) ? r.App.Size : 0)));
        var answer = AskAsync($"Version {r.Version}", $"You have {Updater.Current(state.InstallDir)}." +
                (r.CanInstall ? $" The update is {size}. Your settings and saves stay." : ""), r.CanInstall ? "Update" : "Open the page", "Later", Tone.Info, icon: "download",
            check: "Tell me about new versions when I open this");
        dlgCheck.IsChecked = state.UpdateNotice;
        dlgNewsText.Text = r.Notes;
        dlgNews.ScrollToTop();
        dlgNews.Visibility = r.Notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var yes = await answer;
        if (state.UpdateNotice != (dlgCheck.IsChecked == true))
        {
            state.UpdateNotice = dlgCheck.IsChecked == true;
            state.Save();
        }
        if (!yes) return;
        if (!r.CanInstall)
        {
            if (r.Page.StartsWith("https://github.com/")) Process.Start(new ProcessStartInfo(r.Page) { UseShellExecute = true });
            return;
        }
        await UpdateAsync(r);
    }

    static bool NeedsApp(Updater.Release r) => r.App != null && r.Version > Updater.AppVersion;

    async Task UpdateAsync(Updater.Release r)
    {
        // a download of the game, a verify or an install is under way: not at the same time
        if (downloadTask != null || installing)
        {
            await AskAsync("Not now", "Wait until the download or the install is done, or pause it.", "OK", null, Tone.Warn);
            return;
        }
        var dir = state.InstallDir;
        var hasMod = Updater.ModVersion(dir) is { } mod && mod < r.Version;
        if (hasMod && FhuInstaller.GameRunning())
        {
            await AskAsync("Close For Honor first", "The update replaces files the game is using.", "OK", null, Tone.Warn);
            return;
        }
        updating = installing = true;
        var buttons = new[] { btnInstall, btnArchive, btnSettings, lnkChangeFolder, btnMain }.Where(b => b.IsEnabled).ToList();
        buttons.ForEach(b => b.IsEnabled = false);
        var restart = false;
        string wrong = null;
        try
        {
            var part = NeedsApp(r) ? 0.5 : 1.0;
            var zip = await Updater.DownloadAsync(r.Mod, new Progress<double>(p => ShowUpdateLine($"Downloading the update, {p * part * 100:0} %")));
            string app = null;
            if (NeedsApp(r)) app = await Updater.DownloadAsync(r.App, new Progress<double>(p => ShowUpdateLine($"Downloading the update, {50 + p * 50:0} %")));
            if (hasMod)
            {
                if (FhuInstaller.GameRunning()) throw new InvalidOperationException("Close For Honor, then try again.");
                ShowUpdateLine("Updating Unchained…");
                await Updater.InstallAsync(zip, dir, null);
            }
            if (app != null)
            {
                await Task.Run(() => Updater.ReplaceApp(app));
                restart = true;
            }
        }
        catch (Exception ex) { wrong = ex is System.Net.Http.HttpRequestException or OperationCanceledException ? "No connection to GitHub. Try again later." : ex.Message; }
        finally
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background); // the last progress line
            updating = installing = false;
            buttons.ForEach(b => b.IsEnabled = true);
            ShowUpdateLine();
            RefreshDoneButtons();
        }
        if (wrong != null)
        {
            await AskAsync("The update didn't work", wrong + " Nothing is lost, you can do it again.", "OK", null, Tone.Bad);
            return;
        }
        if (!restart)
        {
            await AskAsync($"Version {r.Version} is in", "You're ready to play.", "OK", null, Tone.Good);
            return;
        }
        await AskAsync($"Version {r.Version} is in", "The launcher starts anew now.", "OK", null, Tone.Good);
        closeConfirmed = true;
        Program.LetGo(); // the new one may open its window
        Updater.Restart();
        Close();
    }
}
