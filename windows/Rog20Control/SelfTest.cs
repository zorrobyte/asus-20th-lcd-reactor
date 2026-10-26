using System.IO;
using System.Xml.Linq;
using Rog20Monitor;

namespace Rog20Control;

/// <summary>
/// --selftest OUT [--task NAME]: checks the registry, playlists, settings and task XML, writes PASS/FAIL lines
/// to OUT and exits with the number of failures. With --task it also registers, finds and deletes a scheduled
/// task of that (throwaway) name through the same code the Startup switch uses; it never touches "Rog20Monitor".
/// </summary>
public static class SelfTest
{
    public static int Run(string outPath, string? taskName)
    {
        var lines = new List<string>();
        int failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            lines.Add($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? $"  ({detail})" : "")}");
            if (!ok) failures++;
        }

        // Scene registry
        var ids = SceneRegistry.All.Select(s => s.Id).ToArray();
        Check("registry finds every scene", new[] { "monitor", "game", "warp", "dial", "clock", "black" }.All(ids.Contains), string.Join(",", ids));
        Check("theme is warp on the GPU panel", SceneRegistry.Resolve("theme", SceneTargets.Gpu, false).Id == "warp");
        Check("theme is the dial on the AIO", SceneRegistry.Resolve("theme", SceneTargets.Aio, false).Id == "dial");
        Check("game without a game falls back to monitor", SceneRegistry.Resolve("game", SceneTargets.Gpu, false).Id == "monitor");
        Check("dial on the GPU panel falls back to monitor", SceneRegistry.Resolve("dial", SceneTargets.Gpu, false).Id == "monitor");
        Check("unknown id falls back to monitor", SceneRegistry.Resolve("nope", SceneTargets.Aio, true).Id == "monitor");
        foreach (var scene in SceneRegistry.All)
        {
            bool drew = true;
            try
            {
                using var bmp = new SkiaSharp.SKBitmap(Panels.W / 4, Panels.H / 2);
                using var c = new SkiaSharp.SKCanvas(bmp);
                var st = new DashboardState { Game = DemoData.Game(1) };
                st.Push(DemoData.Snapshot(1));
                c.Scale(0.25f);
                if (scene.Supports(SceneTargets.Gpu)) Scenes.Draw(c, st, false, scene.Id, 0, 0);
                if (scene.Supports(SceneTargets.Aio)) Scenes.Draw(c, st, true, scene.Id, 0, 0);
            }
            catch (Exception e) { drew = false; lines.Add($"      {e.GetType().Name}: {e.Message}"); }
            Check($"scene {scene.Id} draws on its targets", drew);
        }

        // Playlists follow the wall clock; the default 30 + 30 s reproduces --idle cycle.
        var defaults = new EngineSettings();
        var at = new DateTime(2026, 10, 20, 12, 0, 10);
        Check("default GPU playlist: monitor at :10", Playlist.At(defaults.Gpu.Playlist, at).Entry?.Scene == "monitor");
        Check("default GPU playlist: warp at :40", Playlist.At(defaults.Gpu.Playlist, at.AddSeconds(30)).Entry?.Scene == "warp");
        Check("default AIO playlist: dial at :40", Playlist.At(defaults.Aio.Playlist, at.AddSeconds(30)).Entry?.Scene == "dial");
        Check("seconds left", Math.Abs(Playlist.At(defaults.Gpu.Playlist, at).SecondsLeft - 20) < 0.01);
        var skip = new List<PlaylistEntry> { new() { Scene = "clock", Seconds = 10, Enabled = false }, new() { Scene = "black", Seconds = 10 } };
        Check("disabled entries are skipped", Playlist.At(skip, at).Entry?.Scene == "black");
        Check("empty playlist gives nothing", Playlist.At([], at).Entry == null);

        // Settings
        Check("defaults: brightness 100/30, never off, 24 fps, scale 0.5, game auto",
            defaults is { BrightnessDay: 100, BrightnessNight: 30, OffAfterMinutes: 0, Fps: 24, Scale: 0.5f, PixelShift: true, Native: false }
            && defaults.Gpu.GameAuto && defaults.Aio.GameAuto);
        var round = EngineSettings.FromJson(defaults.ToJson());
        Check("settings round-trip through JSON", round.ToJson() == defaults.ToJson());
        var clamped = EngineSettings.FromJson("""{ "fps": 99, "brightnessDay": -5, "gpu": { "playlist": [ { "scene": "clock", "seconds": 1 } ] } }""");
        Check("out-of-range values are clamped", clamped is { Fps: 30, BrightnessDay: 0 } && clamped.Gpu.Playlist[0].Seconds == EngineSettings.MinSeconds);
        Check("missing sections get defaults", EngineSettings.FromJson("{}").Aio.Playlist.Count == 2);

        // Game vs pin
        Check("GameBeatsPin is off by default", !defaults.Gpu.GameBeatsPin && !defaults.Aio.GameBeatsPin);
        var beats = EngineSettings.FromJson("""{ "gpu": { "gameBeatsPin": true } }""");
        Check("GameBeatsPin reads from JSON and round-trips", beats.Gpu.GameBeatsPin && !beats.Aio.GameBeatsPin
            && EngineSettings.FromJson(beats.ToJson()).Gpu.GameBeatsPin && beats.ToJson().Contains("\"gameBeatsPin\": true"));
        Check("missing gameBeatsPin stays off", !EngineSettings.FromJson("""{ "gpu": { "gameAuto": true } }""").Gpu.GameBeatsPin);
        // Priority: screens dark > timed show-now > pin (unless GameBeatsPin) > game > playlist.
        // Pick(screensOn, timed, pinned, game, gameAuto, gameBeatsPin)
        Check("priority: dark beats everything", ScenePriority.Pick(false, true, true, true, true, true) == SceneSource.Off);
        Check("priority: timed beats pin and game", ScenePriority.Pick(true, true, true, true, true, true) == SceneSource.Timed);
        Check("priority: pin beats game by default", ScenePriority.Pick(true, false, true, true, true, false) == SceneSource.Pin);
        Check("priority: game beats pin with GameBeatsPin", ScenePriority.Pick(true, false, true, true, true, true) == SceneSource.Game);
        Check("priority: GameBeatsPin needs game mode on and a game",
            ScenePriority.Pick(true, false, true, true, false, true) == SceneSource.Pin
            && ScenePriority.Pick(true, false, true, false, true, true) == SceneSource.Pin);
        Check("priority: game beats playlist, playlist is last",
            ScenePriority.Pick(true, false, false, true, true, false) == SceneSource.Game
            && ScenePriority.Pick(true, false, false, true, false, false) == SceneSource.Playlist
            && ScenePriority.Pick(true, false, false, false, true, false) == SceneSource.Playlist);

        // Durations typed into the playlist editor
        Check("duration parsing", EntryModel.ParseDuration("90") == 90 && EntryModel.ParseDuration("2m") == 120
            && EntryModel.ParseDuration("1:30") == 90 && EntryModel.ParseDuration("1h") == 3600 && EntryModel.ParseDuration("45 s") == 45
            && EntryModel.ParseDuration("x") == null);
        Check("duration text", EntryModel.Duration(30) == "30 s" && EntryModel.Duration(90) == "1 min 30 s" && EntryModel.Duration(3600) == "1 h");

        // Fans and RGB editors
        Check("number parsing", FansModel.Parse("35") == 35 && FansModel.Parse("35,5 %") == 35.5 && FansModel.Parse("12 s") == 12 && FansModel.Parse("x") == null);
        Check("hex colours", ColorPicker.ParseHex("#E5B544") is { R: 0xE5, G: 0xB5, B: 0x44 } && ColorPicker.ParseHex("0f0") is { G: 0xFF, R: 0 }
            && ColorPicker.ParseHex("#12345") == null && ColorPicker.Hex(System.Windows.Media.Color.FromRgb(1, 2, 255)) == "#0102FF");
        var hsv = ColorPicker.ToHsv(System.Windows.Media.Color.FromRgb(0xE5, 0xB5, 0x44));
        Check("HSV round-trip", ColorPicker.Hex(ColorPicker.FromHsv(hsv.H, hsv.S, hsv.V)) == "#E5B544");
        var rgb = new RgbSettings { Devices = [] };  // without the default RAM-off entry
        RgbModel.SetOverride(rgb, new RgbDevice { Name = "ENE DRAM", Brightness = 30 });
        RgbModel.SetOverride(rgb, new RgbDevice { Name = "Razer Mouse Dock Pro", Mode = "Static", ModeColor = "#00FF00" });
        RgbModel.SetOverride(rgb, new RgbDevice { Name = "GPU", ModeColor = "#FF0000", ModeSpeed = 20 });
        Check("device overrides only while they differ", rgb.Devices.Count == 2 && rgb.For("ENE DRAM").Brightness == 30 && rgb.For("GPU").ModeColor == null);
        RgbModel.SetOverride(rgb, new RgbDevice { Name = "ene dram" });
        Check("a device back at the default drops its override", rgb.Devices.Count == 1 && rgb.For("ENE DRAM").Brightness == 100);
        RgbModel.SetOverride(rgb, new RgbDevice { Name = "Keyboard", Leds = ["#FF0000", "#00FF00"] });
        var rgbRound = EngineSettings.FromJson(new EngineSettings { Rgb = rgb }.ToJson()).Rgb;
        Check("modes and painted LEDs round-trip through JSON", rgbRound.For("Razer Mouse Dock Pro").Mode == "Static"
            && rgbRound.For("Keyboard").Leds.SequenceEqual(["#FF0000", "#00FF00"]) && RgbSettings.Effects.Contains("custom"));

        // Scheduled task
        string exe = Launcher.FindEngine(null) ?? @"C:\Rog20\Rog20Monitor.exe";
        try
        {
            var xml = XDocument.Parse(Launcher.TaskXml(exe));
            XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            Check("task XML: highest privileges at logon",
                xml.Descendants(ns + "RunLevel").Single().Value == "HighestAvailable" && xml.Descendants(ns + "LogonTrigger").Any());
            Check("task XML: runs the engine with --background",
                xml.Descendants(ns + "Command").Single().Value == exe && xml.Descendants(ns + "Arguments").Single().Value == "--background");
        }
        catch (Exception e) { Check("task XML parses", false, e.Message); }
        Check("engine found", Launcher.FindEngine(null) != null, exe);

        if (taskName != null && taskName != Launcher.TaskName)
        {
            var why = Launcher.RegisterTask(exe, taskName);
            Check($"register task {taskName}", why == null, why ?? "");
            Check("task exists afterwards", TaskExists(taskName));
            why = Launcher.UnregisterTask(taskName);
            Check($"delete task {taskName}", why == null, why ?? "");
            Check("task gone afterwards", !TaskExists(taskName));
        }

        lines.Add($"{failures} failure(s)");
        File.WriteAllLines(outPath, lines);
        return failures;
    }

    private static bool TaskExists(string name)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", $"/Query /TN \"{name}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0;
    }
}
