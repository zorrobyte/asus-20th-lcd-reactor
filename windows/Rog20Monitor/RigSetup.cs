using System.Diagnostics;
using System.ServiceProcess;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Win32;

namespace Rog20Monitor;

/// <summary>
/// The installer's system changes besides the engine's task (TaskSetup.cs). Windows Installer runs these as SYSTEM;
/// none of them touches the screens, the fans or the RGB devices, and none of them fails the install (they print
/// what they did, which lands in the MSI log). Everything they change is recorded under <c>HKLM\SOFTWARE\Rog20</c>
/// first, so uninstall puts back exactly that and nothing else.
/// <code>
///   Rog20Monitor --openrgb-service install --exe PATH [--profile NAME] [--seed DIR]
///   Rog20Monitor --openrgb-service remove  --exe PATH
///   Rog20Monitor --vendor-rgb disable|restore [--user SID]
///   Rog20Monitor --seed-settings --from DIR (--user SID | --to DIR)
/// </code>
/// Test options: <c>--service NAME</c> (instead of OpenRGB), <c>--state-key KEY</c> (instead of SOFTWARE\Rog20),
/// <c>--services A,B</c> (instead of the vendor service list), <c>--lighting-key KEY</c> (an HKCU key instead of the
/// user's Software\Microsoft\Lighting), <c>--others-prefix P</c> (only services named P* count as other OpenRGB
/// services, so a test never touches the real one).
/// </summary>
public static class RigSetup
{
    public static bool Wants(string[] args) =>
        args.Contains("--openrgb-service") || args.Contains("--vendor-rgb") || args.Contains("--seed-settings");

    public static int Run(string[] args)
    {
        string stateKey = Arg(args, "--state-key") ?? @"SOFTWARE\Rog20";
        try
        {
            if (Arg(args, "--openrgb-service") is { } svcVerb)
            {
                string exe = Path.GetFullPath(Arg(args, "--exe") ?? throw new ArgumentException("--exe PATH is required"));
                var svc = new OpenRgbService(Arg(args, "--service") ?? "OpenRGB", exe, stateKey + @"\OpenRGB", Arg(args, "--others-prefix"));
                return svcVerb switch
                {
                    "install" => svc.Install(Arg(args, "--profile"), Arg(args, "--seed")),
                    "remove" => svc.Remove(),
                    _ => throw new ArgumentException($"--openrgb-service {svcVerb}: expected install or remove"),
                };
            }
            if (Arg(args, "--vendor-rgb") is { } vendorVerb)
            {
                var vendor = new VendorRgb(stateKey + @"\VendorRgb", Arg(args, "--user"), Arg(args, "--services")?.Split(','),
                    Arg(args, "--lighting-key"));
                return vendorVerb switch
                {
                    "disable" => vendor.Disable(),
                    "restore" => vendor.Restore(),
                    _ => throw new ArgumentException($"--vendor-rgb {vendorVerb}: expected disable or restore"),
                };
            }
            return SeedSettings(Arg(args, "--from") ?? throw new ArgumentException("--from DIR is required"), Arg(args, "--user"), Arg(args, "--to"));
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            Console.Error.WriteLine($"rig setup: {e.Message}");
            return 1;
        }
    }

    // ================================================================================================ OpenRGB service

    /// <summary>
    /// Our OpenRGB build as the Windows service <c>OpenRGB</c> (automatic start, LocalSystem; OpenRGB.exe notices it
    /// was started by the service manager and runs headless with its SDK server, its settings in service_config next
    /// to the exe). An existing service of that name (an upstream or hand-made install) is taken over: its settings
    /// are recorded, it is pointed at our exe, and remove points it back. Any other service running an OpenRGB.exe is
    /// stopped and disabled the same way, so two never fight over the devices or port 6742.
    /// </summary>
    private sealed class OpenRgbService(string name, string exe, string stateKey, string? othersPrefix)
    {
        private string ConfigDir => Path.Combine(Path.GetDirectoryName(exe)!, "service_config");

        public int Install(string? profile, string? seedDir)
        {
            if (!File.Exists(exe)) throw new IOException($"{exe} not found");
            using var state = Registry.LocalMachine.CreateSubKey(stateKey, true);

            // 1. Other services that run an OpenRGB.exe: stop and disable (recorded once, restored on remove).
            foreach (var other in Services.All().Where(s => !s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                                             && (othersPrefix == null || s.Name.StartsWith(othersPrefix, StringComparison.OrdinalIgnoreCase))
                                                             && Path.GetFileName(s.Exe ?? "").Equals("OpenRGB.exe", StringComparison.OrdinalIgnoreCase)))
            {
                using var rec = state.CreateSubKey(@"Disabled\" + other.Name);
                if (rec.GetValue("StartMode") == null)
                {
                    rec.SetValue("StartMode", other.StartMode);
                    rec.SetValue("WasRunning", Services.IsRunning(other.Name) ? 1 : 0, RegistryValueKind.DWord);
                }
                Services.Stop(other.Name);
                Services.Sc("config", other.Name, "start=", "disabled");
                Console.WriteLine($"openrgb: stopped and disabled the other OpenRGB service {other.Name} ({other.Exe})");
            }

            // 2. The OpenRGB service itself: create it, or take over an existing one that isn't ours.
            var existing = Services.Get(name);
            string bin = $"\"{exe}\"";
            if (existing == null)
            {
                // Display names are unique too: if another (now disabled) service shows as "OpenRGB", tell them apart.
                if (Services.Sc("create", name, "binPath=", bin, "start=", "auto", "DisplayName=", "OpenRGB") == 1078)
                    Services.ScChecked("create", name, "binPath=", bin, "start=", "auto", "DisplayName=", "OpenRGB (Rog20)");
                else if (Services.Get(name) == null) throw new InvalidOperationException($"creating service {name} failed");
                state.SetValue("Created", 1, RegistryValueKind.DWord);
                Console.WriteLine($"openrgb: created service {name} -> {exe}");
            }
            else
            {
                if (!SamePath(existing.Exe, exe) && state.OpenSubKey("Previous") == null)
                {
                    using var prev = state.CreateSubKey("Previous");
                    prev.SetValue("ImagePath", existing.ImagePath);
                    prev.SetValue("StartMode", existing.StartMode);
                    prev.SetValue("ObjectName", existing.ObjectName);
                    Console.WriteLine($"openrgb: taking over the existing service {name} ({existing.ImagePath}, {existing.StartMode}); uninstall points it back");
                    MigrateConfig(existing.Exe);
                }
                Services.Stop(name);
                Services.ScChecked("config", name, "binPath=", bin, "start=", "auto", "obj=", "LocalSystem");
                Console.WriteLine($"openrgb: service {name} -> {exe}");
            }
            Services.Sc("description", name, "OpenRGB SDK server for Rog20 (RGB devices, 127.0.0.1:6742). Installed by Rog20.");
            // Come back after a crash (twice, 5 s apart; the counter resets after a day).
            Services.Sc("failure", name, "reset=", "86400", "actions=", "restart/5000/restart/5000//");

            // 3. Its settings: profiles, and the startup/resume profile.
            Directory.CreateDirectory(Path.Combine(ConfigDir, "profiles"));
            if (seedDir != null && Directory.Exists(seedDir))
            {
                foreach (string f in Directory.GetFiles(seedDir, "*.json"))
                {
                    string dest = Path.Combine(ConfigDir, "profiles", Path.GetFileName(f));
                    if (File.Exists(dest)) { Console.WriteLine($"openrgb: profile {Path.GetFileName(f)} exists, kept"); continue; }
                    File.Copy(f, dest);
                    Console.WriteLine($"openrgb: added profile {Path.GetFileName(f)}");
                }
            }
            if (!string.IsNullOrEmpty(profile))
            {
                if (!File.Exists(Path.Combine(ConfigDir, "profiles", profile + ".json")))
                    Console.WriteLine($"openrgb: profile {profile} isn't in {ConfigDir}\\profiles; not making it the startup profile");
                else
                {
                    string path = Path.Combine(ConfigDir, "OpenRGB.json");
                    string? before = File.Exists(path) ? File.ReadAllText(path) : null;
                    string after = OpenRgbConfig.SetStartupProfile(before, profile, out var changedKeys);
                    if (changedKeys.Count == 0) Console.WriteLine("openrgb: startup and resume profiles already set, kept");
                    else
                    {
                        if (before != null) File.Copy(path, path + ".bak", true);
                        File.WriteAllText(path, after, new UTF8Encoding(false));
                        Console.WriteLine($"openrgb: {string.Join(" and ", changedKeys)} -> {profile}");
                    }
                }
            }

            // 4. Anything else holding the devices or the port: say so (not ours to stop).
            foreach (var p in Process.GetProcessesByName("OpenRGB"))
            {
                string? path = null;
                try { path = p.MainModule?.FileName; } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                if (!SamePath(path, exe))
                    Console.WriteLine($"openrgb: warning: another OpenRGB is running (pid {p.Id}, {path ?? "?"}); close it, it competes for the devices and port 6742");
            }

            Services.Start(name);
            return 0;
        }

        public int Remove()
        {
            using var state = Registry.LocalMachine.OpenSubKey(stateKey, true);
            var current = Services.Get(name);
            using (var prev = state?.OpenSubKey("Previous"))
            {
                string? prevImage = prev?.GetValue("ImagePath") as string;
                string? prevExe = prevImage == null ? null : Services.ExeOf(prevImage);
                if (current != null && SamePath(current.Exe, exe))
                {
                    Services.Stop(name);
                    if (prevImage != null && prevExe != null && File.Exists(prevExe))
                    {
                        string mode = prev!.GetValue("StartMode") as string ?? "auto";
                        Services.ScChecked("config", name, "binPath=", prevImage, "start=", mode);
                        if (prev.GetValue("ObjectName") is string obj && IsBuiltInAccount(obj)) Services.Sc("config", name, "obj=", obj);
                        Console.WriteLine($"openrgb: service {name} pointed back at {prevImage} ({mode})");
                        if (mode is "auto" or "delayed-auto") Services.Start(name);
                    }
                    else
                    {
                        Services.Delete(name);
                        Console.WriteLine($"openrgb: service {name} removed" + (prevImage != null ? $" (its earlier exe {prevExe} is gone)" : ""));
                    }
                }
                else Console.WriteLine(current == null ? $"openrgb: no service {name}" : $"openrgb: service {name} runs {current.Exe}, not ours; left alone");
            }

            using (var disabled = state?.OpenSubKey("Disabled"))
            {
                foreach (string other in disabled?.GetSubKeyNames() ?? [])
                {
                    using var rec = disabled!.OpenSubKey(other)!;
                    RestoreStart(other, rec, "openrgb");
                }
            }
            if (state != null) Registry.LocalMachine.DeleteSubKeyTree(stateKey, false);
            return 0;
        }

        /// <summary>Taking over a service that has its own service_config: bring its settings and profiles along.</summary>
        private void MigrateConfig(string? previousExe)
        {
            if (previousExe == null) return;
            string from = Path.Combine(Path.GetDirectoryName(previousExe)!, "service_config");
            if (!Directory.Exists(from) || File.Exists(Path.Combine(ConfigDir, "OpenRGB.json"))) return;
            // Every settings file at the top (OpenRGB.json; Configuration.json holds the zone sizes of resizable
            // headers, so without it an ARGB header comes back with 1 LED; sizes.ors on older builds), then profiles.
            foreach (string rel in Directory.GetFiles(from).Select(Path.GetFileName).OfType<string>().Concat(
                         Directory.Exists(Path.Combine(from, "profiles"))
                             ? Directory.GetFiles(Path.Combine(from, "profiles")).Select(f => Path.Combine("profiles", Path.GetFileName(f)))
                             : []))
            {
                string src = Path.Combine(from, rel), dest = Path.Combine(ConfigDir, rel);
                if (!File.Exists(src) || File.Exists(dest)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(src, dest);
                Console.WriteLine($"openrgb: copied {rel} from {from}");
            }
        }
    }

    private static bool IsBuiltInAccount(string account) =>
        account.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase) || account.StartsWith(@"NT AUTHORITY\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Put a service we disabled back the way the record says, if it is still disabled (nobody changed it since).</summary>
    private static void RestoreStart(string service, RegistryKey rec, string tag)
    {
        var s = Services.Get(service);
        string mode = rec.GetValue("StartMode") as string ?? "demand";
        if (s == null) { Console.WriteLine($"{tag}: {service} no longer exists"); return; }
        if (s.StartMode != "disabled") { Console.WriteLine($"{tag}: {service} was changed since (now {s.StartMode}); left alone"); return; }
        Services.Sc("config", service, "start=", mode);
        bool start = rec.GetValue("WasRunning") is 1;
        if (start) Services.Start(service);
        Console.WriteLine($"{tag}: {service} back to {mode}" + (start ? " and started" : ""));
    }

    // ================================================================================================ vendor RGB software

    /// <summary>
    /// Stops and disables the vendor services that fight OpenRGB and the engine for the lights (Armoury Crate / Aura,
    /// Razer Chroma SDK) and turns off Windows Dynamic Lighting for the installing user. Only what was on before is
    /// recorded, once (a repair doesn't record "disabled" as the original), and restore puts back exactly that.
    /// </summary>
    private sealed class VendorRgb(string stateKey, string? userSid, string[]? services, string? lightingKey)
    {
        public static readonly string[] DefaultServices =
        [
            // ASUS: Armoury Crate, Aura, ROG Live, and the helpers that bring them back.
            "ArmouryCrateService", "LightingService", "Aura Wallpaper Service", "ROG Live Service", "AsusROGLSLService",
            "AsusUpdateCheck", "asus", "asusm", "AsusFanControlService", "AsusCertService", "asComSvc",
            // Razer Chroma SDK.
            "Razer Chroma SDK Server", "Razer Chroma SDK Service", "Razer Chroma SDK Diagnostic Service", "Razer Chroma Stream Server",
        ];

        private string[] List => services ?? DefaultServices;

        public int Disable()
        {
            using var state = Registry.LocalMachine.CreateSubKey(stateKey, true);
            foreach (string name in List)
            {
                var s = Services.Get(name);
                if (s == null || !s.IsWin32) continue;
                bool recorded = state.OpenSubKey(@"Services\" + name) != null;
                if (!recorded && s.StartMode == "disabled") { Console.WriteLine($"vendor: {name} already disabled"); continue; }
                using var rec = state.CreateSubKey(@"Services\" + name);
                if (!recorded)
                {
                    rec.SetValue("StartMode", s.StartMode);
                    rec.SetValue("WasRunning", Services.IsRunning(name) ? 1 : 0, RegistryValueKind.DWord);
                }
                Services.Stop(name);
                Services.Sc("config", name, "start=", "disabled");
                Console.WriteLine($"vendor: {name} stopped and disabled (was {rec.GetValue("StartMode")})");
            }

            // Windows Dynamic Lighting (it drives Razer and other LampArray devices itself).
            using var lighting = OpenLightingKey(true);
            if (lighting == null) Console.WriteLine("vendor: Dynamic Lighting: the user's registry isn't available; skipped");
            else
            {
                using var rec = state.CreateSubKey("DynamicLighting");
                object? now = lighting.GetValue("AmbientLightingEnabled");
                if (rec.GetValue("Recorded") == null)
                {
                    rec.SetValue("Recorded", 1, RegistryValueKind.DWord);
                    if (userSid != null) rec.SetValue("User", userSid);
                    if (lightingKey != null) rec.SetValue("Key", lightingKey);
                    if (now is int v) rec.SetValue("Previous", v, RegistryValueKind.DWord);
                }
                lighting.SetValue("AmbientLightingEnabled", 0, RegistryValueKind.DWord);
                Console.WriteLine($"vendor: Dynamic Lighting off (was {(now is int n ? n.ToString() : "not set")})");
            }
            return 0;
        }

        public int Restore()
        {
            using var state = Registry.LocalMachine.OpenSubKey(stateKey, true);
            if (state == null) { Console.WriteLine("vendor: nothing recorded, nothing to restore"); return 0; }
            using (var svcs = state.OpenSubKey("Services"))
            {
                foreach (string name in svcs?.GetSubKeyNames() ?? [])
                {
                    using var rec = svcs!.OpenSubKey(name)!;
                    RestoreStart(name, rec, "vendor");
                }
            }
            using (var rec = state.OpenSubKey("DynamicLighting"))
            {
                if (rec != null)
                {
                    // The user and key recorded at disable time win over this run's --user (uninstall may run as another user).
                    var vr = new VendorRgb(stateKey, rec.GetValue("User") as string ?? userSid, null, rec.GetValue("Key") as string ?? lightingKey);
                    using var lighting = vr.OpenLightingKey(true);
                    if (lighting == null) Console.WriteLine("vendor: Dynamic Lighting: that user's registry isn't loaded; left off");
                    else if (lighting.GetValue("AmbientLightingEnabled") is not 0) Console.WriteLine("vendor: Dynamic Lighting was changed since; left alone");
                    else if (rec.GetValue("Previous") is int prev)
                    {
                        lighting.SetValue("AmbientLightingEnabled", prev, RegistryValueKind.DWord);
                        Console.WriteLine($"vendor: Dynamic Lighting back to {prev}");
                    }
                    else
                    {
                        lighting.DeleteValue("AmbientLightingEnabled", false);
                        Console.WriteLine("vendor: Dynamic Lighting back to the Windows default");
                    }
                }
            }
            Registry.LocalMachine.DeleteSubKeyTree(stateKey, false);
            return 0;
        }

        /// <summary>The user's Software\Microsoft\Lighting: HKU\SID when run as SYSTEM for a user, else HKCU.</summary>
        private RegistryKey? OpenLightingKey(bool create)
        {
            if (lightingKey != null) return create ? Registry.CurrentUser.CreateSubKey(lightingKey, true) : Registry.CurrentUser.OpenSubKey(lightingKey, true);
            if (userSid == null) return Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Lighting", true);
            using var hive = Registry.Users.OpenSubKey(userSid);
            if (hive == null) return null; // that user's hive isn't loaded (not signed in)
            return Registry.Users.CreateSubKey(userSid + @"\Software\Microsoft\Lighting", true);
        }
    }

    // ================================================================================================ rig settings

    /// <summary>
    /// "Use this rig's settings": copies the repository's rig/config/rog20/*.json into the user's
    /// %AppData%\Rog20Monitor, only when there is no settings.json there yet. Never overwrites anything.
    /// </summary>
    private static int SeedSettings(string from, string? userSid, string? to)
    {
        string dir = to ?? Path.Combine(RoamingAppData(userSid), "Rog20Monitor");
        if (File.Exists(Path.Combine(dir, "settings.json"))) { Console.WriteLine($"settings: {dir}\\settings.json exists, kept"); return 0; }
        Directory.CreateDirectory(dir);
        foreach (string f in Directory.GetFiles(from, "*.json"))
        {
            string dest = Path.Combine(dir, Path.GetFileName(f));
            if (File.Exists(dest)) continue;
            File.Copy(f, dest);
            Console.WriteLine($"settings: {Path.GetFileName(f)} -> {dir}");
        }
        return 0;
    }

    /// <summary>A user's roaming AppData folder, from their shell folders (resolved against their profile path).</summary>
    private static string RoamingAppData(string? userSid)
    {
        if (userSid == null) return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        using var profile = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + userSid);
        string home = profile?.GetValue("ProfileImagePath") as string ?? throw new ArgumentException($"no profile for {userSid}");
        home = Environment.ExpandEnvironmentVariables(home);
        using var shell = Registry.Users.OpenSubKey(userSid + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
        if (shell?.GetValue("AppData", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string appData)
        {
            appData = appData.Replace("%USERPROFILE%", home, StringComparison.OrdinalIgnoreCase);
            if (!appData.Contains('%')) return appData;
        }
        return Path.Combine(home, "AppData", "Roaming");
    }

    // ================================================================================================ helpers

    private static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>Win32 services as the registry and the service manager see them; changes go through sc.exe.</summary>
    private static class Services
    {
        public sealed record Info(string Name, string ImagePath, string? Exe, string StartMode, string ObjectName, int Type)
        {
            public bool IsWin32 => (Type & 0x30) != 0;
        }

        public static Info? Get(string name, bool askScm = true)
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
            if (k == null || k.GetValue("ImagePath") == null) return null;
            // A deleted service lingers in the registry until its last handle closes; the service manager knows.
            if (askScm && !ServiceController.GetServices().Any(s => s.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase))) return null;
            string image = k.GetValue("ImagePath", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
            int start = k.GetValue("Start") is int st ? st : 3;
            bool delayed = k.GetValue("DelayedAutostart") is 1;
            string mode = start switch { 2 => delayed ? "delayed-auto" : "auto", 3 => "demand", 4 => "disabled", 0 => "boot", _ => "system" };
            return new Info(name, image, ExeOf(image), mode, k.GetValue("ObjectName") as string ?? "LocalSystem", k.GetValue("Type") is int t ? t : 0);
        }

        public static IEnumerable<Info> All() =>
            ServiceController.GetServices().Select(s => Get(s.ServiceName, askScm: false)).Where(i => i != null).Select(i => i!);

        /// <summary>The executable in a service command line (quoted or not, environment variables expanded).</summary>
        public static string? ExeOf(string imagePath)
        {
            string s = Environment.ExpandEnvironmentVariables(imagePath.Trim());
            if (s.StartsWith('"')) { int end = s.IndexOf('"', 1); return end > 1 ? s[1..end] : null; }
            int exe = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? s[..(exe + 4)] : s.Split(' ')[0];
        }

        public static bool IsRunning(string name)
        {
            try { using var sc = new ServiceController(name); return sc.Status != ServiceControllerStatus.Stopped; }
            catch (InvalidOperationException) { return false; }
        }

        public static void Stop(string name)
        {
            try
            {
                using var sc = new ServiceController(name);
                if (sc.Status is ServiceControllerStatus.Stopped) return;
                if (sc.Status is not ServiceControllerStatus.StopPending) sc.Stop(); // stops dependent services first
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            }
            catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException or System.ComponentModel.Win32Exception)
            {
                Console.WriteLine($"  {name}: stop: {e.Message}");
            }
        }

        public static void Start(string name)
        {
            try
            {
                using var sc = new ServiceController(name);
                if (sc.Status is not ServiceControllerStatus.Stopped) return;
                sc.Start();
                // OpenRGB reports "start pending" while it detects devices (can be 20 s+); don't wait for all of it.
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5));
                Console.WriteLine($"  {name}: running");
            }
            catch (System.ServiceProcess.TimeoutException) { Console.WriteLine($"  {name}: starting"); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Console.WriteLine($"  {name}: start: {(e.InnerException ?? e).Message}");
            }
        }

        public static void Delete(string name)
        {
            for (int attempt = 0; ; attempt++)
            {
                int code = Sc("delete", name);
                if (code is 0 or 1060 or 1072 || attempt == 4) return; // done, gone, or already marked for deletion
                Thread.Sleep(1000);
            }
        }

        public static void ScChecked(params string[] args)
        {
            int code = Sc(args);
            if (code != 0) throw new InvalidOperationException($"sc {args[0]} {args[1]} failed ({code})");
        }

        /// <summary>sc.exe with each argument passed verbatim; the exit code is the Win32 error (0 = success).</summary>
        public static int Sc(params string[] args)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (string a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30_000);
            if (p.ExitCode != 0) Console.WriteLine($"  sc {string.Join(' ', args.Take(2))}: {(output + err.Result).Trim().Replace("\r\n", " ")}");
            return p.ExitCode;
        }
    }
}

/// <summary>Edits OpenRGB's settings file (OpenRGB.json) without disturbing anything else in it.</summary>
public static class OpenRgbConfig
{
    private static readonly string[] ProfileKeys = ["service_startup_profile", "resume_profile"];

    /// <summary>
    /// Points ProfileManager's service startup and resume profiles at <paramref name="profile"/>, each only if it
    /// isn't switched on already (a profile the user picked is kept). Everything else, duplicate keys and the key order
    /// included, is copied as it was. <paramref name="json"/> null or unreadable starts a new file (OpenRGB fills in
    /// the rest of its defaults on its next start); an unreadable one is kept as OpenRGB.json.bak by the caller.
    /// </summary>
    public static string SetStartupProfile(string? json, string profile, out List<string> changed)
    {
        changed = [];
        JsonDocument? doc = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (doc.RootElement.ValueKind != JsonValueKind.Object) { doc.Dispose(); doc = null; }
            }
            catch (JsonException) { doc = null; }
        }
        using var _ = doc;

        var toSet = new List<string>();
        JsonElement? pm = null;
        if (doc != null)
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.NameEquals("ProfileManager") && p.Value.ValueKind == JsonValueKind.Object) { pm = p.Value; break; }
        foreach (string key in ProfileKeys)
        {
            bool on = false;
            if (pm is { } m)
                foreach (var p in m.EnumerateObject())
                    if (p.NameEquals(key) && p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("enabled", out var en)
                        && en.ValueKind == JsonValueKind.True && p.Value.TryGetProperty("name", out var nm) && nm.GetString() is { Length: > 0 })
                        on = true;
            if (!on) toSet.Add(key);
        }
        if (toSet.Count == 0 && doc != null) return json!;
        changed = toSet;

        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, IndentSize = 4, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            bool wrotePm = false;
            if (doc != null)
            {
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (!wrotePm && p.NameEquals("ProfileManager") && p.Value.ValueKind == JsonValueKind.Object)
                    {
                        w.WritePropertyName(p.Name);
                        WriteProfileManager(w, p.Value, toSet, profile);
                        wrotePm = true;
                    }
                    else p.WriteTo(w);
                }
            }
            if (!wrotePm)
            {
                w.WritePropertyName("ProfileManager");
                WriteProfileManager(w, null, toSet, profile);
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    private static void WriteProfileManager(Utf8JsonWriter w, JsonElement? pm, List<string> toSet, string profile)
    {
        w.WriteStartObject();
        var done = new HashSet<string>();
        if (pm is { } m)
        {
            foreach (var p in m.EnumerateObject())
            {
                if (toSet.Contains(p.Name) && done.Add(p.Name)) WriteEntry(w, p.Name, profile);
                else if (!toSet.Contains(p.Name)) p.WriteTo(w);
            }
        }
        foreach (string key in toSet.Where(k => !done.Contains(k))) WriteEntry(w, key, profile);
        w.WriteEndObject();
    }

    private static void WriteEntry(Utf8JsonWriter w, string key, string profile)
    {
        w.WritePropertyName(key);
        w.WriteStartObject();
        w.WriteBoolean("enabled", true);
        w.WriteString("name", profile);
        w.WriteEndObject();
    }
}
