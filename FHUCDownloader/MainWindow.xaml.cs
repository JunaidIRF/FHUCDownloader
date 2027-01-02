using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using QRCoder;

namespace FHUCDownloader;

partial class MainWindow : Window
{
    public const string WindowTitle = "For Honor: Unchained";

    internal readonly AppState state = AppState.Load();

    // sign in
    readonly GuiAuthenticator auth = new();
    TaskCompletionSource<string> codeWait;
    string pendingPassword;
    bool signingIn, switchingGuardMode, passwordShown;
    internal readonly TextBox[] cells = new TextBox[5];

    // download
    CancellationTokenSource pauseCts;
    Task downloadTask;
    bool closingAfterStop, verifyNext, verifying;
    int autoRetries;
    readonly Queue<(DateTime T, long Net, long Done, long Checked)> samples = new();
    /// <summary>The last progress tick was still in a checking step (see UpdateProgress).</summary>
    bool wasChecking;
    readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    DispatcherTimer retryTimer;

    // install
    internal bool installing;
    /// <summary>Where the Unchained folder goes for the install on the update card (null = next to it, LinkedInstall.DefaultFolder).</summary>
    internal string twinChoice;
    /// <summary>How a game that's already here is set up (asked first, for every folder that's picked).</summary>
    internal enum SetupMode { Ask, Separate, Direct }
    internal SetupMode setupMode;
    string archivePath = "";

    // log
    readonly List<string> logLines = new();
    readonly object logLock = new();

    // closing
    bool closeConfirmed, sessionEnding;

    /// <summary>The page on screen (null while starting).</summary>
    FrameworkElement currentPage;

    /// <summary>Developer render: show the dock as if a download had started.</summary>
    internal bool forceDock;

    public MainWindow()
    {
        InitializeComponent();
        Title = WindowTitle;

        art.Source = LoadBitmap("hero.jpg");
        logoPinned.Source = LeftAlignedLogo(LoadBitmap("logo.png"));

        // ---- title bar
        btnMin.Click += (_, _) => WindowState = WindowState.Minimized;
        btnClose.Click += (_, _) => Close();
        btnLog.Click += (_, _) => ShowLog(logOverlay.Visibility != Visibility.Visible);
        chip.Click += (_, _) =>
        {
            if (signedIn)
            {
                accountMenu.PlacementTarget = chip;
                accountMenu.IsOpen = true;
            }
            else
            {
                afterSession = null; // sign in on purpose; Back returns
                ShowLoginPage();
            }
        };
        miSignOut.Click += async (_, _) => await SignOutAsync();
        btnBack.Click += (_, _) => LeaveSignIn();
        btnLoginBack.Click += (_, _) => LeaveSignIn();
        btnOwnerBack.Click += (_, _) => LeaveSignIn();

        // ---- sign in
        inUser.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; FocusPassword(); } };
        inPass.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; btnSignIn.RaiseClick(); } };
        inPassPlain.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; btnSignIn.RaiseClick(); } };
        btnReveal.Content = new Icon { Kind = "eye", Size = 17 };
        btnReveal.Click += (_, _) => ShowPassword(!passwordShown);
        btnSignIn.Click += async (_, _) => await SignInClickedAsync();
        btnQrRetry.Click += (_, _) => StartQr();
        lnkUbisoft.Click += async (_, _) => await UbisoftRouteAsync();
        chkRemember.IsChecked = state.Remember;
        // a waiting QR code was made with the old choice: get a new one
        chkRemember.Checked += async (_, _) => await RestartQrAsync();
        chkRemember.Unchecked += async (_, _) => await RestartQrAsync();

        for (var i = 0; i < cells.Length; i++) cells[i] = MakeCodeCell(i);
        btnCode.Click += (_, _) => SubmitCode();
        lnkGuardCancel.Click += (_, _) => CancelSignIn();
        lnkGuardSwitch.Click += async (_, _) => await SwitchGuardModeAsync();

        // ---- ownership
        btnUbi.Click += async (_, _) => await VerifyUbisoftAsync();
        lnkOtherAccount.Click += async (_, _) => await SignOutAsync(keepPending: true);

        // ---- download
        chkLanguages.IsChecked = state.AllLanguages;
        chkLanguages.Checked += (_, _) => LanguagesChanged();
        chkLanguages.Unchecked += (_, _) => LanguagesChanged();
        btnBrowse.Click += (_, _) => BrowseFolder();
        // a way to set it up was picked: back to the two; paused download: change its folder; otherwise: point at an install that's already here
        lnkLocate.Click += (_, _) =>
        {
            if (dlUpdate.Visibility == Visibility.Visible || dlDirect.Visibility == Visibility.Visible)
            {
                ChooseMode(SetupMode.Ask);
                return;
            }
            var dir = inDir.Text.Trim();
            if (Path.IsPathFullyQualified(dir) && SteamEngine.HasStarted(dir)) LocateGame();
            else ChooseExisting();
        };
        btnChooseExisting.Click += (_, _) => { if (foundInstall != null) UseExisting(foundInstall); else ChooseExisting(); };
        lnkPickOther.Click += (_, _) => ChooseExisting();
        btnUpdateChange.Click += (_, _) => ChooseExisting();
        lnkModeChange.Click += (_, _) => ChooseExisting();
        btnDirectChange.Click += (_, _) => ChooseExisting();
        btnModeSeparate.Click += (_, _) => ChooseMode(SetupMode.Separate);
        btnModeDirect.Click += (_, _) => ChooseMode(SetupMode.Direct);
        btnChooseFresh.Click += (_, _) =>
        {
            freshChosen = true;
            dlStatus.Clear();
            UpdateDock();
            UpdateIdleButton();
            Dispatcher.BeginInvoke(() => inDir.Focus(), DispatcherPriority.Input);
        };
        inDir.TextChanged += (_, _) => { UpdateSpace(); UpdateDock(); UpdateIdleButton(); };
        btnMain.Click += async (_, _) => await MainButtonAsync();


        // the two main buttons get the icon that goes with their current text, wherever the text is set
        var contentProp = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(Button));
        foreach (var b in new[] { btnMain, btnInstall })
        {
            contentProp.AddValueChanged(b, (_, _) => Ui.SetIcon(b, MainIcon(b.Content)));
            Ui.SetIcon(b, MainIcon(b.Content));
        }

        // ---- launcher
        lnkChangeFolder.Click += (_, _) => LocateGame();
        btnArchive.Click += (_, _) => ChooseArchive();
        btnInstall.Click += async (_, _) => await InstallOrPlayAsync();
        miRemoveFhu.Click += async (_, _) => await RemoveFromFolderAsync();
        lnkCancelVerify.Click += async (_, _) =>
        {
            if (DirectSetupUnderWay) await CancelDirectAsync();
            else await CancelVerifyAsync();
        };
        btnTwinChange.Click += (_, _) => ChooseTwinFolder();
        lnkFreshInstead.Click += (_, _) =>
        {
            // the Unchained folder becomes a normal, full download (nothing shared)
            var twin = twinChoice ?? LinkedInstall.DefaultFolder(inDir.Text.Trim());
            freshChosen = true;
            twinStatus.Clear();
            inDir.Text = twin;
            UpdateDock();
            UpdateIdleButton();
        };
        btnSettings.Click += (_, _) =>
        {
            settingsMenu.PlacementTarget = btnSettings;
            settingsMenu.IsOpen = true;
        };
        miOpen.Click += (_, _) => OpenFolder(state.InstallDir);
        miTool.Click += (_, _) =>
        {
            var tool = FhuInstaller.OfflineToolPath(state.InstallDir);
            if (tool != null && File.Exists(tool))
                Process.Start(new ProcessStartInfo(tool) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(tool) });
        };
        miVerify.Click += async (_, _) => await VerifyFilesAsync();
        miReinstall.Click += async (_, _) =>
        {
            if (!await AskAsync("Reinstall the patch?", "Your name, settings and saves are kept.",
                    "Reinstall", "Cancel", Tone.Info, icon: "refresh-cw")) return;
            state.ReinstallFhu = true;
            state.AskBeforePatch = false;
            state.Save();
            RefreshDoneButtons();
            await AutoInstallAsync(manual: true);
        };

        // ---- details & dialogs
        btnCloseLog.Click += (_, _) => ShowLog(false);
        logList.ItemsSource = logEntries;
        logScrim.MouseLeftButtonDown += (_, _) => ShowLog(false); // click outside the panel to close it
        btnCopyLog.Click += (_, _) =>
        {
            lock (logLock) { if (logLines.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, logLines)); }
        };
        dlgYes.Click += (_, _) => CloseDialog(true);
        dlgNo.Click += (_, _) => CloseDialog(false);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (dlgOverlay.Visibility == Visibility.Visible) { CloseDialog(false); e.Handled = true; }
            else if (logOverlay.Visibility == Visibility.Visible) { ShowLog(false); e.Handled = true; }
        };

        InitUpdates();

        tick.Tick += (_, _) => UpdateProgress();
        SteamEngine.LineLogged += OnLogLine;
        SteamEngine.ConnectRetry += line => Dispatcher.BeginInvoke(() =>
        {
            var n = new string(line.Where(char.IsDigit).ToArray());
            var text = $"Can't reach Steam, retrying ({n}/10)…";
            if (currentPage == pageDownload) dlStatus.Set(text, Tone.Busy);
            else if (currentPage == pageLogin && qrTask != null) ShowQrState(QrState.Loading, text);
            else if (currentPage == pageLogin) loginStatus.Set(text, Tone.Busy);
        });
        if (Application.Current != null) Application.Current.SessionEnding += (_, _) => sessionEnding = true;

        ShowPage(null); // OnContentRendered picks the page (no network needed)
        ShowAuthView(viewCreds);
        SetAccount(null);
    }

    // ================================================================= window

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.RoundCorners(Hwnd);
    }

    IntPtr Hwnd => new WindowInteropHelper(this).Handle;

    static BitmapSource LoadBitmap(string resource)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = new MemoryStream(SteamEngine.ReadResource(resource));
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    /// <summary>
    /// The page logo: the official For Honor: Unchained letters, rearranged flush-left so they sit on the pages' left
    /// column like everything else (the original art is centred). FOR's F stem and UNCHAINED's U are moved onto HONOR's
    /// H stem; only the sword tip hangs left into the margin. Drawn into the same 598 x 246 frame as the original crop.
    /// </summary>
    static BitmapSource LeftAlignedLogo(BitmapSource art)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            // bands of the 640 x 360 art, drawn into the 598 x 246 crop (origin 20, 68); each line moved left by dx
            void Band(int x0, int y0, int x1, int y1, int dx) =>
                dc.DrawImage(new CroppedBitmap(art, new Int32Rect(x0, y0, x1 - x0, y1 - y0)), new Rect(x0 - dx - 20, y0 - 68, x1 - x0, y1 - y0));
            Band(225, 70, 440, 151, 165);  // FOR: its F stem (x 235) onto HONOR's H stem (x 70)
            Band(20, 151, 618, 260, 0);    // HONOR, the sword tip hanging left of the stem
            Band(90, 260, 572, 312, 31);   // UNCHAINED: its U (x 101) onto the stem
        }
        var rtb = new RenderTargetBitmap(598, 246, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }
    internal void ShowPage(FrameworkElement page)
    {
        currentPage = page;
        // the pinned logo would sit behind the sign-in card's dimmed art: the card is the page there
        logoPinned.Visibility = page == pageLogin || page == pageOwner ? Visibility.Collapsed : Visibility.Visible;
        foreach (var p in new FrameworkElement[] { pageLogin, pageOwner, pageDownload, pageDone })
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
        // the sign-in card has Back in its own footer
        btnBack.Visibility = Visibility.Collapsed; // the sign-in and ownership cards have Back in their footers
        authScrim.Visibility = page == pageLogin || page == pageOwner ? Visibility.Visible : Visibility.Collapsed;
        // "Sign in" in the title bar makes no sense on the sign-in page itself
        chip.Visibility = page != null && (signedIn || page != pageLogin) ? Visibility.Visible : Visibility.Collapsed;
        UpdateDock();
    }

    internal void ShowAuthView(FrameworkElement view)
    {
        foreach (var v in new[] { viewCreds, viewGuard })
            v.Visibility = v == view ? Visibility.Visible : Visibility.Collapsed;
        // the card's footer: Back + Ubisoft on the sign-in form, Cancel + "code / approval" switch under Steam Guard
        var guard = view == viewGuard;
        btnLoginBack.Visibility = lnkUbisoft.Visibility = guard ? Visibility.Collapsed : Visibility.Visible;
        lnkGuardCancel.Visibility = guard ? Visibility.Visible : Visibility.Collapsed;
        if (!guard) lnkGuardSwitch.Visibility = Visibility.Collapsed; // under Steam Guard, ShowGuardCode/ShowGuardPhone decide
    }

    /// <summary>A Steam account or the Ubisoft route is remembered (the chip offers Sign out, else Sign in).</summary>
    bool signedIn;

    internal void SetAccount(string name, bool ubisoft = false)
    {
        signedIn = ubisoft || !string.IsNullOrEmpty(name);
        lblAccount.Text = ubisoft ? "Ubisoft Connect owner" : signedIn ? name : "Sign in";
        chevron.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        miAccount.Header = ubisoft ? "Ubisoft Connect owner" : "Signed in as " + name;
        chip.Visibility = currentPage != null && (signedIn || currentPage != pageLogin) ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================================================================= start

    protected override async void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (DevChecks.Rendering) return; // drawn by a developer check: no page choice, no auto-resume
        // no network here: Steam is only contacted when a download or verify starts (EnsureSessionAsync)
        _ = LookForUpdateAsync(); // one question to GitHub, for the line in the footer
        try
        {
            await Task.Run(SteamEngine.Init);
        }
        catch (Exception ex)
        {
            ShowPage(pageLogin);
            loginStatus.Set("Could not load the download data: " + ex.Message, Tone.Bad);
            return;
        }
        SteamEngine.AllLanguages = state.AllLanguages;
        UpdateSizeTexts();
        inUser.Text = state.Account;
        if (string.IsNullOrEmpty(state.InstallDir))
            state.InstallDir = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "Games", "For Honor");
        inDir.Text = state.InstallDir;

        // who is remembered (shown only; nothing is checked until it's needed)
        if (state.Mode == "ubisoft") SetAccount(null, ubisoft: true);
        else if (state.Remember && SteamEngine.HasSavedLogin(state.Account)) SetAccount(state.Account);
        else SetAccount(null); // the chip shows "Sign in"
        GoMain(); // launcher, download page, or a download that was running continues (that one connects)
    }

    // ================================================================= Steam session, only when needed

    /// <summary>Connected and ownership checked in this run.</summary>
    bool sessionReady;
    /// <summary>What to run once the session is ready (the download/verify that asked for it).</summary>
    Func<Task> afterSession;

    /// <summary>
    /// Makes sure there is a Steam session for a download: the saved Steam login or the Ubisoft route
    /// (status on the download page), otherwise the sign-in page, which runs <paramref name="then"/> when done.
    /// Returns true when the caller can go on right away.
    /// </summary>
    async Task<bool> EnsureSessionAsync(Func<Task> then)
    {
        if (sessionReady) return true;
        afterSession = then;
#if DEBUG
        // developer test only (FHUC_DEV_ANON=1): the anonymous session the command-line checks use, instead of signing
        // in, so the setup's screens can be driven by UI Automation without anyone's account
        if (Environment.GetEnvironmentVariable("FHUC_DEV_ANON") == "1")
        {
            dlStatus.Set("Developer test: anonymous Steam session…", Tone.Busy);
            if (!await SteamEngine.SignInAnonymousAsync()) { dlStatus.Set("Anonymous session failed.", Tone.Bad); return false; }
            dlStatus.Clear();
            sessionReady = true;
            afterSession = null;
            return true;
        }
#endif
        if (state.Mode == "ubisoft")
        {
            await UbisoftRouteAsync();
            return false; // UbisoftRouteAsync runs afterSession when it is done
        }
        if (state.Remember && SteamEngine.HasSavedLogin(state.Account))
        {
            ShowPage(pageDownload);
            dlStatus.Set($"Signing in to Steam as {state.Account}…", Tone.Busy);
            btnMain.IsEnabled = false;
            var ok = await SteamEngine.SignInAsync(state.Account, null, true, PrepareAuth());
            btnMain.IsEnabled = true;
            if (ok)
            {
                dlStatus.Clear();
                await AfterSignInAsync(state.Account);
                return false; // AfterSignInAsync runs afterSession when ownership is confirmed
            }
            var err = SteamEngine.LastError ?? "Can't connect to Steam.";
            dlStatus.Set(err, Tone.Bad);
            // no internet: stay here with the error; an expired login: ask again
            if (!err.Contains("expired")) { afterSession = null; return false; }
            ShowLoginPage();
            loginStatus.Set(err, Tone.Bad);
            return false;
        }
        ShowLoginPage();
        return false;
    }

    internal void ShowLoginPage()
    {
        ShowAuthView(viewCreds);
        ShowPage(pageLogin);
        SetLoginBusy(false);
        StartQr();
        Dispatcher.BeginInvoke(() =>
        {
            if (string.IsNullOrEmpty(inUser.Text)) inUser.Focus();
            else FocusPassword();
        }, DispatcherPriority.Input);
    }

    /// <summary>The session is ready: continue with what asked for it, or go to the main page.</summary>
    async Task SessionReadyAsync()
    {
        sessionReady = true;
        var next = afterSession;
        afterSession = null;
        if (next != null) await next();
        else GoMain();
    }

    void LeaveSignIn()
    {
        CancelSignIn();
        afterSession = null;
        GoMain();
    }

    // ================================================================= sign in

    string Password
    {
        get => passwordShown ? inPassPlain.Text : inPass.Password;
        set { inPass.Password = value; inPassPlain.Text = value; }
    }

    void FocusPassword()
    {
        if (passwordShown) inPassPlain.Focus();
        else inPass.Focus();
    }

    void ShowPassword(bool show)
    {
        if (show == passwordShown) return;
        if (show) inPassPlain.Text = inPass.Password;
        else inPass.Password = inPassPlain.Text;
        passwordShown = show;
        inPassPlain.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        inPass.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        btnReveal.Content = new Icon { Kind = show ? "eye-off" : "eye", Size = 17 };
        btnReveal.ToolTip = show ? "Hide password" : "Show password";
        FocusPassword();
    }

    GuiAuthenticator PrepareAuth()
    {
        auth.AskCode = (isEmail, email, wrong) =>
        {
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.BeginInvoke(() =>
            {
                codeWait = tcs;
                ShowGuardCode(isEmail, email, wrong);
            });
            return tcs.Task;
        };
        auth.ShowPhoneApproval = () => Dispatcher.BeginInvoke(ShowGuardPhone);
        return auth;
    }

    internal void ShowGuardCode(bool isEmail, string email, bool wrong)
    {
        lblGuardTitle.Text = "Enter your code";
        lblGuardMsg.Text = isEmail
            ? $"Steam sent a code to {email}. Enter it to continue."
            : "Open the Steam Mobile App and enter the code shown under Steam Guard.";
        guardCodeArea.Visibility = Visibility.Visible;
        guardPhoneArea.Visibility = Visibility.Collapsed;
        foreach (var c in cells) c.Text = "";
        lnkGuardSwitch.Visibility = isEmail ? Visibility.Collapsed : Visibility.Visible;
        lnkGuardSwitch.Content = "Approve in the Steam app instead";
        if (wrong) guardStatus.Set("That code didn't work. Try again.", Tone.Bad);
        else guardStatus.Clear();
        ShowAuthView(viewGuard);
        Dispatcher.BeginInvoke(() => cells[0].Focus(), DispatcherPriority.Input);
    }

    internal void ShowGuardPhone()
    {
        lblGuardTitle.Text = "Approve the sign-in";
        lblGuardMsg.Text = "Open the Steam Mobile App and approve the sign-in request.";
        guardCodeArea.Visibility = Visibility.Collapsed;
        guardPhoneArea.Visibility = Visibility.Visible;
        lnkGuardSwitch.Visibility = Visibility.Visible;
        lnkGuardSwitch.Content = "Enter a code instead";
        guardStatus.Clear();
        ShowAuthView(viewGuard);
    }

    /// <summary>One box of the 5-character Steam Guard code: types forward, Backspace goes back, paste fills all.</summary>
    TextBox MakeCodeCell(int i)
    {
        var c = new TextBox { Style = (Style)FindResource("CodeCell"), Margin = new Thickness(0, 0, i < 4 ? 10 : 0, 0) };
        codeCells.Children.Add(c);
        c.GotKeyboardFocus += (_, _) => c.CaretIndex = c.Text.Length;
        c.PreviewTextInput += (_, e) =>
        {
            e.Handled = true;
            var ch = e.Text.FirstOrDefault(char.IsLetterOrDigit);
            if (ch == default) return;
            c.Text = char.ToUpperInvariant(ch).ToString();
            if (i < cells.Length - 1) cells[i + 1].Focus();
            if (cells.All(x => x.Text.Length == 1)) SubmitCode();
        };
        c.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Back:
                    e.Handled = true;
                    if (c.Text.Length > 0) c.Text = "";
                    else if (i > 0) { cells[i - 1].Text = ""; cells[i - 1].Focus(); }
                    break;
                case Key.Left when i > 0: e.Handled = true; cells[i - 1].Focus(); break;
                case Key.Right when i < cells.Length - 1: e.Handled = true; cells[i + 1].Focus(); break;
                case Key.Enter: e.Handled = true; SubmitCode(); break;
                case Key.Space: e.Handled = true; break;
            }
        };
        DataObject.AddPastingHandler(c, (_, e) =>
        {
            e.CancelCommand();
            if (e.DataObject.GetData(DataFormats.UnicodeText) is not string s) return;
            var chars = s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray();
            for (int k = 0, j = i; k < chars.Length && j < cells.Length; k++, j++) cells[j].Text = chars[k].ToString();
            var next = Math.Min(cells.Length - 1, i + chars.Length);
            cells[next].Focus();
            if (cells.All(x => x.Text.Length == 1)) SubmitCode();
        });
        return c;
    }

    /// <summary>
    /// Ubisoft Connect owners: no Steam account. Runs the Ubisoft check (Ownership.cs) first;
    /// only when it says yes, an anonymous Steam session is opened for the download.
    /// </summary>
    async Task UbisoftRouteAsync()
    {
        // remembered Ubisoft owner on a download: progress on the download page; from the link: on the sign-in page
        var onDownload = currentPage == pageDownload || (state.Mode == "ubisoft" && afterSession != null);
        if (!onDownload) await StopQrAsync(); // the anonymous session needs the Steam connection
        void Status(string text, bool bad = false)
        {
            if (onDownload)
            {
                ShowPage(pageDownload);
                dlStatus.Set(text, bad ? Tone.Bad : Tone.Busy);
            }
            else
            {
                ShowPage(pageLogin);
                SetLoginBusy(!bad && text != null, bad ? null : text);
                if (bad) loginStatus.Set(text, Tone.Bad);
            }
        }

        Status("Checking Ubisoft ownership…");
        var (owned, msg) = await UbisoftOwnership.CheckAsync(this);
        if (!owned)
        {
            Status(msg, bad: true);
            if (state.Mode == "ubisoft") { state.Mode = ""; state.Save(); SetAccount(null); }
            afterSession = null;
            StartQr();
            return;
        }
        Status("Connecting to Steam…");
        var ok = await SteamEngine.SignInAnonymousAsync();
        if (!onDownload) SetLoginBusy(false);
        if (!ok)
        {
            Status(SteamEngine.LastError ?? "Can't connect to Steam.", bad: true);
            afterSession = null;
            StartQr();
            return;
        }
        if (onDownload) dlStatus.Clear();
        state.Mode = "ubisoft";
        state.Account = "";
        state.Save();
        SetAccount(null, ubisoft: true);
        await SessionReadyAsync();
    }

    internal void SetLoginBusy(bool busy, string message = null)
    {
        signingIn = busy;
        inUser.IsEnabled = inPass.IsEnabled = inPassPlain.IsEnabled = btnReveal.IsEnabled = chkRemember.IsEnabled =
            btnSignIn.IsEnabled = lnkUbisoft.IsEnabled = !busy;
        btnSignIn.Content = busy ? "Signing in…" : "Sign in";
        loginStatus.Set(message ?? "", busy ? Tone.Busy : Tone.Bad);
    }

    async Task SignInClickedAsync()
    {
        var user = inUser.Text.Trim();
        if (user.Length == 0) { loginStatus.Set("Enter your Steam account name.", Tone.Bad); inUser.Focus(); return; }
        if (Password.Length == 0) { loginStatus.Set("Enter your password.", Tone.Bad); FocusPassword(); return; }
        pendingPassword = Password;
        auth.PreferCode = false;
        await StopQrAsync(); // one Steam connection at a time
        await RunPasswordSignInAsync(user);
    }

    async Task RunPasswordSignInAsync(string user)
    {
        SetLoginBusy(true, "Connecting to Steam…");
        var ok = await SteamEngine.SignInAsync(user, pendingPassword, chkRemember.IsChecked == true, PrepareAuth());
        if (switchingGuardMode) return; // a new attempt was started by SwitchGuardModeAsync
        SetLoginBusy(false);
        ShowAuthView(viewCreds);
        codeWait = null;
        if (!ok)
        {
            loginStatus.Set(SteamEngine.LastError, Tone.Bad);
            StartQr(); // the QR code comes back next to the form
            return;
        }
        pendingPassword = null;
        Password = "";
        await AfterSignInAsync(SteamEngine.SignedInAccount ?? user);
    }

    async Task SwitchGuardModeAsync()
    {
        // phone approval <-> typed code: SteamKit decides this when the session starts, so restart it
        if (pendingPassword == null) return;
        switchingGuardMode = true;
        auth.PreferCode = !auth.PreferCode;
        codeWait?.TrySetResult(null);
        SteamEngine.Disconnect();
        await Task.Delay(300);
        switchingGuardMode = false;
        await RunPasswordSignInAsync(inUser.Text.Trim());
    }

    void SubmitCode()
    {
        var code = string.Concat(cells.Select(c => c.Text)).Trim();
        if (code.Length == 0 || codeWait == null) return;
        guardStatus.Set("Checking the code…", Tone.Busy);
        var w = codeWait;
        codeWait = null;
        w.TrySetResult(code);
    }

    void CancelSignIn()
    {
        codeWait?.TrySetResult(null);
        codeWait = null;
        if (qrTask != null) { qrSeq++; qrTask = null; } // a waiting QR code ends quietly
        SteamEngine.Disconnect();
        ShowAuthView(viewCreds);
    }

    // ---- QR code: the right-hand panel of the sign-in page ------------------------------------
    // It starts when the page opens, and Steam refreshes the code while it waits. Steam allows one connection at a
    // time, so a password sign-in, the Ubisoft route, Back or a changed "Keep me signed in" stop it first.
    // qrSeq tells a stopped session apart from the current one, so a late finish can't touch the new one.

    Task qrTask;
    int qrSeq;

    internal enum QrState { Idle, Loading, Ready, Failed }

    void StartQr()
    {
        if (qrTask != null || DevChecks.Rendering || currentPage != pageLogin || viewCreds.Visibility != Visibility.Visible) return;
        var seq = ++qrSeq;
        ShowQrState(QrState.Loading);
        qrTask = RunQrAsync(seq);
    }

    async Task RunQrAsync(int seq)
    {
        var ok = await SteamEngine.SignInQrAsync(chkRemember.IsChecked == true,
            url => Dispatcher.BeginInvoke(() => { if (seq == qrSeq) ShowQr(url); }));
        if (seq != qrSeq) return; // stopped on purpose
        qrTask = null;
        if (!ok)
        {
            var err = SteamEngine.LastError;
            ShowQrState(QrState.Failed, err == null || err == "Sign-in failed." ? "Couldn't get a code from Steam." : err);
            return;
        }
        ShowQrState(QrState.Idle);
        await AfterSignInAsync(SteamEngine.SignedInAccount);
    }

    /// <summary>Ends a waiting QR sign-in and waits until it has let go of the Steam connection.</summary>
    async Task StopQrAsync()
    {
        var t = qrTask;
        if (t == null) return;
        qrSeq++;
        qrTask = null;
        SteamEngine.Disconnect();
        await Task.WhenAny(t, Task.Delay(5000));
        ShowQrState(QrState.Idle);
    }

    /// <summary>"Keep me signed in" changed: a waiting code was made with the old choice, so get a new one.</summary>
    async Task RestartQrAsync()
    {
        if (qrTask == null) return;
        await StopQrAsync();
        StartQr();
    }

    internal void ShowQrState(QrState s, string message = null)
    {
        qrSpin.Visibility = s == QrState.Loading ? Visibility.Visible : Visibility.Collapsed;
        qrImage.Visibility = s == QrState.Ready ? Visibility.Visible : Visibility.Collapsed;
        qrPlate.Background = s == QrState.Ready ? Brushes.White : Theme.Brush("C.FieldHover");
        btnQrRetry.Visibility = s == QrState.Failed ? Visibility.Visible : Visibility.Collapsed;
        lblQrMsg.Foreground = s == QrState.Failed ? Theme.Brush("C.Error") : Theme.Brush("C.Bone45");
        lblQrMsg.Text = s switch
        {
            QrState.Failed => message,
            QrState.Idle => "Paused while you sign in with your password.",
            QrState.Loading => message ?? "Getting a code from Steam…",
            _ => "Scan with the Steam Mobile App to sign in.",
        };
    }

    internal void ShowQr(string url)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.L);
        var png = new PngByteQRCode(data).GetGraphic(8, new byte[] { 0x14, 0x12, 0x0F, 255 }, new byte[] { 255, 255, 255, 255 }, false);
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = new MemoryStream(png);
        bi.EndInit();
        bi.Freeze();
        qrImage.Source = bi;
        ShowQrState(QrState.Ready);
    }

    async Task AfterSignInAsync(string account)
    {
        account ??= inUser.Text.Trim();
        state.Remember = chkRemember.IsChecked == true;
        state.Account = account ?? "";
        state.Mode = "steam";
        state.Save();
        SetAccount(account);
        ShowOwnerChecking(account);

        bool owns;
        try { owns = await SteamEngine.OwnsForHonorAsync(); }
        catch { owns = false; }
        if (owns)
        {
            await SessionReadyAsync();
            return;
        }
        ShowOwnerNotFound(account);
    }

    internal void ShowOwnerChecking(string account)
    {
        ownerSpin.Visibility = Visibility.Visible;
        ownerIcon.Visibility = Visibility.Collapsed;
        lblOwnerTitle.Text = "Checking your library";
        lblOwnerMsg.Text = $"Looking for For Honor on {account}'s Steam account…";
        ownerActions.Visibility = lnkOtherAccount.Visibility = Visibility.Collapsed;
        ubiStatus.Clear();
        ShowPage(pageOwner);
    }

    internal void ShowOwnerNotFound(string account)
    {
        ownerSpin.Visibility = Visibility.Collapsed;
        ownerIcon.Visibility = Visibility.Visible;
        lblOwnerTitle.Text = "For Honor isn't on this account";
        lblOwnerMsg.Text = $"{account} doesn't own For Honor on Steam. If you own it on Ubisoft Connect, verify that instead.";
        ownerActions.Visibility = lnkOtherAccount.Visibility = Visibility.Visible;
        ShowPage(pageOwner);
    }

    async Task VerifyUbisoftAsync()
    {
        btnUbi.IsEnabled = false;
        ubiStatus.Set("Checking…", Tone.Busy);
        var (owned, msg) = await UbisoftOwnership.CheckAsync(this);
        btnUbi.IsEnabled = true;
        if (owned) { ubiStatus.Clear(); await SessionReadyAsync(); return; }
        ubiStatus.Set(msg, Tone.Bad);
    }

    /// <summary>
    /// Forgets the account (Steam login or Ubisoft route) and opens the sign-in page; Back returns to the app.
    /// keepPending = a download is waiting for a session ("Use another Steam account"): continue it after signing in.
    /// </summary>
    async Task SignOutAsync(bool keepPending = false)
    {
        if (downloadTask != null)
        {
            if (!await AskAsync("Sign out?", "The download pauses until you sign in again.", "Sign out", "Cancel", Tone.Warn, icon: "log-out"))
                return;
            pauseCts?.Cancel();
            await downloadTask;
        }
        SteamEngine.Disconnect();
        SteamEngine.ForgetLogin(state.Account);
        sessionReady = false;
        if (state.Phase == AppState.PhaseDownloading) state.Phase = AppState.PhasePaused;
        state.Account = "";
        state.Mode = "";
        state.Save();
        Password = "";
        if (!keepPending) afterSession = null;
        SetAccount(null);
        ShowLoginPage();
    }

    // ================================================================= download

    void GoMain()
    {
        var dir = state.InstallDir;
        if (DirectInstall.UndoPending(dir)) FinishUndo(dir);
        // the saved folder already has the patch (and no download is running there): straight to the launcher
        if (state.Phase != AppState.PhaseDownloading && Directory.Exists(dir) && FhuInstaller.IsInstalled(dir) && !state.ReinstallFhu)
        {
            state.Phase = AppState.PhaseInstalled;
            state.Save();
        }
        if ((state.Phase == AppState.PhaseDownloaded || state.Phase == AppState.PhaseInstalled) && Directory.Exists(dir))
        {
            GoDone();
            return;
        }
        ShowPage(pageDownload);
        lblDlTitle.Text = "Install For Honor";
        UpdateSpace();
        var started = SteamEngine.HasStarted(dir);
        graph.Clear();
        if (started)
        {
            var done = SteamEngine.BytesAlreadyComplete(dir);
            bar.Value = SteamEngine.DownloadSize == 0 ? 0 : done / (double)SteamEngine.DownloadSize;
            bar.Paused = true;
            lblPct.Text = $"{bar.Value * 100:0.0}";
            lblAmount.Text = FmtPair(done, SteamEngine.DownloadSize);
            lblDockState.Text = "Paused";
            lblDockFile.Text = "";
            btnMain.Content = "Resume";
            lblDlTitle.Text = PausedTitle();
        }
        else
        {
            bar.Value = 0;
            lblPct.Text = "0.0";
            lblAmount.Text = "";
        }
        SetStats(null, null, null);
        SetDownloadUi(false);
        UpdateIdleButton();
        // the app was closed during a download: continue it (this one connects to Steam)
        if (state.Phase == AppState.PhaseDownloading && started && downloadTask == null)
            _ = StartDownloadAsync(false, auto: true);
    }

    internal void UpdateSizeTexts()
    {
        UpdateSpace(); // "Required" follows the voice-languages choice
    }

    void LanguagesChanged()
    {
        state.AllLanguages = SteamEngine.AllLanguages = chkLanguages.IsChecked == true;
        state.Save();
        UpdateSizeTexts();
    }

    /// <summary>The dock shows while a download runs or one has started in this folder (paused), and while the patch installs.</summary>
    internal void UpdateDock()
    {
        if (dock == null) return;
        var dir = inDir.Text.Trim();
        var downloadShown = currentPage == pageDownload &&
                            (forceDock || downloadTask != null || (Path.IsPathFullyQualified(dir) && SteamEngine.HasStarted(dir)));
        var show = downloadShown || (currentPage == pageDone && installing);
        dock.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        dockStats.Visibility = dockGraph.Visibility = downloadShown ? Visibility.Visible : Visibility.Collapsed;
        // with the graph the dock is taller: the figures on top, clear air, then the graph on the floor
        dockContent.Margin = new Thickness(64, 22, 64, downloadShown ? 70 : 20);
        // before a folder is chosen: the two ways in (an install that's already here, or a fresh download)
        var isGame = Path.IsPathFullyQualified(dir) && SteamEngine.IsGameFolder(dir);
        var choices = currentPage == pageDownload && !downloadShown && !freshChosen && !isGame;
        dlChoices.Visibility = choices ? Visibility.Visible : Visibility.Collapsed;
        // a game that's here: first the two ways to set it up, then the one that was picked
        var update = currentPage == pageDownload && !downloadShown && isGame;
        var modes = update && setupMode == SetupMode.Ask;
        var direct = update && setupMode == SetupMode.Direct;
        dlModes.Visibility = modes ? Visibility.Visible : Visibility.Collapsed;
        dlDirect.Visibility = direct ? Visibility.Visible : Visibility.Collapsed;
        lblModePath.Text = lblDirectPath.Text = ShortPath(dir);
        lblModePath.ToolTip = lblDirectPath.ToolTip = dir;
        dlActions.Visibility = choices || modes ? Visibility.Collapsed : Visibility.Visible;
        if (choices)
        {
            lblDlTitle.Text = "Set up For Honor";
            RefreshFoundInstall();
        }
        // an install that's already here: its own card (folder, space) instead of the fresh-download form
        var separate = update && setupMode == SetupMode.Separate;
        dlUpdate.Visibility = separate ? Visibility.Visible : Visibility.Collapsed;
        lblUpdatePath.Text = ShortPath(dir);
        lblUpdatePath.ToolTip = dir;
        if (separate)
        {
            var steam = dir.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);
            var ubi = !steam && dir.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase);
            var what = steam ? "Steam install" : ubi ? "Ubisoft Connect install" : "install";
            lblUpSource.Text = "Your " + what;
            var twin = twinChoice ?? LinkedInstall.DefaultFolder(dir);
            lblTwinPath.Text = ShortPath(twin);
            lblTwinPath.ToolTip = twin;
            lblUpNote.Text = $"Your {what} stays as it is. Unchained shares its game files.";
            var why = LinkedInstall.CannotLink(dir, twin);
            if (why != null) twinStatus.Set(why, Tone.Bad);
            else twinStatus.Clear();
            // can't share from there at all: a separate full copy is the way in (and the space / sharing lines don't apply)
            var driveProblem = why != null && LinkedInstall.DriveProblem(dir, twin);
            lnkFreshInstead.Visibility = driveProblem ? Visibility.Visible : Visibility.Collapsed;
            lblUpNote.Visibility = lblTwinSpace.Visibility = driveProblem ? Visibility.Collapsed : Visibility.Visible;
            lnkFreshInstead.Content = $"Download a separate copy instead ({Fmt(SteamEngine.DownloadSize)})";
        }
        // with the dock up, the folder form gives way to a one-line summary
        dlForm.Visibility = downloadShown || choices || update ? Visibility.Collapsed : Visibility.Visible;
        chkLanguages.Visibility = downloadShown || choices || modes ? Visibility.Collapsed : Visibility.Visible;
        dlTarget.Visibility = downloadShown ? Visibility.Visible : Visibility.Collapsed;
        lblTarget.Text = dir;
        lnkLocate.Content = downloadShown ? "Change folder" : separate || direct ? "Back" : "I already have For Honor";
        // a verify or repair of an installed game: Cancel (back to the launcher) instead of Change folder
        var checkRun = currentPage == pageDownload && (state.VerifyActive || repairing);
        // a folder that's being patched directly: the way back out, at any time
        var directRun = DirectSetupUnderWay;
        lnkCancelVerify.Visibility = checkRun || directRun ? Visibility.Visible : Visibility.Collapsed;
        // running: nothing to switch to
        lnkLocate.Visibility = downloadTask != null || checkRun || directRun ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ChooseMode(SetupMode mode)
    {
        setupMode = mode;
        twinStatus.Clear();
        directStatus.Clear();
        dlStatus.Clear();
        UpdateSpace();
        UpdateDock();
        UpdateIdleButton();
    }

    /// <summary>A fresh download was picked on the choice page (the form shows from then on).</summary>
    internal bool freshChosen;
    /// <summary>For Honor found on this PC (Steam libraries, Ubisoft Connect), looked up once when the choices first show.</summary>
    internal string foundInstall;
    internal bool foundChecked;

    void RefreshFoundInstall()
    {
        if (!foundChecked)
        {
            foundChecked = true;
            foundInstall = ExistingInstall.Find();
        }
        // where it is, in words (the full path, which can be long, is the tooltip)
        lblExistingSub.Text = foundInstall != null ? "In your " + WhereIs(foundInstall) : "Steam or Ubisoft Connect, any version.";
        lblExistingSub.ToolTip = foundInstall;
        lnkPickOther.Visibility = foundInstall != null ? Visibility.Visible : Visibility.Collapsed;
        lblFreshSub.Text = $"A full install from Steam, {Fmt(SteamEngine.DownloadSize)}.";
    }

    /// <summary>A long path shortened in the middle, so its end (the folder's own name) stays readable.</summary>
    static string ShortPath(string p, int max = 46)
    {
        if (p.Length <= max) return p;
        var parts = p.TrimEnd('\\').Split('\\');
        return parts.Length <= 3 ? p : $"{parts[0]}\\…\\{parts[^2]}\\{parts[^1]}";
    }

    /// <summary>"Steam library on E:", "Ubisoft Connect games on D:", or the folder's drive and name.</summary>
    static string WhereIs(string dir)
    {
        var drive = Path.GetPathRoot(dir)?.TrimEnd('\\') ?? "";
        if (dir.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase)) return $"Steam library on {drive}";
        if (dir.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase)) return $"Ubisoft Connect games on {drive}";
        return $"{Path.GetFileName(dir.TrimEnd('\\'))} folder on {drive}";
    }

    /// <summary>Main button and hint for a folder that isn't downloading yet: new download or existing game.</summary>
    internal void UpdateIdleButton()
    {
        if (downloadTask != null || retryTimer?.IsEnabled == true) return;
        var dir = inDir.Text.Trim();
        if (Path.IsPathFullyQualified(dir) && SteamEngine.HasStarted(dir)) return; // "Resume" stays
        if (Path.IsPathFullyQualified(dir) && SteamEngine.IsGameFolder(dir))
        {
            btnMain.Content = setupMode == SetupMode.Direct ? "Patch" : "Set up";
            if (dlChoices.Visibility != Visibility.Visible) lblDlTitle.Text = "Set up Unchained";
            if (dlStatus.Tone != Tone.Busy) dlStatus.Clear(); // the update card's steps say what happens
        }
        else
        {
            btnMain.Content = "Download";
            if (dlChoices.Visibility != Visibility.Visible) lblDlTitle.Text = "Install For Honor";
            if (dlStatus.Tone != Tone.Busy) dlStatus.Clear();
        }
    }

    async Task MainButtonAsync()
    {
        if (downloadTask != null)
        {
            btnMain.IsEnabled = false;
            btnMain.Content = "Pausing…";
            pauseCts?.Cancel();
            return;
        }
        // a game that's already here: Unchained in its own folder next to it
        if (dlUpdate.Visibility == Visibility.Visible)
        {
            await SetupLinkedAsync();
            return;
        }
        if (dlDirect.Visibility == Visibility.Visible)
        {
            await SetupDirectAsync();
            return;
        }
        await StartDownloadAsync(verifyNext, auto: false);
    }

    /// <summary>
    /// "Set up" on the update card: the Unchained folder is made next to the game (LinkedInstall) and downloaded into,
    /// sharing the game's files. The game's own folder is only ever read.
    /// </summary>
    async Task SetupLinkedAsync()
    {
        var retail = inDir.Text.Trim();
        var twin = twinChoice ?? LinkedInstall.DefaultFolder(retail);
        var why = LinkedInstall.CannotLink(retail, twin);
        if (why != null)
        {
            twinStatus.Set(why, Tone.Bad);
            return;
        }
        try
        {
            var root = Path.GetPathRoot(twin)!;
            var free = (ulong)new DriveInfo(root).AvailableFreeSpace;
            var need = LinkedInstall.SpaceNeeded(retail, SteamEngine.IncludedFiles) + 1UL * 1024 * 1024 * 1024;
            if (free < need)
            {
                await AskAsync("Not enough space", $"{root.TrimEnd('\\')} needs {Fmt(need)} free and has {Fmt(free)}. Free up some space first.",
                    "OK", null, Tone.Warn, icon: "hard-drive");
                return;
            }
        }
        catch
        {
            twinStatus.Set("That drive is not available.", Tone.Bad);
            return;
        }
        try
        {
            LinkedInstall.Create(retail, twin);
        }
        catch (Exception ex)
        {
            twinStatus.Set("Couldn't make the Unchained folder: " + ex.Message, Tone.Bad);
            return;
        }
        twinStatus.Clear();
        // from here on the app works in the Unchained folder; the patch follows the download by itself
        state.AskBeforePatch = false;
        state.ReinstallFhu = false;
        state.PatchPending = false;
        state.InstallDir = twin;
        state.Save();
        inDir.Text = twin;
        await StartDownloadAsync(false, auto: true);
    }

    /// <summary>
    /// "Patch" on the direct card: the folder itself is brought to build 70.737 and patched (DirectInstall). Asked twice:
    /// first that it should be a copy, with the choice about the undo, then whether to go ahead.
    /// </summary>
    async Task SetupDirectAsync()
    {
        var dir = inDir.Text.Trim();
        directStatus.Clear();
        if (FhuInstaller.GameRunning())
        {
            directStatus.Set("Close For Honor first.", Tone.Bad);
            return;
        }
        if (!await AskAsync("Make sure this is a copy",
                "This changes the game files in this folder. Make sure it's a copy of your game and not the live game you play online.",
                "Continue", "Cancel", Tone.Warn, focusNo: true, check: "Keep the original files so I can undo it",
                checkNote: $"   about {Fmt(DirectInstall.UndoSize(dir, SteamEngine.IncludedFiles))}"))
            return;
        var undo = dlgCheck.IsChecked == true;
        if (!await AskAsync("Are you sure?",
                $"{ShortPath(dir)} will be patched. " +
                (undo ? "You can undo it later with Remove Unchained in the settings menu." : "The original files aren't kept, so you can't undo it here."),
                "Patch it", "Cancel", Tone.Warn, focusNo: true))
            return;
        if (FhuInstaller.GameRunning()) // the questions can stay open for a while
        {
            directStatus.Set("Close For Honor first.", Tone.Bad);
            return;
        }
        try
        {
            var root = Path.GetPathRoot(dir)!;
            var free = (ulong)new DriveInfo(root).AvailableFreeSpace;
            var need = DirectInstall.SpaceNeeded(dir, SteamEngine.IncludedFiles) + 1UL * 1024 * 1024 * 1024;
            if (free < need)
            {
                await AskAsync("Not enough space", $"{root.TrimEnd('\\')} needs {Fmt(need)} free and has {Fmt(free)}. Free up some space first.",
                    "OK", null, Tone.Warn, icon: "hard-drive");
                return;
            }
        }
        catch
        {
            directStatus.Set("That drive is not available.", Tone.Bad);
            return;
        }
        try
        {
            await Task.Run(() => DirectInstall.Create(dir, undo));
        }
        catch (Exception ex)
        {
            directStatus.Set("Can't write to this folder: " + ex.Message, Tone.Bad);
            return;
        }
        state.AskBeforePatch = false;
        state.ReinstallFhu = false;
        state.PatchPending = false;
        state.InstallDir = dir;
        state.Save();
        await StartDownloadAsync(false, auto: true);
    }

    /// <summary>The folder on the download page is being patched directly and isn't done: it can still be put back.</summary>
    bool DirectSetupUnderWay
    {
        get
        {
            var dir = inDir.Text.Trim();
            return currentPage == pageDownload && Path.IsPathFullyQualified(dir) && (downloadTask != null || SteamEngine.HasStarted(dir)) &&
                   DirectInstall.IsDirect(dir) && !DirectInstall.IsComplete(dir);
        }
    }

    /// <summary>"Cancel" while a folder is being patched directly: stops, and puts every file back.</summary>
    async Task CancelDirectAsync()
    {
        if (!await AskAsync("Cancel the setup?", "Your original game files go back to where they were.", "Cancel setup", "Go on", Tone.Warn, focusNo: true, icon: "log-out")) return;
        if (!DirectSetupUnderWay) return; // it finished while the question was open
        lnkCancelVerify.IsEnabled = btnMain.IsEnabled = false;
        try
        {
            retryTimer?.Stop();
            if (downloadTask != null)
            {
                dlStatus.Set("Stopping…", Tone.Busy);
                pauseCts?.Cancel();
                while (downloadTask != null) await Task.Delay(50); // StartDownloadAsync records how it stopped
                retryTimer?.Stop();
            }
            if (!DirectSetupUnderWay) return; // it was done before it could be stopped: the patch goes on
            await UndoDirectAsync(state.InstallDir, dlStatus);
        }
        finally
        {
            lnkCancelVerify.IsEnabled = btnMain.IsEnabled = true;
        }
    }

    static string TakenOut(string dir) => dir.TrimEnd('\\') + " (Unchained files)";

    /// <summary>Puts a directly patched folder back as it was, and shows it as the game it is again.</summary>
    async Task UndoDirectAsync(string dir, StatusRow status)
    {
        if (FhuInstaller.GameRunning())
        {
            status.Set("Close For Honor first.", Tone.Bad);
            return;
        }
        status.Set("Putting the original files back…", Tone.Busy);
        bool whole;
        try
        {
            whole = await Task.Run(() => DirectInstall.Undo(dir, TakenOut(dir)));
        }
        catch (Exception ex)
        {
            status.Set("Couldn't put everything back yet: " + ex.Message + " Try again.", Tone.Bad);
            return;
        }
        UseFolder(dir);
        dlStatus.Set(whole ? "Done. The game in this folder is as it was before."
            : "The original files are back, but the game was updated in between. Verify it in Steam or Ubisoft Connect to finish.", whole ? Tone.Good : Tone.Warn);
    }

    /// <summary>"Change" for the Unchained folder: any new or empty folder on the game's drive.</summary>
    void ChooseTwinFolder()
    {
        var retail = inDir.Text.Trim();
        var d = new OpenFolderDialog
        {
            Title = "Choose where the Unchained folder goes (on the same drive as the game)",
            InitialDirectory = Path.GetDirectoryName(retail.TrimEnd('\\')) ?? "",
        };
        if (d.ShowDialog(this) != true) return;
        var p = d.FolderName;
        if (Directory.Exists(p) && !LinkedInstall.IsLinked(p) && Directory.EnumerateFileSystemEntries(p).Any())
            p = Path.Combine(p, Path.GetFileName(retail.TrimEnd('\\')) + " Unchained");
        twinChoice = p;
        UpdateDock();
    }

    async Task StartDownloadAsync(bool verifyAll, bool auto)
    {
        retryTimer?.Stop();
        var dir = inDir.Text.Trim();
        if (!await ValidateFolderAsync(dir, auto)) return;
        // first moment Steam is needed: sign in now (saved login, Ubisoft route, or the sign-in page,
        // which comes back here when done)
        if (!sessionReady)
        {
            if (!await EnsureSessionAsync(() => StartDownloadAsync(verifyAll, auto: true))) return;
        }
        ShowPage(pageDownload);
        state.InstallDir = dir;
        state.Phase = AppState.PhaseDownloading;
        state.Save();
        verifyNext = false;
        verifying = verifyAll;
        lblDlTitle.Text = repairing ? "Repairing Unchained" : verifyAll || state.VerifyActive ? "Verifying game files"
            : LinkedInstall.IsLinked(dir) || DirectInstall.IsDirect(dir) ? "Setting up Unchained" : state.AskBeforePatch ? "Updating For Honor" : "Installing For Honor";

        pauseCts = new CancellationTokenSource();
        var t = SteamEngine.DownloadAsync(dir, verifyAll, pauseCts.Token);
        downloadTask = t;
        SetDownloadUi(true);
        samples.Clear();
        graph.Clear();
        bar.Paused = false;
        dlStatus.Clear();
        lblDockState.Text = "Connecting";
        lblDockFile.Text = "";
        NativeMethods.KeepAwake(true);
        tick.Start();

        var (result, error) = await t;
        downloadTask = null;
        // a verify that rewrote any file may have put Steam's versions back over files the patch replaces: from that
        // moment the patch counts as not installed (saved now, so a stop / close / crash can't leave Play showing)
        if ((verifyAll || state.VerifyActive) && SteamEngine.FilesChanged > 0) state.ReinstallFhu = true;
        if (result == SteamEngine.Result.Done) state.VerifyActive = false;
        state.Save();
        tick.Stop();
        NativeMethods.KeepAwake(false);
        UpdateProgress();

        if (closingAfterStop)
        {
            // stays "downloading" so the next start continues by itself
            state.Save();
            closeConfirmed = true;
            Close();
            return;
        }

        SetDownloadUi(false);
        SetStats(null, null, null); // stopped: nothing is moving, so no figures
        lblDockFile.Text = "";
        switch (result)
        {
            case SteamEngine.Result.Done:
                autoRetries = 0;
                state.Phase = AppState.PhaseDownloaded;
                // "Check all game files" put Steam's versions back over the files FHU replaces
                if (verifyAll) state.ReinstallFhu = true;
                state.Save();
                NativeMethods.TaskbarProgress(Hwnd, NativeMethods.TaskbarState.None);
                System.Media.SystemSounds.Asterisk.Play();
                AfterDownload();
                break;
            case SteamEngine.Result.Paused:
                lblDlTitle.Text = PausedTitle();
                autoRetries = 0;
                state.Phase = AppState.PhasePaused;
                state.Save();
                bar.Paused = true;
                btnMain.Content = "Resume";
                lblDockState.Text = "Paused";
                dlStatus.Set("Paused. Resume any time; finished files are kept.", Tone.Info);
                NativeMethods.TaskbarProgress(Hwnd, NativeMethods.TaskbarState.Paused, bar.Value);
                break;
            default:
                state.Phase = AppState.PhasePaused;
                state.Save();
                bar.Paused = true;
                btnMain.Content = "Resume";
                lblDockState.Text = "Interrupted";
                lblDlTitle.Text = PausedTitle();
                NativeMethods.TaskbarProgress(Hwnd, NativeMethods.TaskbarState.Error, bar.Value);
                if (autoRetries < 5)
                {
                    autoRetries++;
                    var left = 15 * autoRetries;
                    dlStatus.Set($"{error}  Retrying in {left} s…", Tone.Bad);
                    retryTimer?.Stop();
                    retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    retryTimer.Tick += async (_, _) =>
                    {
                        if (--left > 0) { dlStatus.Set($"{error}  Retrying in {left} s…", Tone.Bad); return; }
                        retryTimer.Stop();
                        await StartDownloadAsync(false, auto: true);
                    };
                    retryTimer.Start();
                }
                else
                {
                    dlStatus.Set(error, Tone.Bad);
                }
                break;
        }
        UpdateDock();
    }

    async Task<bool> ValidateFolderAsync(string dir, bool auto)
    {
        if (dir.Length == 0 || !Path.IsPathFullyQualified(dir))
        {
            dlStatus.Set("Enter a full path, like D:\\Games\\For Honor.", Tone.Bad);
            return false;
        }
        if (auto || SteamEngine.HasStarted(dir)) return true;

        // a new download: enough space (an existing game only needs room for the files that differ)
        var isGame = SteamEngine.IsGameFolder(dir);
        try
        {
            var root = Path.GetPathRoot(dir)!;
            var free = (ulong)new DriveInfo(root).AvailableFreeSpace;
            var need = isGame ? SteamEngine.ExtraSpaceNeeded(dir) : SteamEngine.DownloadSize;
            const ulong reserve = 2UL * 1024 * 1024 * 1024;
            if (free < need + reserve)
            {
                await AskAsync("Not enough space", $"{root.TrimEnd('\\')} needs {Fmt(need + reserve)} free and has {Fmt(free)}. Free up space or choose another drive.", "OK", null, Tone.Warn, icon: "hard-drive");
                return false;
            }
        }
        catch
        {
            dlStatus.Set("That drive is not available.", Tone.Bad);
            return false;
        }
        if (isGame)
        {
            // checking an existing install: ask before patching it at the end
            state.AskBeforePatch = true;
        }
        else if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
        {
            if (!await AskAsync("Folder isn't empty", "Files with the same names as the game's are replaced.",
                    "Continue", "Cancel", Tone.Warn, icon: "folder-open"))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Cancel on a verify or repair: stop it (the same clean stop as Pause) and go back to the launcher, which says
    /// what's left. Checking only reads, so a stop there changes nothing; a file being rewritten is off the resume
    /// journal until it's whole, so the launcher knows to offer Finish verify (or Repair) instead of Play.
    /// </summary>
    async Task CancelVerifyAsync()
    {
        lnkCancelVerify.IsEnabled = btnMain.IsEnabled = false;
        // noted before stopping: the repair clears its own flags as it ends
        var wasRepair = repairing || SteamEngine.OnlyFiles != null;
        try
        {
            if (downloadTask != null)
            {
                dlStatus.Set("Stopping…", Tone.Busy);
                pauseCts?.Cancel();
                while (downloadTask != null) await Task.Delay(50); // StartDownloadAsync records how it stopped
            }
            retryTimer?.Stop();
            var dir = state.InstallDir;
            var unfinished = SteamEngine.IsDownloadUnfinished(dir);
            string message;
            var tone = Tone.Info;
            if (wasRepair)
                message = DirectInstall.IsDirect(dir) ? "Repair stopped. Finish it before playing." : "Repair stopped. Nothing of your Steam install was touched.";
            else if (unfinished)
            {
                message = "Verify stopped part way: some files aren't whole yet. Finish it before playing.";
                tone = Tone.Warn;
            }
            else
            {
                state.VerifyActive = false;
                message = state.ReinstallFhu ? "Verify stopped. Some files were replaced, so the patch has to be installed again."
                    : "Verify cancelled. Nothing was changed.";
            }
            state.Phase = AppState.PhaseInstalled; // the launcher says what's left (Finish verify / Repair / Install patch / Play)
            state.AskBeforePatch = false;
            state.Save();
            dlStatus.Clear();
            GoDone();
            installStatus.Set(message, tone);
        }
        finally
        {
            lnkCancelVerify.IsEnabled = btnMain.IsEnabled = true;
        }
    }

    void SetDownloadUi(bool running)
    {
        inDir.IsEnabled = btnBrowse.IsEnabled = lnkLocate.IsEnabled = chkLanguages.IsEnabled = !running;
        // gold is for starting; pausing is a quiet action
        btnMain.Style = (Style)FindResource(running ? "Btn.Secondary" : "Btn.Primary");
        lnkLocate.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        btnMain.IsEnabled = true;
        if (running) btnMain.Content = "Pause";
        UpdateDock();
    }

    /// <summary>The dock's live figures. A figure that doesn't apply right now (null) is hidden, not shown as a dash.</summary>
    internal void SetStats(string net, string disk, string eta, string peak = null)
    {
        lblSpeed.Text = net ?? "";
        lblPeak.Text = peak ?? "";
        statNet.Visibility = net == null ? Visibility.Collapsed : Visibility.Visible;
        lblDisk.Text = disk ?? "";
        statDisk.Visibility = disk == null ? Visibility.Collapsed : Visibility.Visible;
        lblEta.Text = eta ?? "";
        statEta.Visibility = eta == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void UpdateProgress()
    {
        long done = SteamEngine.SizeDone, total = Math.Max(1, SteamEngine.SizeTotal), net = SteamEngine.NetBytes, chk = SteamEngine.CheckedBytes;
        var status = SteamEngine.Status;
        var now = DateTime.UtcNow;
        var checking = status is "Checking files" or "Loading the file list" or "Connecting" or "Sharing game files";
        // a new step (checking → downloading): fresh figures and a fresh graph. The last seconds of the check count
        // whole files as done at once, which read as a huge disk speed for the download's first seconds, and the
        // check's fast reads would set the graph's scale for a download that's much slower.
        if (wasChecking && !checking)
        {
            samples.Clear();
            graph.Clear();
        }
        wasChecking = checking;
        samples.Enqueue((now, net, done, chk));
        while (samples.Count > 12) samples.Dequeue();

        var frac = done / (double)total;
        bar.Indeterminate = downloadTask != null && checking && done == 0;
        bar.Value = frac;
        lblPct.Text = $"{frac * 100:0.0}";
        lblAmount.Text = FmtPair((ulong)done, (ulong)total);

        if (downloadTask == null) return;
        NativeMethods.TaskbarProgress(Hwnd, NativeMethods.TaskbarState.Normal, frac);

        if (checking)
        {
            lblDockState.Text = status;
            lblDockFile.Text = status == "Checking files" ? "Comparing the files on disk with the manifest" : "";
            // checking reads the files already on disk: its read speed (on the graph's disk line) and the time the
            // check needs; nothing comes from the network yet, so that figure isn't shown
            var f0 = samples.Peek();
            var dt0 = (now - f0.T).TotalSeconds;
            if (status == "Checking files" && dt0 >= 1)
            {
                var readRate = Math.Max(0, (chk - f0.Checked) / dt0);
                graph.Add(0, readRate);
                SetStats(null, readRate > 0 ? $"{Fmt((ulong)readRate)}/s" : null,
                    readRate > 1 << 20 ? FmtEta(TimeSpan.FromSeconds((total - done) / readRate)) : null);
            }
            else SetStats(null, null, null);
            return;
        }

        var first = samples.Peek();
        var dt = (now - first.T).TotalSeconds;
        if (dt >= 1)
        {
            var netRate = Math.Max(0, (net - first.Net) / dt);
            var doneRate = (done - first.Done) / dt;
            var eta = doneRate > 1 ? TimeSpan.FromSeconds((total - done) / doneRate) : TimeSpan.Zero;
            graph.Add(netRate, Math.Max(0, doneRate)); // network in, game files written
            SetStats($"{Fmt((ulong)netRate)}/s", $"{Fmt((ulong)Math.Max(0, doneRate))}/s", eta > TimeSpan.Zero ? FmtEta(eta) : null,
                graph.Peak > 0 ? $"Peak {Fmt((ulong)graph.Peak)}/s" : null);
        }
        lblDockState.Text = verifying ? "Verifying & downloading" : "Downloading";
        lblDockFile.Text = SteamEngine.CurrentFile ?? "";
    }

    internal void UpdateSpace()
    {
        var dir = inDir.Text.Trim();
        try
        {
            if (!Path.IsPathFullyQualified(dir)) { spaceStats.Visibility = Visibility.Collapsed; SpaceProblem(null); return; }
            var root = Path.GetPathRoot(dir)!;
            var free = (ulong)new DriveInfo(root).AvailableFreeSpace;
            var started = SteamEngine.HasStarted(dir);
            var existing = !started && SteamEngine.IsGameFolder(dir);
            // an existing game: what its Unchained folder needs on top of the shared files
            var linkedNeed = existing ? LinkedInstall.SpaceNeeded(dir, SteamEngine.IncludedFiles) : 0;
            var need = started ? 0 : !existing ? SteamEngine.DownloadSize
                : setupMode == SetupMode.Direct ? DirectInstall.SpaceNeeded(dir, SteamEngine.IncludedFiles) : linkedNeed;
            var enough = free >= need;
            spaceStats.Visibility = Visibility.Visible;
            // an unfinished download already has its space: only "free" matters then
            needStat.Visibility = started ? Visibility.Collapsed : Visibility.Visible;
            lblNeed.Text = Fmt(need);
            // an existing game only grows by what's missing or smaller than in build 70.737
            lblNeedLabel.Text = existing ? "Extra space" : "Required";
            lblFreeLabel.Text = "Free on " + root.TrimEnd('\\');
            lblFree.Text = Fmt(free);
            lblFree.Foreground = enough ? Theme.Brush("C.Bone") : Theme.Brush("C.Error");
            // the update card says it in one line under the Unchained folder
            lblModeSeparate.Text = $"Makes a separate Unchained folder that shares the big files. Takes about {Fmt(linkedNeed)}.";
            lblDirectSpace.Text = $"Needs {Fmt(need)} on {root.TrimEnd('\\')} ({Fmt(free)} free)";
            lblDirectSpace.Foreground = enough ? Theme.Brush("C.Bone55") : Theme.Brush("C.Error");
            lblTwinSpace.Text = $"Takes {Fmt(need)} on {root.TrimEnd('\\')} ({Fmt(free)} free)";
            lblTwinSpace.Foreground = enough ? Theme.Brush("C.Bone55") : Theme.Brush("C.Error");
            SpaceProblem(enough ? null : "Not enough space on this drive.");
        }
        catch
        {
            spaceStats.Visibility = Visibility.Collapsed;
            SpaceProblem("That drive is not available.");
        }
    }

    void SpaceProblem(string text)
    {
        lblSpace.Text = text ?? "";
        lblSpace.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void BrowseFolder()
    {
        var d = new OpenFolderDialog
        {
            Title = "Choose a folder for For Honor",
            InitialDirectory = Directory.Exists(inDir.Text) ? inDir.Text : "",
        };
        if (d.ShowDialog(this) != true) return;
        var p = d.FolderName;
        // picked a drive or a general folder: put the game in its own For Honor folder
        if (!p.EndsWith("For Honor", StringComparison.OrdinalIgnoreCase) &&
            !File.Exists(Path.Combine(p, "ForHonor.exe")) && !SteamEngine.HasStarted(p) &&
            Directory.Exists(p) && Directory.EnumerateFileSystemEntries(p).Any())
            p = Path.Combine(p, "For Honor");
        inDir.Text = p;
    }

    async Task VerifyFilesAsync()
    {
        if (installing) return;
        if (!await AskAsync("Verify game files?",
                "Files that differ from build 70.737 are downloaded again, then the patch is reapplied.", "Verify", "Cancel", Tone.Info, icon: "shield-check")) return;
        state.AskBeforePatch = true;
        state.VerifyActive = true;
        state.Save();
        lblDlTitle.Text = "Verifying game files";
        ShowPage(pageDownload);
        inDir.Text = state.InstallDir;
        await StartDownloadAsync(true, auto: true);
    }

    // ================================================================= done / install

    /// <summary>Installed and not invalidated by "Check all game files".</summary>
    bool FhuInstalledNow => FhuInstaller.IsInstalled(state.InstallDir) && !state.ReinstallFhu;

    /// <summary>The launcher page. Only shows; installing happens after a download (AfterDownload) or by a button.</summary>
    internal void GoDone()
    {
        ShowPage(pageDone);
        if (string.IsNullOrEmpty(state.ArchivePath) || !File.Exists(state.ArchivePath))
            state.ArchivePath = FhuInstaller.FindArchive(state.InstallDir) ?? "";
        archivePath = state.ArchivePath;
        // a newer version of this app was unpacked: the package that came with it, not the one of last time
        var own = Path.Combine(AppContext.BaseDirectory, FhuInstaller.ArchiveName);
        if (File.Exists(own)) archivePath = own;
        installStatus.Clear();
        CheckShared();
        RefreshDoneButtons();
        ShowShareNote();
        // a patch install that was running when the app closed: do it again
        if (state.PatchPending && !FhuInstalledNow) _ = AutoInstallAsync();
    }

    /// <summary>A download or verify just finished: apply the patch (fresh download) or ask (verify / existing game).</summary>
    void AfterDownload()
    {
        // a repair of a folder that's patched directly: complete again, from now on watched as it is
        if (FhuInstalledNow && DirectInstall.IsDirect(state.InstallDir)) DirectInstall.Completed(state.InstallDir);
        GoDone();
        if (FhuInstalledNow) return;
        if (!state.AskBeforePatch)
        {
            state.PatchPending = true;
            state.Save();
            _ = AutoInstallAsync(); // a fresh download: get the package if needed, then install
            return;
        }
        Dispatcher.BeginInvoke(async () =>
        {
            var verified = state.ReinstallFhu;
            var yes = await AskAsync(verified ? "Files verified" : "Download complete",
                verified ? "Reapply the Unchained patch now?" : "Install the Unchained patch now?",
                "Install patch", "Not now", Tone.Good, icon: "circle-check");
            state.AskBeforePatch = false;
            if (yes)
            {
                state.PatchPending = true;
                state.Save();
                await AutoInstallAsync(manual: true);
            }
            else
            {
                state.Save();
                installStatus.Clear();
            }
        });
    }

    /// <summary>Change folder: any folder (see UseFolder). Nothing is checked or downloaded here.</summary>
    void LocateGame()
    {
        if (downloadTask != null || installing) return;
        var d = new OpenFolderDialog
        {
            Title = "Choose your For Honor folder, or a folder for a new download",
            InitialDirectory = Directory.Exists(state.InstallDir) ? state.InstallDir : "",
        };
        if (d.ShowDialog(this) != true) return;
        UseFolder(d.FolderName);
    }

    /// <summary>"I have For Honor installed": pick the game's folder (the found install is the starting point).</summary>
    void ChooseExisting()
    {
        if (downloadTask != null || installing) return;
        var d = new OpenFolderDialog
        {
            Title = "Choose your For Honor folder (the one with ForHonor.exe in it)",
            InitialDirectory = foundInstall ?? (Directory.Exists(state.InstallDir) ? state.InstallDir : ""),
        };
        if (d.ShowDialog(this) != true) return;
        UseExisting(d.FolderName);
    }

    /// <summary>An existing install: it has to have the game (or an unfinished download of this app) in it.</summary>
    void UseExisting(string dir)
    {
        if (!SteamEngine.IsGameFolder(dir) && !SteamEngine.HasStarted(dir))
        {
            dlStatus.Set("There's no For Honor in that folder. Choose the one with ForHonor.exe in it.", Tone.Bad);
            return;
        }
        UseFolder(dir);
    }

    /// <summary>
    /// Switches to a folder:
    /// - an unfinished download of this app: download page (Resume)
    /// - For Honor with the patch: launcher page (Play)
    /// - For Honor without the patch (any build): download page in update mode (Verify &amp; update: only the files that
    ///   differ from build 70.737 are downloaded, then the patch is offered), so the patch never lands on another build
    /// - anything else (new / empty folder): download page with that folder (Download)
    /// </summary>
    void UseFolder(string dir)
    {
        if (DirectInstall.UndoPending(dir)) FinishUndo(dir);
        var unfinished = SteamEngine.IsDownloadUnfinished(dir);
        var isGame = !unfinished && SteamEngine.IsGameFolder(dir);
        // a general folder (e.g. D:\Games): the game goes into its own For Honor folder
        if (!unfinished && !isGame && !SteamEngine.HasStarted(dir) &&
            !dir.EndsWith("For Honor", StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
            dir = Path.Combine(dir, "For Honor");

        retryTimer?.Stop();
        state.InstallDir = dir;
        inDir.Text = dir;
        state.ReinstallFhu = false;
        state.AskBeforePatch = false;
        state.PatchPending = false;
        // a game folder that already has its Unchained folder (made by this app next to it): go there instead
        if (isGame && !FhuInstaller.IsInstalled(dir) && !LinkedInstall.IsLinked(dir))
        {
            var twin = LinkedInstall.DefaultFolder(dir);
            if (LinkedInstall.IsLinked(twin) &&
                string.Equals(LinkedInstall.SourceOf(twin), Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                UseFolder(twin);
                return;
            }
        }
        twinChoice = null;
        setupMode = SetupMode.Ask;
        var patched = isGame && FhuInstaller.IsInstalled(dir);
        if (!unfinished && !isGame) freshChosen = true; // a folder for a new download: straight to the form
        state.Phase = unfinished ? AppState.PhasePaused : patched ? AppState.PhaseInstalled : AppState.PhaseNone;
        state.Save();
        dlStatus.Clear();
        if (patched) GoDone();
        else GoMain();
    }

    /// <summary>An undo that was interrupted (the app closed, a file in use) goes on before anything else: only moves, a moment.</summary>
    static void FinishUndo(string dir)
    {
        try { DirectInstall.Undo(dir, TakenOut(dir)); }
        catch { /* still in use: Remove Unchained / Cancel are still offered */ }
    }

    /// <summary>Finds the patch (next to the app, or Choose), then installs it.</summary>
    async Task AutoInstallAsync(bool manual = false)
    {
        if (installing) return;
        if (!File.Exists(archivePath))
        {
            var found = FhuInstaller.FindArchive(state.InstallDir);
            if (found == null && manual)
            {
                ChooseArchive();
                found = File.Exists(archivePath) ? archivePath : null;
            }
            if (found == null) return;
            archivePath = found;
        }
        await InstallAsync();
    }

    /// <summary>
    /// An Unchained folder that shares a retail install's files (LinkedInstall): the shared files Steam has changed in
    /// place since it was complete. Checked when the launcher opens and again right before every Play.
    /// </summary>
    List<string> changedShared = [];

    void CheckShared() =>
        changedShared = LinkedInstall.IsLinked(state.InstallDir) ? LinkedInstall.ChangedShared(state.InstallDir) : DirectInstall.Changed(state.InstallDir);

    internal void RefreshDoneButtons()
    {
        var installed = FhuInstalledNow;
        if (installed && state.Phase != AppState.PhaseInstalled)
        {
            state.Phase = AppState.PhaseInstalled;
            state.Save();
        }
        var dir = state.InstallDir;
        // a verify that was stopped while rewriting files: they aren't whole, so no Play until it's finished
        var finish = !installing && state.VerifyActive && SteamEngine.IsDownloadUnfinished(dir);
        var repair = installed && !installing && !finish && changedShared.Count > 0;
        btnInstall.Content = installing ? "Installing…" : finish ? "Finish verify" : repair ? "Repair" : installed ? "Play" : "Install patch";
        btnInstall.FontSize = installed && !installing && !repair && !finish ? 17 : 15;
        pkgCard.Visibility = installed || installing || finish ? Visibility.Collapsed : Visibility.Visible;
        repairCard.Visibility = repair || finish ? Visibility.Visible : Visibility.Collapsed;
        if (finish)
        {
            lblRepairTitle.Text = "Verify not finished";
            lblRepairSub.Text = "Some game files were being replaced when it stopped. Finishing only redoes those files.";
        }
        else if (repair)
        {
            lblRepairTitle.Text = DirectInstall.IsDirect(dir) ? "The game was updated" : "Steam updated shared files";
            lblRepairSub.Text = DirectInstall.IsDirect(dir)
                ? $"Unchained needs build 70.737. Repair brings it back ({Fmt(LinkedInstall.SizeOf(changedShared))})."
                : $"Repair downloads their build 70.737 versions ({Fmt(LinkedInstall.SizeOf(changedShared))}) " +
                                "into the Unchained folder. Your Steam install isn't touched.";
        }
        var tool = FhuInstaller.OfflineToolPath(dir);
        miTool.Visibility = installed && tool != null && File.Exists(tool) ? Visibility.Visible : Visibility.Collapsed;
        miReinstall.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        // a Steam / Ubisoft folder that an older version of this app patched in place: the way out
        // and a folder patched directly, as long as it can be put back
        miRemoveFhu.Visibility = !installing && (DirectInstall.CanUndo(dir) || (installed && !LinkedInstall.IsLinked(dir) && IsRetailFolder(dir))) ? Visibility.Visible : Visibility.Collapsed;
        lblDoneMsg.Text = dir;
        var source = LinkedInstall.SourceOf(dir);
        lblDoneMsg.ToolTip = source != null ? $"{dir}\nShares its game files with {source}" : dir;
        UpdatePackageCard();
    }

    /// <summary>
    /// Under the launcher's folder: for an Unchained folder that shares the game's files, what it really takes. Explorer
    /// shows it at full size (it counts a shared file in both folders), which looks like a second 116 GB copy.
    /// Measured off the UI thread; also keeps "About this folder.txt" in it up to date.
    /// </summary>
    void ShowShareNote()
    {
        var dir = state.InstallDir;
        var source = LinkedInstall.SourceOf(dir);
        if (source == null)
        {
            var patched = DirectInstall.IsComplete(dir);
            lblShareNote.Text = DirectInstall.CanUndo(dir) ? "Patched directly. The original files are kept." : "Patched directly.";
            lblShareNote.ToolTip = null;
            lblShareNote.Visibility = patched ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        var kind = LinkedInstall.SourceKind(source);
        lblShareNote.Text = $"Shares the game files with your {kind}.";
        lblShareNote.ToolTip = $"Windows Explorer counts a shared file in both folders, so this folder looks like a full copy. " +
                               $"The drive's free space shows what it really uses. More in \"{LinkedInstall.AboutFileName}\" in the folder.";
        lblShareNote.Visibility = Visibility.Visible;
        void Show(long own)
        {
            if (state.InstallDir == dir && own > 0)
                lblShareNote.Text = $"Shares the game files with your {kind}. Its own files: {Fmt((ulong)own)}.";
        }
        if (DevChecks.Rendering) { Show(LinkedInstall.Describe(dir)); return; }
        _ = Task.Run(() => LinkedInstall.Describe(dir)).ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) Show(t.Result); },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>A folder Steam or Ubisoft Connect manages (what an official install looks like).</summary>
    static bool IsRetailFolder(string dir) =>
        dir.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) || dir.Contains(@"\Ubisoft\", StringComparison.OrdinalIgnoreCase);

    /// <summary>A Repair is downloading: the changed shared files get their own build 70.737 version.</summary>
    bool repairing;

    async Task RepairAsync()
    {
        var dir = state.InstallDir;
        var files = changedShared.Where(SteamEngine.FileSizes.ContainsKey).ToList();
        if (changedShared.Count == 0 || downloadTask != null) return;
        if (files.Count == 0)
        {
            // patched directly, and an update only brought game data that 70.737 doesn't know: nothing to download
            try { await Task.Run(() => { DirectInstall.SetAside(dir); DirectInstall.Completed(dir); }); }
            catch (Exception ex) { installStatus.Set("Repair failed: " + ex.Message, Tone.Bad); return; }
            CheckShared();
            RefreshDoneButtons();
            return;
        }
        // out of the resume journal first: any later run (a resume, a restart) checks them chunk by chunk,
        // so a repair that stops part way can never be taken for done
        SteamEngine.ForgetDone(dir, files);
        SteamEngine.OnlyFiles = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        repairing = true;
        try
        {
            state.AskBeforePatch = false;
            state.Save();
            lblDlTitle.Text = "Repairing Unchained";
            ShowPage(pageDownload);
            inDir.Text = dir;
            await StartDownloadAsync(false, auto: true);
        }
        finally
        {
            SteamEngine.OnlyFiles = null;
            repairing = false;
        }
    }

    /// <summary>
    /// For an install an older version of this app patched in place: every file the patch put there (and the app's
    /// download state) moves to a folder next to it, nothing deleted. Then Steam checks the game files and puts the
    /// official versions back. Afterwards the folder is offered for Unchained the new way (its own linked folder).
    /// </summary>
    async Task RemoveFromFolderAsync()
    {
        var dir = state.InstallDir;
        if (FhuInstaller.GameRunning())
        {
            installStatus.Set("Close For Honor first.", Tone.Bad);
            return;
        }
        var dest = TakenOut(dir);
        if (DirectInstall.CanUndo(dir))
        {
            if (!await AskAsync("Remove Unchained from this folder?",
                    $"Your original game files go back. Unchained's files move to \"{Path.GetFileName(dest)}\" next to the folder, your saves included.",
                    "Remove", "Cancel", Tone.Warn, icon: "log-out")) return;
            btnInstall.IsEnabled = btnSettings.IsEnabled = lnkChangeFolder.IsEnabled = false;
            try { await UndoDirectAsync(dir, installStatus); }
            finally { btnInstall.IsEnabled = btnSettings.IsEnabled = lnkChangeFolder.IsEnabled = true; }
            return;
        }
        var steam = dir.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);
        if (!await AskAsync("Remove Unchained from this folder?",
                $"The patch's files move to \"{Path.GetFileName(dest)}\" next to it. Nothing is deleted, your Unchained saves included. " +
                (steam ? "Then Steam checks the game files and puts the official versions back." : "Then verify the game in Ubisoft Connect to put the official versions back."),
                "Remove", "Cancel", Tone.Warn, icon: "log-out"))
            return;
        try
        {
            await Task.Run(() => FhuInstaller.MoveOut(dir, dest));
        }
        catch (Exception ex)
        {
            installStatus.Set("Couldn't move the patch's files: " + ex.Message, Tone.Bad);
            return;
        }
        if (steam)
        {
            try { Process.Start(new ProcessStartInfo($"steam://validate/{SteamEngine.AppId}") { UseShellExecute = true }); }
            catch { /* Steam not installed here: the message below still says what to do */ }
        }
        UseFolder(dir); // an official install now: offered for Unchained in its own folder
        dlStatus.Set(steam ? "Unchained is out of that folder. Steam is checking the game files." :
            "Unchained is out of that folder. Verify the game in Ubisoft Connect to finish.", Tone.Good);
    }
    void UpdatePackageCard()
    {
        if (File.Exists(archivePath))
        {
            var fi = new FileInfo(archivePath);
            var nextToApp = string.Equals(Path.GetFullPath(fi.DirectoryName!).TrimEnd('\\'), AppContext.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            lblPkgName.Text = "Unchained patch";
            lblPkgSub.Text = nextToApp ? $"{fi.Name}, {Fmt((ulong)fi.Length)}" : $"{fi.Name}, {Fmt((ulong)fi.Length)}, in {fi.DirectoryName}";
            lblPkgSub.ToolTip = fi.FullName;
            lblPkgSub.Foreground = Theme.Brush("C.Bone55");
            pkgIcon.Kind = "package";
            pkgIcon.Foreground = Theme.Brush("C.Bone70");
            btnArchive.Content = "Change";
        }
        else
        {
            lblPkgName.Text = "Patch file not found";
            lblPkgSub.Text = $"{FhuInstaller.ArchiveName} should be next to the app.";
            lblPkgSub.ToolTip = null;
            lblPkgSub.Foreground = Theme.Brush("C.Bone55");
            pkgIcon.Kind = "circle-x";
            pkgIcon.Foreground = Theme.Brush("C.Error");
            btnArchive.Content = "Choose file";
        }
    }

    void ChooseArchive()
    {
        var d = new OpenFileDialog
        {
            Title = "Choose " + FhuInstaller.ArchiveName,
            Filter = "For Honor: Unchained package (*.7z)|*.7z",
            FileName = FhuInstaller.ArchiveName,
        };
        if (d.ShowDialog(this) != true) return;
        state.ArchivePath = archivePath = d.FileName;
        state.Save();
        RefreshDoneButtons();
    }

    async Task InstallOrPlayAsync()
    {
        if (state.VerifyActive && SteamEngine.IsDownloadUnfinished(state.InstallDir))
        {
            // Finish verify: only the files that aren't whole (they're off the resume journal) are checked and fixed
            lblDlTitle.Text = "Verifying game files"; // before the page shows, so its default title never flashes
            ShowPage(pageDownload);
            inDir.Text = state.InstallDir;
            await StartDownloadAsync(false, auto: true);
            return;
        }
        if (FhuInstalledNow && changedShared.Count > 0)
        {
            await RepairAsync();
            return;
        }
        if (FhuInstalledNow)
        {
            // Steam may have updated since the launcher opened: never start Unchained on files that aren't 70.737
            CheckShared();
            if (changedShared.Count > 0)
            {
                RefreshDoneButtons();
                installStatus.Set("The game was just updated. Repair it first.", Tone.Warn);
                return;
            }
        }
        if (FhuInstalledNow)
        {
            var bat = FhuInstaller.LauncherPath(state.InstallDir);
            Process.Start(new ProcessStartInfo(bat) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(bat) });
            installStatus.Set("Starting For Honor…", Tone.Busy);
            btnInstall.IsEnabled = false;
            await Task.Delay(4000);
            btnInstall.IsEnabled = true;
            if (installStatus.Tone == Tone.Busy) installStatus.Clear();
            return;
        }
        await AutoInstallAsync(manual: true);
    }

    async Task InstallAsync()
    {
        if (!File.Exists(archivePath))
        {
            ChooseArchive();
            if (!File.Exists(archivePath)) return;
        }
        var archive = archivePath;
        // not "installed" until it finished (a failed install leaves a half patch)
        state.ReinstallFhu = true;
        state.Save();
        installing = true;
        SetInstallUi(true);
        try
        {
            var progress = new Progress<(double Fraction, string File)>(p =>
            {
                bar.Value = p.Fraction;
                lblPct.Text = $"{p.Fraction * 100:0}";
                lblAmount.Text = p.File ?? "";
                NativeMethods.TaskbarProgress(Hwnd, NativeMethods.TaskbarState.Normal, p.Fraction);
            });
            await FhuInstaller.InstallAsync(archive, state.InstallDir, progress);
            await Updater.InstallKeptAsync(state.InstallDir);
            if (DirectInstall.IsDirect(state.InstallDir)) await Task.Run(() => DirectInstall.Completed(state.InstallDir));
            state.ReinstallFhu = false;
            state.AskBeforePatch = false;
            state.PatchPending = false;
            state.Phase = AppState.PhaseInstalled;
            state.ArchivePath = archive;
            state.Save();
            System.Media.SystemSounds.Asterisk.Play();
        }
        catch (Exception ex)
        {
            installStatus.Set("Install failed: " + ex.Message, Tone.Bad);
            NativeMethods.TaskbarProgress(Hwnd, NativeMethods.TaskbarState.Error, 1);
            return;
        }
        finally
        {
            installing = false;
            SetInstallUi(false);
        }
        NativeMethods.TaskbarProgress(Hwnd, NativeMethods.TaskbarState.None);
        RefreshDoneButtons();
        ShowShareNote();
        installStatus.Set("Patch installed. You're ready to play.", Tone.Good);
    }

    internal void SetInstallUi(bool on)
    {
        btnInstall.IsEnabled = btnArchive.IsEnabled = btnSettings.IsEnabled = lnkChangeFolder.IsEnabled = !on;
        if (on)
        {
            bar.Paused = bar.Indeterminate = false;
            bar.Value = 0;
            lblPct.Text = "0";
            lblDockState.Text = "Installing patch";
            lblAmount.Text = "";
            installStatus.Clear();
        }
        RefreshDoneButtons();
        UpdateDock();
    }

    /// <summary>A stopped download: a verify, an update of an existing install (it asks before patching), or a fresh install.</summary>
    string PausedTitle() => verifying || state.VerifyActive ? "Verification paused" : LinkedInstall.IsLinked(inDir.Text.Trim()) || DirectInstall.IsDirect(inDir.Text.Trim()) ? "Setup paused"
        : state.AskBeforePatch ? "Update paused" : "Installation paused";

    static string MainIcon(object content) => (content as string) switch
    {
        "Download" => "download",
        "Resume" or "Play" => "play",
        "Pause" => "pause",
        "Verify & update" => "refresh-cw",
        "Set up" or "Patch" => "package",
        "Repair" => "wrench",
        "Finish verify" => "shield-check",
        "Install patch" => "package",
        _ => "",
    };

    static string FmtPair(ulong done, ulong total)
    {
        const double M = 1024.0 * 1024, G = M * 1024;
        return total >= G ? $"{done / G:0.0} of {total / G:0.0} GB" : $"{done / M:0.0} of {total / M:0.0} MB";
    }

    static void OpenFolder(string dir)
    {
        if (Directory.Exists(dir)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    // ================================================================= dialogs

    TaskCompletionSource<bool> dlgWait;

    /// <summary>In-window question. no = null: a message with one button.</summary>
    /// <param name="icon">Lucide icon by the title; by default one that fits the tone.</param>
    /// <param name="check">A choice under the message, ticked at first: read dlgCheck after the answer.</param>
    internal Task<bool> AskAsync(string title, string message, string yes, string no, Tone tone = Tone.Info, bool focusNo = false, string icon = null,
        string check = null, string checkNote = null)
    {
        dlgWait?.TrySetResult(false);
        var tcs = new TaskCompletionSource<bool>();
        dlgWait = tcs;
        dlgTitle.Text = title;
        dlgNews.Visibility = Visibility.Collapsed;
        dlgMsg.Text = message;
        dlgYes.Content = yes;
        dlgNo.Content = no ?? "";
        dlgCheck.Visibility = check == null ? Visibility.Collapsed : Visibility.Visible;
        dlgCheck.IsChecked = true;
        dlgCheckText.Text = check ?? "";
        dlgCheckNote.Text = checkNote ?? "";
        dlgNo.Visibility = no == null ? Visibility.Collapsed : Visibility.Visible;
        dlgIcon.Kind = icon ?? tone switch { Tone.Warn => "triangle-alert", Tone.Bad => "circle-x", Tone.Good => "circle-check", _ => "info" };
        dlgIcon.Foreground = tone == Tone.Bad ? Theme.Brush("C.Error") : Theme.Brush("C.Bone");
        dlgOverlay.Visibility = Visibility.Visible;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Dispatcher.BeginInvoke(() => (focusNo && no != null ? dlgNo : dlgYes).Focus(), DispatcherPriority.Input);
        return tcs.Task;
    }

    internal void CloseDialog(bool result)
    {
        dlgOverlay.Visibility = Visibility.Collapsed;
        var t = dlgWait;
        dlgWait = null;
        t?.TrySetResult(result);
    }

    // ================================================================= log

    /// <summary>One row of the activity log panel.</summary>
    internal sealed record LogEntry(string Time, string Text, Brush Brush);

    readonly System.Collections.ObjectModel.ObservableCollection<LogEntry> logEntries = new();
    /// <summary>DepotDownloader's per-file progress (" 45.31% gameassetpc_00_aa.forge"): pinned as "Now", not listed.</summary>
    static readonly System.Text.RegularExpressions.Regex ProgressLine = new(@"^(\d{1,3}(?:\.\d+)?)%\s+(.+)$");
    static readonly System.Text.RegularExpressions.Regex FailureWords =
        new(@"fail|unable|error|exception|could not|cannot|denied", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    internal void OnLogLine(string line)
    {
        var time = DateTime.Now;
        lock (logLock)
        {
            // the full text, progress lines included, for Copy
            logLines.Add($"[{time:HH:mm:ss}] {line}");
            if (logLines.Count > 400) logLines.RemoveRange(0, logLines.Count - 400);
        }
        Dispatcher.BeginInvoke(() => AddLogEntry(time, line));
    }

    void AddLogEntry(DateTime time, string line)
    {
        var text = line?.Trim() ?? "";
        if (text.Length == 0) return;
        var m = ProgressLine.Match(text);
        if (m.Success)
        {
            lblLogNow.Text = $"{m.Groups[1].Value}%   {m.Groups[2].Value}";
            logNow.Visibility = Visibility.Visible;
            return;
        }
        var atEnd = logScroll.VerticalOffset >= logScroll.ScrollableHeight - 4; // keep following unless scrolled up
        logEntries.Add(new LogEntry(time.ToString("HH:mm:ss"), text,
            FailureWords.IsMatch(text) ? Theme.Brush("C.Error") : Theme.Brush("C.Bone70")));
        if (logEntries.Count > 300) logEntries.RemoveAt(0);
        logEmpty.Visibility = Visibility.Collapsed;
        if (atEnd) logScroll.ScrollToEnd();
    }

    internal void ShowLog(bool show)
    {
        logOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) Dispatcher.BeginInvoke(() => logScroll.ScrollToEnd(), DispatcherPriority.Loaded);
    }

    // ================================================================= closing

    protected override void OnClosing(CancelEventArgs e)
    {
        if (dlgOverlay.Visibility == Visibility.Visible && !closeConfirmed)
        {
            // a question is already open
            e.Cancel = true;
            return;
        }
        // ask first (not when Windows shuts down)
        if (!closeConfirmed && !sessionEnding && (installing || (downloadTask != null && !closingAfterStop)))
        {
            e.Cancel = true;
            _ = ConfirmCloseAsync();
            return;
        }
        if (downloadTask != null && !closingAfterStop)
        {
            // stop cleanly, then close; the next start continues it
            e.Cancel = true;
            closingAfterStop = true;
            Hide();
            pauseCts?.Cancel();
            _ = Task.Delay(15000).ContinueWith(_ => Environment.Exit(0)); // never hang on exit
            return;
        }
        if (signingIn) SteamEngine.Disconnect();
        base.OnClosing(e);
    }

    async Task ConfirmCloseAsync()
    {
        var ok = installing
            ? await AskAsync("Close while installing?", "You can install the patch again later.",
                "Close", "Keep installing", Tone.Warn, focusNo: true, icon: "triangle-alert")
            : await AskAsync("Close the launcher?", "The download continues the next time you open it.",
                "Close", "Keep downloading", Tone.Info, focusNo: true, icon: "circle-pause");
        if (!ok) return;
        closeConfirmed = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        retryTimer?.Stop();
        NativeMethods.KeepAwake(false);
        SteamEngine.Disconnect();
        base.OnClosed(e);
    }

    // ================================================================= formatting

    static string Fmt(ulong bytes)
    {
        const double K = 1024, M = K * 1024, G = M * 1024, T = G * 1024;
        return bytes >= T ? $"{bytes / T:0.00} TB" : bytes >= G ? $"{bytes / G:0.0} GB" : bytes >= M ? $"{bytes / M:0.0} MB" : $"{bytes / K:0} KB";
    }

    static string FmtEta(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return "< 1 min";
        if (t.TotalHours < 1) return $"{(int)t.TotalMinutes} min";
        return $"{(int)t.TotalHours} h {t.Minutes:00} min";
    }
}

static class ButtonExtensions
{
    /// <summary>Clicks a button from code, only if the user could click it.</summary>
    public static void RaiseClick(this Button b)
    {
        if (b.IsEnabled && b.IsVisible) b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }
}
