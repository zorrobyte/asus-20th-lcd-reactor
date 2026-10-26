using System.Diagnostics;
using System.Globalization;

namespace Rog20Monitor;

/// <summary>
/// Command-line tools for the lighting engine, run instead of the engine (no screens, no screen mutex, no control
/// pipe, so they can run next to the live engine):
///   --rgb-list                  devices, zones, LED counts and modes as the OpenRGB service reports them
///   --rgb-test EFFECT SECONDS   run only the lighting engine with settings.json's RGB settings and EFFECT, printing
///                               status every second. Options: --color #RRGGBB --color2 #RRGGBB --speed X
///                               --brightness N --profile NAME --settings PATH. LibreHardwareMonitor is only opened for
///                               the temperature effect.
/// </summary>
public static class RgbTool
{
    public static bool Wants(string[] args) => args.Contains("--rgb-list") || args.Contains("--rgb-test");

    public static int Run(string[] args)
    {
        var rgb = LoadSettings(args);
        return args.Contains("--rgb-list") ? List(rgb) : Test(args, rgb);
    }

    private static RgbSettings LoadSettings(string[] args)
    {
        int i = Array.IndexOf(args, "--settings");
        string path = i >= 0 && i + 1 < args.Length ? args[i + 1] : EngineSettings.DefaultPath;
        try
        {
            if (File.Exists(path)) return EngineSettings.FromJson(File.ReadAllText(path)).Normalize().Rgb;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine($"settings: {path}: {e.Message}; using defaults");
        }
        return new RgbSettings().Normalize();
    }

    private static int List(RgbSettings rgb)
    {
        try
        {
            using var c = OpenRgbClient.Connect(rgb.Host, rgb.Port, "Rog20Monitor (list)");
            Console.WriteLine($"OpenRGB {c.ServerName} at {rgb.Host}:{rgb.Port}: server protocol {c.ServerProtocol}, using {c.Protocol}");
            foreach (uint id in c.ControllerIds())
            {
                var d = c.ControllerData(id);
                if (d == null) { Console.WriteLine($"[{id}] (gone)"); continue; }
                Console.WriteLine($"\n[{id}] {d.Label}" + (d.Label != d.Name ? $" (detected as {d.Name})" : "") +
                                  $" | {d.Type} | {d.Vendor} | {d.Leds.Count} LEDs | location {d.Location}");
                foreach (var z in d.Zones) Console.WriteLine($"    zone \"{z.Name}\": {z.LedsCount} LEDs (min {z.LedsMin}, max {z.LedsMax}, type {z.Type})");
                for (int m = 0; m < d.Modes.Count; m++)
                {
                    var mode = d.Modes[m];
                    var caps = new List<string>();
                    if ((mode.Flags & OrgbMode.FlagPerLed) != 0) caps.Add("per-LED");
                    if ((mode.Flags & OrgbMode.FlagModeSpecific) != 0) caps.Add($"{mode.ColorsMin}-{mode.ColorsMax} colours");
                    if ((mode.Flags & OrgbMode.FlagHasSpeed) != 0) caps.Add($"speed {mode.SpeedMin}-{mode.SpeedMax} (now {mode.Speed})");
                    if ((mode.Flags & OrgbMode.FlagHasBrightness) != 0) caps.Add($"brightness {mode.BrightnessMin}-{mode.BrightnessMax} (now {mode.Brightness})");
                    Console.WriteLine($"    {(m == d.ActiveMode ? "*" : " ")}mode {m} \"{mode.Name}\" {string.Join(", ", caps)}");
                }
            }
            var (profiles, error) = OpenRgbClient.ProfileOp(rgb.Host, rgb.Port, null);
            Console.WriteLine($"\nprofiles: {string.Join(", ", profiles)}" + (error != null ? $" ({error})" : ""));
            return 0;
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or TimeoutException)
        {
            Console.Error.WriteLine($"OpenRGB service not reachable at {rgb.Host}:{rgb.Port}: {e.Message}");
            return 1;
        }
    }

    private static int Test(string[] args, RgbSettings rgb)
    {
        int at = Array.IndexOf(args, "--rgb-test");
        if (at + 2 >= args.Length || !double.TryParse(args[at + 2], CultureInfo.InvariantCulture, out double seconds))
        {
            Console.Error.WriteLine("usage: Rog20Monitor --rgb-test EFFECT SECONDS [--color #RRGGBB] [--color2 #RRGGBB] [--speed X] [--brightness N] [--profile NAME]");
            return 2;
        }
        rgb.Effect = args[at + 1].ToLowerInvariant();
        rgb.Enabled = true;
        for (int i = 0; i + 1 < args.Length; i++)
        {
            switch (args[i])
            {
                case "--color": rgb.Color = args[i + 1]; break;
                case "--color2": rgb.Color2 = args[i + 1]; break;
                case "--speed": rgb.Speed = double.Parse(args[i + 1], CultureInfo.InvariantCulture); break;
                case "--brightness": rgb.Brightness = int.Parse(args[i + 1]); break;
                case "--profile": rgb.Profile = args[i + 1]; break;
            }
        }
        if (!RgbSettings.Effects.Contains(rgb.Effect))
        {
            Console.Error.WriteLine($"unknown effect {rgb.Effect}; one of {string.Join(", ", RgbSettings.Effects)}");
            return 2;
        }
        rgb.Normalize();

        using var engine = new RgbEngine();
        engine.Verbose = true;
        engine.Apply(rgb);
        // Only the temperature effect needs LibreHardwareMonitor (admin, PawnIO), read here as the engine's sensor loop
        // would. Opened before the clock starts: it takes several seconds.
        Sensors? sensors = rgb.Effect == "temperature" ? new Sensors() : null;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        var tick = Stopwatch.StartNew();
        bool listed = false;
        try
        {
            while (!cts.IsCancellationRequested)
            {
                if (sensors != null)
                {
                    sensors.Read();
                    engine.Temperature = sensors.Value(rgb.TempSensor);
                    if (float.IsNaN(engine.Temperature) && !listed && tick.Elapsed > TimeSpan.FromSeconds(0.9))
                    {
                        // The usual reason: a sensor id from another machine or LHM version. Show what there is.
                        listed = true;
                        Console.WriteLine($"no reading from {rgb.TempSensor}; temperature sensors:");
                        foreach (var line in sensors.ListAll().Where(l => l.Contains("Temperature"))) Console.WriteLine("    " + line);
                    }
                }
                if (tick.Elapsed >= TimeSpan.FromSeconds(1))
                {
                    tick.Restart();
                    Console.WriteLine(engine.Describe());
                }
                cts.Token.WaitHandle.WaitOne(250);
            }
        }
        finally { sensors?.Dispose(); }
        Console.WriteLine(engine.Describe());
        return 0;
    }
}
