using System.Windows;

namespace FHUCDownloader;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // same number formats everywhere ("45.3%", "115.8 GB"), like before
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;

#if DEBUG
        // developer checks (no window): --test-install <archive> <dir>, --test-resume <dir> <file>, --render <dir> [game dir]
        if (args.Length >= 3 && args[0] == "--test-install")
        {
            Environment.Exit(DevChecks.TestInstall(args[1], args[2]));
            return;
        }
        if (args.Length >= 3 && args[0] == "--test-resume")
        {
            Environment.Exit(DevChecks.TestResume(args[1], args[2]));
            return;
        }
        if (args.Length >= 4 && args[0] == "--verify-timed")
        {
            Environment.Exit(DevChecks.VerifyTimed(args[1], args[2], args[3]));
            return;
        }
        if (args.Length >= 2 && args[0] == "--drive-kind")
        {
            File.WriteAllText(args[1], string.Join("\n", DriveInfo.GetDrives().Where(d => d.IsReady)
                .Select(d => $"{d.Name} {(NativeMethods.IsHardDrive(d.Name) ? "hard drive" : "SSD / other")} ({d.DriveType}, {d.DriveFormat})")));
            Environment.Exit(0);
            return;
        }
        if (args.Length >= 2 && args[0] == "--test-checksum")
        {
            File.WriteAllText(args[1], DepotDownloader.ContentDownloader.FhuChecksumSelfTest());
            Environment.Exit(File.ReadAllText(args[1]).Contains("identical results in every case") ? 0 : 1);
            return;
        }
        if (args.Length >= 5 && args[0] == "--e2e-linked")
        {
            Environment.Exit(DevChecks.EndToEndLinked(args[1], args[2], args[3], args[4]));
            return;
        }
        if (args.Length >= 3 && args[0] == "--test-linked")
        {
            Environment.Exit(DevChecks.TestLinked(args[1], args[2]));
            return;
        }
        if (args.Length >= 4 && args[0] == "--test-direct")
        {
            Environment.Exit(DevChecks.TestDirect(args[1], args[2], args[3]));
            return;
        }
        if (args.Length >= 3 && args[0] == "--diff-manifest")
        {
            Environment.Exit(DevChecks.DiffManifest(args[1], args[2]));
            return;
        }
        if (args.Length >= 3 && args[0] == "--diff-dir")
        {
            Environment.Exit(DevChecks.DiffDir(args[1], args[2]));
            return;
        }
        if (args.Length >= 2 && args[0] == "--test-update")
        {
            Environment.Exit(DevChecks.TestUpdate(args[1], args.Length > 2));
            return;
        }
        if (args.Length >= 2 && args[0] == "--render")
        {
            CreateApp();
            try
            {
                Environment.Exit(DevChecks.Render(args[1], args.Length > 2 ? args[2] : null, args.Length > 3 ? args[3] : null));
            }
            catch (Exception ex)
            {
                Directory.CreateDirectory(args[1]);
                File.WriteAllText(Path.Combine(args[1], "_render_error.txt"), ex.ToString());
                Environment.Exit(1);
            }
            return;
        }
#endif

        // one window only: two downloads into the same folder would fight over the files
        single = new Mutex(true, @"Local\FHUCDownloader", out var first);
        if (!first)
        {
            NativeMethods.BringExistingToFront(MainWindow.WindowTitle);
            return;
        }

        var app = CreateApp();
        app.DispatcherUnhandledException += (_, e) => { Crash(e.Exception); e.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log(e.Exception); e.SetObserved(); };
        app.Run(new MainWindow());
    }

    static Mutex single;
    /// <summary>This one is closing after an update: the next may open.</summary>
    public static void LetGo() { single?.Dispose(); single = null; }

    /// <summary>The WPF application with the theme (colors, fonts, control styles) loaded.</summary>
    static Application CreateApp()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/FHUCDownloader;component/Theme.xaml", UriKind.Absolute),
        });
        FocusCue.Install(); // the focus ring hides when the mouse is used, comes back with the keyboard
        return app;
    }

    static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AppState.DataDir);
            File.AppendAllText(Path.Combine(AppState.DataDir, "error.log"), $"[{DateTime.Now:u}] {ex}\n\n");
        }
        catch { }
    }

    static void Crash(Exception ex)
    {
        Log(ex);
        MessageBox.Show("Something went wrong:\n\n" + ex?.Message + "\n\nDetails were written to error.log in\n" + AppState.DataDir,
            MainWindow.WindowTitle, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
