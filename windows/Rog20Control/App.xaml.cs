using System.Windows;
using Rog20Monitor;

namespace Rog20Control;

// Usage:
//   Rog20Control                 open the window
//   Rog20Control --tray          start in the tray (what the logon entry uses)
//   Rog20Control --quit          ask the running instance to quit and wait for it (the installer uses this)
//   Rog20Control --screenshot DIR [--size WxH]
//                                render every page to DIR as PNG and exit (for docs and design review)
//   Rog20Control --screenshot DIR --fake-engine
//                                the same against a stand-in engine with sample fan/RGB status (needs ROG20_PIPE)
//   Rog20Control --selftest OUT [--task NAME]
//                                check registry, playlists, settings and task XML (SelfTest.cs); exit code = failures
// Environment (tests): ROG20_SETTINGS = settings file, ROG20_PIPE = control pipe name.
public partial class App : Application
{
    private Mutex? _single;
    private EventWaitHandle? _showSignal, _quitSignal;
    private const string QuitSignalName = @"Local\Rog20Control.Quit";
    private Tray? _tray;

    public Tray? Tray => _tray;

    /// <summary>The app model; null only at design time.</summary>
    public static AppModel? Model { get; private set; }

    public static bool Quitting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            // Log and carry on: a broken control shouldn't take the tray app down.
            try
            {
                var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rog20Monitor");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "control-errors.log"), $"{DateTime.Now:s} {ex.Exception}\n\n");
            }
            catch (System.IO.IOException) { }
            ex.Handled = true;
        };
        var args = e.Args;
        int test = Array.IndexOf(args, "--selftest");
        if (test >= 0 && test + 1 < args.Length)
        {
            int task = Array.IndexOf(args, "--task");
            Shutdown(SelfTest.Run(args[test + 1], task >= 0 && task + 1 < args.Length ? args[task + 1] : null));
            return;
        }
        if (args.Contains("--quit"))
        {
            Shutdown(QuitRunningInstance());
            return;
        }
        int shot = Array.IndexOf(args, "--screenshot");

        // One instance per user: a second launch brings the first one's window up and exits.
        if (shot < 0)
        {
            _single = new Mutex(true, @"Local\Rog20Control", out bool first);
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Rog20Control.Show");
            _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, QuitSignalName);
            if (!first)
            {
                _showSignal.Set();
                Shutdown();
                return;
            }
            new Thread(() =>
            {
                // Show: a second launch. Quit: "Rog20Control --quit" (the installer, before it replaces this app's files).
                while (true)
                {
                    if (WaitHandle.WaitAny([_showSignal, _quitSignal]) == 0) Dispatcher.BeginInvoke(ShowWindow);
                    else { Dispatcher.BeginInvoke(Quit); return; }
                }
            }) { IsBackground = true, Name = "show-signal" }.Start();
        }

        Model = new AppModel();
        Model.Start();
        var window = new MainWindow { DataContext = Model };
        MainWindow = window;

        if (shot >= 0 && shot + 1 < args.Length)
        {
            int size = Array.IndexOf(args, "--size");
            bool fake = args.Contains("--fake-engine") && DemoEngine.Start(Environment.GetEnvironmentVariable("ROG20_PIPE") ?? ControlProtocol.PipeName);
            _ = Screenshots.Run(window, args[shot + 1], size >= 0 && size + 1 < args.Length ? args[size + 1] : "1440x900", fake);
            return;
        }

        _tray = new Tray(Model, ShowWindow, Quit);
        if (!args.Contains("--tray")) window.Show();
    }

    /// <summary>
    /// --quit: asks this user's running instance to quit (settings flushed, tray icon removed) and waits up to 10 s
    /// for it to go. Exit code 0 once none is running. Only this app: the engine has its own --quit.
    /// </summary>
    private static int QuitRunningInstance()
    {
        if (!Mutex.TryOpenExisting(@"Local\Rog20Control", out var running)) return 0;
        using (running)
        {
            if (EventWaitHandle.TryOpenExisting(QuitSignalName, out var quit))
                using (quit) quit.Set();
            try
            {
                if (!running.WaitOne(TimeSpan.FromSeconds(10))) return 1;
                running.ReleaseMutex();
            }
            catch (AbandonedMutexException) { } // it exited without releasing: gone all the same
            return 0;
        }
    }

    public void ShowWindow()
    {
        var w = MainWindow;
        if (w == null) return;
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    public void Quit()
    {
        Quitting = true;
        Model?.Flush();
        _tray?.Dispose();
        Model?.Client.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Model?.Flush();
        _tray?.Dispose();
        base.OnExit(e);
    }
}
