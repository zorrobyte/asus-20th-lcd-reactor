using System.Diagnostics;
using System.Security.Principal;

namespace Rog20Monitor;

/// <summary>
/// The installer's side of the engine's scheduled task (EngineTask.cs). The installer runs these as SYSTEM, so the
/// user the task is for comes from the command line rather than from who is running:
/// <code>
///   Rog20Monitor --install-task --user SID [--run] [--task NAME]   register (or replace) the task for this exe
///   Rog20Monitor --uninstall-task [--task NAME]                   remove it (a missing task is not an error)
/// </code>
/// Without <c>--user</c> the task is for whoever runs this (an elevated prompt, say). <c>--run</c> starts it right
/// away, in that user's session. Exit code 0 on success.
/// </summary>
public static class TaskSetup
{
    public static bool Wants(string[] args) => args.Contains("--install-task") || args.Contains("--uninstall-task");

    public static int Run(string[] args)
    {
        string task = Arg(args, "--task") ?? EngineTask.Name;
        if (args.Contains("--uninstall-task"))
        {
            if (Schtasks($"/Query /TN \"{task}\"") != 0) { Console.WriteLine($"task {task}: not registered"); return 0; }
            int code = Schtasks($"/Delete /TN \"{task}\" /F");
            Console.WriteLine(code == 0 ? $"task {task}: removed" : $"task {task}: schtasks /Delete failed ({code})");
            return code;
        }

        string exe = Environment.ProcessPath!;
        SecurityIdentifier sid;
        string name;
        try
        {
            sid = Arg(args, "--user") is { Length: > 0 } s ? new SecurityIdentifier(s) : WindowsIdentity.GetCurrent().User!;
            // The logon trigger wants the account name; SYSTEM can translate any account that has signed in here.
            name = sid.Translate(typeof(NTAccount)).Value;
        }
        catch (SystemException e) // a malformed SID, or one that doesn't map to an account
        {
            Console.Error.WriteLine($"task {task}: bad --user: {e.Message}");
            return 2;
        }
        bool forOther = sid != WindowsIdentity.GetCurrent().User;
        string xml = Path.Combine(Path.GetTempPath(), $"{task}.{Environment.ProcessId}.task.xml");
        File.WriteAllText(xml, EngineTask.Xml(exe, name, sid.Value, forOther ? "the Rog20 installer" : "Rog20Monitor --install-task", grantUser: forOther),
            System.Text.Encoding.Unicode);
        try
        {
            int code = Schtasks($"/Create /TN \"{task}\" /XML \"{xml}\" /F");
            if (code != 0) { Console.Error.WriteLine($"task {task}: schtasks /Create failed ({code})"); return code; }
            Console.WriteLine($"task {task}: registered for {name}, runs {exe} --background");
        }
        finally { try { File.Delete(xml); } catch (IOException) { } }
        if (!args.Contains("--run")) return 0;
        int run = Schtasks($"/Run /TN \"{task}\"");
        Console.WriteLine(run == 0 ? $"task {task}: started" : $"task {task}: schtasks /Run failed ({run}); it starts at the next logon");
        return 0; // registered is what counts; the next logon starts it
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static int Schtasks(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo("schtasks.exe", arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var err = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(30_000)) return -1;
        string text = (output + err.Result).Trim();
        if (text.Length > 0 && !arguments.StartsWith("/Query")) Console.WriteLine($"  schtasks {arguments.Split(' ')[0]}: {text}");
        return p.ExitCode;
    }
}
