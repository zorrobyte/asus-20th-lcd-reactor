using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32;

namespace Rog20Control;

/// <summary>
/// Starting the engine and both kinds of autostart. The engine needs admin (sensors, PresentMon), so it starts
/// either through its scheduled task, which runs elevated without a prompt once registered, or through a
/// UAC prompt. This app needs no admin and autostarts from the HKCU Run key.
/// </summary>
public static class Launcher
{
    /// <summary>Name of the engine's scheduled task (run at logon, highest privileges).</summary>
    public const string TaskName = "Rog20Monitor";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Rog20Control";

    /// <summary>
    /// Rog20Monitor.exe: the path the user picked or the engine last reported, next to this app, or the
    /// repository's build output.
    /// </summary>
    public static string? FindEngine(string? remembered)
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new List<string?> { remembered, Path.Combine(baseDir, "Rog20Monitor.exe") };
        // windows\Rog20Control\bin\<config>\net10.0-windows\ -> windows\Rog20Monitor\bin\<config>\net10.0\
        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
            foreach (var config in new[] { "Release", "Debug" })
                candidates.Add(Path.Combine(dir.FullName, "Rog20Monitor", "bin", config, "net10.0", "Rog20Monitor.exe"));
        return candidates.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
    }

    /// <summary>
    /// Starts the engine hidden: via its scheduled task if registered (no prompt), else with a UAC prompt.
    /// A task that is disabled, points at another exe, or won't run is repaired (re-registered enabled, with
    /// this exe) and run under a single UAC prompt; if even that fails, the engine is started directly.
    /// </summary>
    /// <returns>null on success, else why not.</returns>
    public static string? StartEngine(string? enginePath)
    {
        var task = QueryTask();
        if (task != null && task.Enabled && (enginePath == null || SamePath(task.Command, enginePath))
            && Run("schtasks.exe", $"/Run /TN \"{TaskName}\"") == 0)
            return null;
        if (enginePath == null)
            return task == null ? "Rog20Monitor.exe not found" : "the scheduled task would not start and Rog20Monitor.exe was not found";
        if (task == null) return Elevated(enginePath, "--background", Path.GetDirectoryName(enginePath), wait: false);
        return RepairTaskAndRun(enginePath);
    }

    /// <summary>Re-registers the task (enabled, this exe) and runs it; falls back to starting the exe. One UAC prompt.</summary>
    private static string? RepairTaskAndRun(string enginePath)
    {
        string xml = Path.Combine(Path.GetTempPath(), $"{TaskName}.task.xml");
        File.WriteAllText(xml, TaskXml(enginePath), System.Text.Encoding.Unicode);
        try
        {
            // cmd's start needs the empty title argument when the program path is quoted
            string cmd = $"/c schtasks /Create /TN \"{TaskName}\" /XML \"{xml}\" /F && schtasks /Run /TN \"{TaskName}\""
                         + $" || start \"\" /D \"{Path.GetDirectoryName(enginePath)}\" \"{enginePath}\" --background";
            return Elevated("cmd.exe", cmd, null, wait: true);
        }
        finally { try { File.Delete(xml); } catch (IOException) { } }
    }

    /// <summary>Ends engine processes this app can't talk to (an older build); it runs elevated, so this asks via UAC.</summary>
    /// <returns>null on success, else why not.</returns>
    public static string? StopEngines(int[] pids) =>
        pids.Length == 0 ? null : Elevated("taskkill.exe", string.Join(" ", pids.Select(p => $"/PID {p}")) + " /F", null, wait: true);

    /// <summary>Running Rog20Monitor processes (any build; one without the control channel shows up only here).</summary>
    public static int[] EngineProcesses() =>
        Process.GetProcessesByName("Rog20Monitor").Select(p => { using (p) return p.Id; }).ToArray();

    // ---------------------------------------------------------------- engine at logon (scheduled task)
    public static bool TaskExists() => Run("schtasks.exe", $"/Query /TN \"{TaskName}\"") == 0;

    /// <summary>Registered and enabled (a disabled task doesn't run at logon or on demand).</summary>
    public static bool TaskEnabled() => QueryTask()?.Enabled == true;

    public sealed record TaskInfo(bool Enabled, string? Command);

    /// <summary>The task's enabled flag and exe, from its XML; null if it isn't registered.</summary>
    public static TaskInfo? QueryTask(string taskName = TaskName)
    {
        var (code, output) = RunCapture("schtasks.exe", $"/Query /TN \"{taskName}\" /XML");
        if (code != 0) return null;
        try
        {
            var doc = System.Xml.Linq.XDocument.Parse(output);
            System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            var enabled = doc.Root?.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value;
            var command = doc.Root?.Element(ns + "Actions")?.Element(ns + "Exec")?.Element(ns + "Command")?.Value;
            return new TaskInfo(!string.Equals(enabled, "false", StringComparison.OrdinalIgnoreCase), command?.Trim('"'));
        }
        catch (System.Xml.XmlException) { return new TaskInfo(true, null); }
    }

    private static bool SamePath(string? a, string b)
    {
        if (string.IsNullOrEmpty(a)) return true; // unknown: let /Run decide
        try { return string.Equals(Path.GetFullPath(Environment.ExpandEnvironmentVariables(a)), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>Registers the task (UAC prompt). Returns null on success, else why not.</summary>
    public static string? RegisterTask(string enginePath, string taskName = TaskName)
    {
        string xml = Path.Combine(Path.GetTempPath(), $"{taskName}.task.xml");
        File.WriteAllText(xml, TaskXml(enginePath), System.Text.Encoding.Unicode);
        try { return Elevated("schtasks.exe", $"/Create /TN \"{taskName}\" /XML \"{xml}\" /F", null, wait: true); }
        finally { try { File.Delete(xml); } catch (IOException) { } }
    }

    /// <summary>Removes the task (UAC prompt). Returns null on success, else why not.</summary>
    public static string? UnregisterTask(string taskName = TaskName) =>
        Elevated("schtasks.exe", $"/Delete /TN \"{taskName}\" /F", null, wait: true);

    /// <summary>
    /// Task Scheduler XML: at this user's logon, highest privileges, no time limit, not stopped on battery,
    /// never a second instance. The engine runs with --background (no console window; log file + this app).
    /// </summary>
    public static string TaskXml(string enginePath)
    {
        var user = WindowsIdentity.GetCurrent();
        string Esc(string s) => SecurityElement.Escape(s);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>ROG Edition 20 screens: Rog20Monitor engine (registered by Rog20Control).</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{Esc(user.Name)}</UserId>
                  <Delay>PT5S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{Esc(user.User!.Value)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{Esc(enginePath)}</Command>
                  <Arguments>--background</Arguments>
                  <WorkingDirectory>{Esc(Path.GetDirectoryName(enginePath)!)}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    // ---------------------------------------------------------------- this app at logon (HKCU Run)
    public static bool AppAutostart
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
    }

    // ---------------------------------------------------------------- helpers
    private static int Run(string exe, string args) => RunCapture(exe, args).Code;

    private static (int Code, string Output) RunCapture(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            var stderr = p.StandardError.ReadToEndAsync();
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(10_000)) { try { p.Kill(); } catch (InvalidOperationException) { } return (-1, output); }
            stderr.Wait();
            return (p.ExitCode, output);
        }
        catch (Win32Exception) { return (-1, ""); }
    }

    /// <summary>Runs elevated (UAC prompt). Returns null on success, else why not.</summary>
    private static string? Elevated(string exe, string args, string? workDir, bool wait)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = workDir ?? "",
            });
            if (!wait || p == null) return null;
            p.WaitForExit(30_000);
            return p.ExitCode == 0 ? null : $"{Path.GetFileName(exe)} failed (exit code {p.ExitCode})";
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return "cancelled"; }
        catch (Win32Exception e) { return e.Message; }
    }
}
