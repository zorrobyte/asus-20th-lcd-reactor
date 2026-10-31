using System.Diagnostics;
using System.Globalization;
using Rog20Monitor;
using SkiaSharp;

// Usage:
//   Rog20Monitor                 stream dashboards to every connected Edition 20 screen
//   Rog20Monitor --preview DIR   render each screen once to DIR as JPEG and exit
//   Rog20Monitor --fps N         frames per second per screen (default 24)
//   Rog20Monitor --poll MS       sensor poll interval in milliseconds (default 250)
//   Rog20Monitor --scale S       frame size relative to the 2240x1080 panel (default 0.5). The screens
//                                decode each JPEG on-device: at 0.5 they show ~23 fps, at 1.0 only ~8.
//   Rog20Monitor --bench SECS    run sensors and both render loops for SECS seconds without opening
//                                any screen, then print per-component CPU time
//   Rog20Monitor --jpeg E        turbo (libjpeg-turbo, default; falls back to skia if missing) or skia
//   Rog20Monitor --render R      gpu (default: Skia Direct3D 12 on the AMD Radeon iGPU only;
//                                falls back to cpu if that adapter or context is unavailable) or cpu

//   Rog20Monitor --idle MODE     what to show when no game is running: monitor, theme (animated
//                                reactor/warp scenes) or cycle (alternate every 30 s, default)

//   Rog20Monitor --brightness-day N / --brightness-night N   screen brightness 0-100 (default 100 / 30)
//                                fading around sunrise/sunset in Kokomo, IN (static table, Daylight.cs)
//   Rog20Monitor --native        let screens running the Rog20Screen app draw the scenes themselves
//                                (full resolution, 60 fps); --apk PATH overrides the bundled APK
//   Rog20Monitor --off-after MIN screens also dark after MIN minutes without keyboard/mouse input (default 0 =
//                                off). Regardless, they go dark whenever Windows turns the monitor off and
//                                while the PC is locked or asleep
//   Rog20Monitor --settings PATH settings file written by Rog20Control (default %AppData%\Rog20Monitor\settings.json);
//                                flags above that are given explicitly win over it
//   Rog20Monitor --background    no console window; log to %LocalAppData%\Rog20Monitor\engine.log (scheduled task)
//   Rog20Monitor --fans-test SECS  fan control only (settings.json "fans", forced on) for SECS seconds, printing
//                                each second; no screens. For trying curves or the watchdog without the engine.
//   Rog20Monitor --quit          ask the running engine to exit cleanly and wait for it. Use this instead of
//                                killing it: a kill mid-frame leaves a screen holding half a JPEG, which has
//                                wedged an AIO screen until its USB cable was replugged.
//   Rog20Monitor --install-task --user SID [--run]  /  --uninstall-task
//                                register or remove the scheduled task for this exe (the installer; TaskSetup.cs)
//   Rog20Monitor --openrgb-service install|remove --exe PATH [--profile NAME] [--seed DIR]
//   Rog20Monitor --vendor-rgb disable|restore [--user SID]  /  --seed-settings --from DIR --user SID
//                                the installer's other system changes, recorded and undone on uninstall (RigSetup.cs)

if (args.Contains("--quit")) return QuitRunningEngine();
// The installer: register or remove the scheduled task (TaskSetup.cs); no hardware is touched.
if (TaskSetup.Wants(args)) return TaskSetup.Run(args);
// The installer: the OpenRGB service, vendor RGB services, rig settings (RigSetup.cs); no hardware is touched.
if (RigSetup.Wants(args)) return RigSetup.Run(args);
// Fans: the watchdog the engine starts for itself (FanController.cs); it never touches the screens.
int watchdogArg = Array.IndexOf(args, "--fan-watchdog");
if (watchdogArg >= 0 && watchdogArg + 1 < args.Length) return FanController.RunWatchdog(int.Parse(args[watchdogArg + 1]));
// RGB: --rgb-list / --rgb-test run only the lighting engine (no screens, no screen mutex, no control pipe; RgbTool.cs).
if (RgbTool.Wants(args)) return RgbTool.Run(args);

string? previewDir = null;
string renderMode = "gpu", jpegMode = "turbo";
int fps = 24, pollMs = 250, benchSecs = 0, fansTestSecs = 0, brightDay = 100, brightNight = 30, offAfterMin = 0;
bool framesDebug = false, native = false;
string apkPath = Path.Combine(AppContext.BaseDirectory, "Rog20Screen.apk");
float scale = 0.5f;
string idle = "cycle";
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--idle" && i + 1 < args.Length) idle = args[++i].ToLowerInvariant();
    else if (args[i] == "--brightness-day" && i + 1 < args.Length) brightDay = Math.Clamp(int.Parse(args[++i]), 0, 100);
    else if (args[i] == "--brightness-night" && i + 1 < args.Length) brightNight = Math.Clamp(int.Parse(args[++i]), 0, 100);
    else if (args[i] == "--frames-debug") framesDebug = true;
    else if (args[i] == "--off-after" && i + 1 < args.Length) offAfterMin = Math.Max(0, int.Parse(args[++i]));
    else if (args[i] == "--send" && i + 3 < args.Length) i += 3;
    else if (args[i] == "--preview-scene" && i + 2 < args.Length) i += 2;
    else if (args[i] == "--preview-anim" && i + 1 < args.Length) i += 1;
    else if (args[i] == "--list-sensors") { }
    else if (args[i] == "--native") native = true;
    else if (args[i] == "--apk" && i + 1 < args.Length) apkPath = args[++i];
    else if (args[i] == "--preview" && i + 1 < args.Length) previewDir = args[++i];
    else if (args[i] == "--bench" && i + 1 < args.Length) benchSecs = Math.Max(1, int.Parse(args[++i]));
    else if (args[i] == "--fans-test" && i + 1 < args.Length) fansTestSecs = Math.Max(1, int.Parse(args[++i]));
    else if (args[i] == "--render" && i + 1 < args.Length && args[i + 1] is "gpu" or "cpu") renderMode = args[++i];
    else if (args[i] == "--jpeg" && i + 1 < args.Length && args[i + 1] is "turbo" or "skia") jpegMode = args[++i];
    else if (args[i] == "--fps" && i + 1 < args.Length) fps = Math.Clamp(int.Parse(args[++i]), 1, 30);
    else if (args[i] == "--poll" && i + 1 < args.Length) pollMs = Math.Clamp(int.Parse(args[++i]), 100, 5000);
    else if (args[i] == "--scale" && i + 1 < args.Length)
        scale = Math.Clamp(float.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture), 0.25f, 1f);
    else if (EngineHost.TakeArg(args, ref i)) { } // UI: --settings, --background
    else
    {
        Console.Error.WriteLine($"unknown or incomplete argument: {args[i]}");
        return 2;
    }
}
// UI: settings.json (written by Rog20Control, hot-reloaded; EngineHost.cs) supplies whatever the command line
// doesn't set. Scale and native mode apply at the next start, everything else live.
using var engine = new EngineHost(args, new EngineSettings
{
    BrightnessDay = brightDay, BrightnessNight = brightNight, OffAfterMinutes = offAfterMin, Fps = fps, Scale = scale, Native = native,
}, idle);
// A crash that would otherwise leave no trace (the engine runs hidden, with its log in engine.log).
AppDomain.CurrentDomain.UnhandledException += (_, e) => Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss} FATAL: {e.ExceptionObject}");
(brightDay, brightNight, offAfterMin, fps, scale, native) = (engine.Settings.BrightnessDay, engine.Settings.BrightnessNight,
    engine.Settings.OffAfterMinutes, engine.Settings.Fps, engine.Settings.Scale, engine.Settings.Native);
int frameW = (int)MathF.Round(Panels.W * scale), frameH = (int)MathF.Round(Panels.H * scale);

IFrameRenderer renderer = new CpuRenderer();
if (renderMode == "gpu")
{
    var gpu = GpuRenderer.TryCreate(out var why);
    if (gpu != null) renderer = gpu;
    else Console.WriteLine($"GPU rendering unavailable ({why}); falling back to CPU raster");
}
Console.WriteLine($"renderer: {renderer.Description}");
engine.Renderer = renderer.Description; // UI: status
if (Jpeg.Init(jpegMode == "turbo") is string jpegWhy)
    Console.WriteLine($"libjpeg-turbo unavailable ({jpegWhy}); falling back to Skia's JPEG encoder");
Console.WriteLine($"jpeg encoder: {Jpeg.Description}");
using var rendererScope = renderer;

using var sensors = new Sensors();
using var frameStats = new FrameStats();
if (args.Contains("--list-sensors"))
{
    foreach (var line in sensors.ListAll()) Console.WriteLine(line);
    return 0;
}
if (fansTestSecs > 0)
{
    var fs = engine.Settings.Clone().Fans;
    fs.Enabled = true;
    using var test = new FanController(sensors, fs);
    for (int s = 0; s < fansTestSecs * 4; s++)
    {
        sensors.Read();
        test.Tick();
        if (s % 4 == 0)
        {
            var st = test.Status();
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} " + string.Join("  ", st.Channels.Select(c => $"{c.Name} {c.Target:0}>{c.Duty:0}/{c.Reported:0}% {c.Rpm:0}rpm"))
                              + (st.Error != null ? $"  ERROR {st.Error}" : ""));
            Console.WriteLine("         " + string.Join("  ", st.Curves.Select(c => $"{c.Name} {c.Temp:0.0}({c.Used:0.0})>{c.Output:0}" + (c.Health == "ok" ? "" : $" [{c.Health}]"))));
        if (st.Warning != null) Console.WriteLine("         warning: " + st.Warning);
        }
        Thread.Sleep(250);
    }
    return 0;
}
var state = new DashboardState();
state.Push(sensors.Read());

if (framesDebug)
{
    for (int i = 0; i < 4; i++)
    {
        Thread.Sleep(1500);
        Console.WriteLine(frameStats.Describe());
    }
    return 0;
}

// --preview-scene ID DIR: render one scene at full resolution (PNG, CPU raster) for scene development: the GPU
// panel and the AIO pair, at 0, 1 and 2.5 s so animations show. Opens no screens; with ROG20_DEMO=1 (or game)
// it needs no hardware or admin at all.
int previewScene = Array.IndexOf(args, "--preview-scene");
if (previewScene >= 0 && previewScene + 2 < args.Length)
{
    string id = args[previewScene + 1], dir = args[previewScene + 2];
    Directory.CreateDirectory(dir);
    state.Game = frameStats.Current();
    var start = DateTime.UtcNow;
    foreach (double at in new[] { 0, 1, 2.5 })
    {
        while ((DateTime.UtcNow - start).TotalSeconds < at) { state.Push(sensors.Read()); Thread.Sleep(100); }
        state.Push(sensors.Read());
        foreach (var (target, aio, h) in new[] { ("gpu", false, Panels.H), ("aio", true, Panels.H * 2) })
        {
            using var surface = SKSurface.Create(new SKImageInfo(Panels.W, h));
            Scenes.Draw(surface.Canvas, state, aio, id, 0, 0);
            using var png = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(dir, $"{id}-{target}-{at:0.0}s.png"), png.ToArray());
        }
    }
    // --preview-anim SECS: also a real-time frame sequence at half resolution (what the screens get) and 12 fps,
    // in DIR\<id>-<target>\0000.png ..., for docs/make-scene-gifs.ps1.
    int anim = Array.IndexOf(args, "--preview-anim");
    if (anim >= 0 && anim + 1 < args.Length && double.TryParse(args[anim + 1], CultureInfo.InvariantCulture, out double secs))
    {
        var sw = Stopwatch.StartNew();
        var lastRead = TimeSpan.Zero;
        foreach (var (target, aio, h) in new[] { ("gpu", false, Panels.H), ("aio", true, Panels.H * 2) })
            Directory.CreateDirectory(Path.Combine(dir, $"{id}-{target}"));
        for (int f = 0; f < secs * 12; f++)
        {
            while (sw.Elapsed < TimeSpan.FromSeconds(f / 12.0)) Thread.Sleep(2);
            if (sw.Elapsed - lastRead > TimeSpan.FromMilliseconds(250)) { state.Push(sensors.Read()); lastRead = sw.Elapsed; }
            foreach (var (target, aio, h) in new[] { ("gpu", false, Panels.H), ("aio", true, Panels.H * 2) })
            {
                using var surface = SKSurface.Create(new SKImageInfo(Panels.W / 2, h / 2));
                surface.Canvas.Scale(0.5f);
                Scenes.Draw(surface.Canvas, state, aio, id, 0, 0);
                using var png = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(dir, $"{id}-{target}", $"{f:0000}.png"), png.ToArray());
            }
        }
        Console.WriteLine($"wrote {secs * 12:0} animation frames per target");
    }

    var resolvedGpu = SceneRegistry.Resolve(id, SceneTargets.Gpu, state.Game != null);
    var resolved = SceneRegistry.Resolve(id, SceneTargets.Aio, state.Game != null);
    Console.WriteLine($"wrote {id} previews to {dir} (an unknown or unsupported id falls back to monitor)");
    Console.WriteLine($"resolves: gpu={resolvedGpu.Id} aio={resolved.Id}");
    return 0;
}

if (previewDir != null)
{
    // Throughput sensors need two samples; PresentMon takes a few seconds to deliver frames.
    var waitUntil = DateTime.UtcNow.AddSeconds(5);
    do Thread.Sleep(500);
    while ((state.Game = frameStats.Current()) == null && DateTime.UtcNow < waitUntil);
    state.Push(sensors.Read());
    Directory.CreateDirectory(previewDir);
    foreach (var (name, jpeg) in RenderGpu(state).Concat(RenderAio(state)))
        File.WriteAllBytes(Path.Combine(previewDir, name + ".jpg"), jpeg);
    if (renderer is GpuRenderer)
    {
        // Same state through the CPU rasterizer, to check that the GPU output matches it.
        using var cpu = new CpuRenderer();
        foreach (var (key, h, draw) in new (string, int, Action<SKCanvas>)[]
                 {
                     ("gpu", frameH, c => { c.Scale(scale); Panels.Gpu(c, state); }),
                     ("aio", frameH * 2, c => { c.Scale(scale); Panels.Aio(c, state); }),
                 })
        {
            var a = renderer.Render(key, frameW, h, draw).GetPixelSpan<uint>().ToArray();
            var b = cpu.Render(key, frameW, h, draw).GetPixelSpan<uint>();
            long diffPx = 0, sum = 0;
            int max = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] == b[i]) continue;
                diffPx++;
                for (int s = 0; s < 24; s += 8)
                {
                    int d = Math.Abs((int)((a[i] >> s) & 0xFF) - (int)((b[i] >> s) & 0xFF));
                    sum += d;
                    max = Math.Max(max, d);
                }
            }
            Console.WriteLine($"{key}: GPU vs CPU raster: {diffPx * 100.0 / a.Length:0.00}% of pixels differ, " +
                              $"max channel diff {max}, mean abs diff {sum / (3.0 * a.Length):0.000}");
        }
    }
    Console.WriteLine($"wrote previews to {previewDir}");
    return 0;
}

// Bench mode never enumerates or opens any HID device.
Dictionary<string, AsusScreen> screens = [];
Mutex? screenLock = null;
if (benchSecs == 0)
{
    // Two writers interleaving 0x5C reports corrupt every frame, so only one instance may drive the screens.
    screenLock = new Mutex(initiallyOwned: true, @"Global\Rog20Monitor.Screens", out bool ownsScreens);
    if (!ownsScreens)
    {
        Console.Error.WriteLine("another Rog20Monitor instance is already driving the screens; exiting");
        return 3;
    }
    if (Process.GetProcessesByName("ASUS InfoHub Edition 20").Length > 0)
        Console.WriteLine("warning: ASUS InfoHub is running and will fight over the screens; close it first.");
    screens = DiscoverScreens();
    // Troubleshooting: --send SCREEN CMD JSON sends one command to one screen and exits.
    int send = Array.IndexOf(args, "--send");
    if (send >= 0)
    {
        var target = screens[args[send + 1]];
        Console.WriteLine($"{args[send + 2]} {args[send + 3]} -> {target.Name}: {target.SendCommand(args[send + 2], args[send + 3])}");
        return 0;
    }
    if (screens.Count == 0 && !engine.Settings.Fans.Enabled && !engine.Settings.Rgb.Enabled)
    {
        Console.Error.WriteLine(AsusScreen.HidDisabled ? "HID disabled by ROG20_NO_HID=1" : "no ROG Edition 20 screens found");
        return 1;
    }
}

using var cts = new CancellationTokenSource();
var loopFaults = new Dictionary<string, DateTime>(); // LoopFault: last time each loop's exception was logged
if (benchSecs > 0)
{
    Console.WriteLine($"bench mode: no screens are opened; measuring for {benchSecs} s after a 3 s warm-up");
    Prof.Calibrate();
    Prof.Enabled = true;
    _ = Task.Run(async () =>
    {
        // Skip the first seconds (JIT, font cache, first storage read) and measure the rest.
        await Task.Delay(TimeSpan.FromSeconds(3));
        var proc = Process.GetCurrentProcess();
        proc.Refresh();
        var cpu0 = proc.TotalProcessorTime;
        var sw = Stopwatch.StartNew();
        Prof.Reset();
        await Task.Delay(TimeSpan.FromSeconds(benchSecs));
        proc.Refresh();
        var cpu = proc.TotalProcessorTime - cpu0;
        Console.WriteLine($"\nbench: scale {scale}, fps {fps}, poll {pollMs} ms, {sw.Elapsed.TotalSeconds:0.0} s measured");
        Prof.Report(sw.Elapsed);
        Console.WriteLine($"whole process: {cpu.TotalMilliseconds / sw.Elapsed.TotalMilliseconds * 100:0.0}% of one core " +
                          $"({cpu.TotalSeconds:0.00} s CPU)");
        cts.Cancel();
    });
}
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

if (benchSecs == 0)
    Console.WriteLine($"streaming to {string.Join(", ", screens.Keys)} at {fps} fps (Ctrl+C to stop)");

// Brightness follows daylight. Re-sent every minute so a screen that reconnected or rebooted picks it up.
var daylight = new Daylight(brightDay, brightNight);
var (sunrise, sunset) = daylight.SunTimes(DateTime.Today);
Console.WriteLine($"brightness: day {brightDay}, night {brightNight}; sunrise {sunrise:HH:mm}, sunset {sunset:HH:mm}");
void SetBrightness(int? level = null)
{
    int value = level ?? daylight.BrightnessAt(DateTime.Now);
    engine.Brightness = value; // UI: status
    // Native mode sends nothing over HID (no frames, no commands): the screens are driven over ADB only.
    if (native) return;
    foreach (var screen in screens.Values) screen.SendCommand("brightness", $"{{\"value\":{value}}}");
}

using var power = benchSecs == 0
    ? new ScreenPower(TimeSpan.FromMinutes(offAfterMin), () => state.Game != null, SetBrightness)
    : null;
byte[] blackFrame = BlackFrame();

var brightnessLoop = Task.Run(async () =>
{
    int last = -1;
    while (!cts.IsCancellationRequested)
    {
        // While paused the screens are dark; a brightness command would light them again.
        if (power is not { Active: false })
        {
            try
            {
                int level = daylight.BrightnessAt(DateTime.Now);
                if (level != last) Console.WriteLine($"{DateTime.Now:HH:mm:ss} brightness {level}");
                last = level;
                SetBrightness(level);
            }
            catch (Exception e) { LoopFault("brightness", e); } // else the loop would end and brightness never update again
        }
        await Task.Delay(TimeSpan.FromMinutes(1), cts.Token).ContinueWith(_ => { });
    }
});

// A screen can enumerate minutes after boot (the 5090 panel has come up 13 min after the engine started), so missing
// screens are looked for again every 5 s. The map is replaced, never changed in place: the loops read it unlocked.
var rediscoverLoop = native || benchSecs > 0 ? Task.CompletedTask : Task.Run(async () =>
{
    while (!cts.IsCancellationRequested)
    {
        await Task.Delay(5000, cts.Token).ContinueWith(_ => { });
        if (cts.IsCancellationRequested || screens.Count >= 3) continue;
        try
        {
            var added = DiscoverScreens().Where(s => !screens.ContainsKey(s.Key)).ToList();
            if (added.Count == 0) continue;
            var next = new Dictionary<string, AsusScreen>(screens);
            foreach (var (name, screen) in added) next[name] = screen;
            screens = next;
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} found {string.Join(", ", added.Select(s => s.Key))}; now streaming to {string.Join(", ", screens.Keys)}");
            if (power is not { Active: false }) SetBrightness();
        }
        catch (Exception e) { LoopFault("rediscover", e); }
    }
});

// --native: screens running the Rog20Screen app draw the scenes themselves at full resolution and 60 fps;
// the PC only sends readings. Any screen whose app isn't reachable keeps getting JPEG frames.
var links = new Dictionary<string, NativeLink>();
if (native && benchSecs == 0)
{
    foreach (var (name, screen) in screens)
        links[name] = new NativeLink(screen.Serial, name, 47021 + links.Count, apkPath);
    _ = Task.Run(async () =>
    {
        while (!cts.IsCancellationRequested)
        {
            // One screen at a time: heavy parallel ADB traffic (app updates) has hung the bottom AIO screen's adbd.
            foreach (var l in links.Values) l.EnsureConnected();
            await Task.Delay(2000, cts.Token).ContinueWith(_ => { });
        }
    });
}
// A screen with the app gets no JPEG frames in native mode, even while its app isn't connected; only screens
// without the app are streamed to.
bool IsNative(string name) => links.TryGetValue(name, out var l) && (l.Connected || l.Registered);
// While a screen app update is pushing over ADB, no screen gets HID frames: the bulk ADB transfer and the
// JPEG stream together have hung a screen's adbd. Screens hold their last frame meanwhile.
bool Updating() => links.Values.Any(l => l.Updating);

// UI: status hooks, live settings changes and the control channel for Rog20Control (EngineHost.cs, ControlServer.cs).
engine.Bench = benchSecs > 0;
engine.ScreensOn = () => power is not { Active: false };
engine.Screens = () => screens.Keys;
engine.NativeScreens = () => links.Where(l => l.Value.Connected).Select(l => l.Key);
engine.QuitRequested += cts.Cancel;
engine.Changed += s =>
{
    daylight = new Daylight(s.BrightnessDay, s.BrightnessNight);
    fps = s.Fps;
    if (power != null) power.OffAfter = TimeSpan.FromMinutes(s.OffAfterMinutes);
    if (power is not { Active: false }) SetBrightness();
};
// Fans: curves from settings.json, run from the sensor loop below on the same LHM instance (FanController.cs).
using var fans = benchSecs == 0 ? new FanController(sensors, engine.Settings.Fans) : null;
if (fans != null)
{
    engine.FanStatus = fans.Status;
    engine.Changed += s => fans.Apply(s.Fans);
}
// RGB: lighting through the OpenRGB service on its own thread (Lighting.cs), live with settings.json; not in bench mode.
using var rgb = benchSecs == 0 ? new RgbEngine() : null;
rgb?.Apply(engine.Settings.Rgb);
engine.Changed += s => rgb?.Apply(s.Rgb);
if (rgb != null) engine.Rgb = rgb.Status;
// Keyboard roller/dial: the BlackWidow's wheel events become volume keys (WheelRemap.cs); not in bench mode.
using var wheel = benchSecs == 0 ? new WheelRemap(engine.Settings.Input) : null;
engine.Changed += s => wheel?.Apply(s.Input);
engine.StartControl();

var sensorLoop = Task.Run(async () =>
{
    var timer = new Stopwatch();
    var pcClock = Stopwatch.StartNew();
    double totalMs = 0, lastT = 0;
    float spin = 0;
    int reads = 0;
    while (!cts.IsCancellationRequested)
    {
        timer.Restart();
        try
        {
            var game = frameStats.Current();
            if ((game == null) != (state.Game == null))
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} " + (game == null ? "game mode off" : $"game mode: {game.Name}"));
            state.Game = game;
            Snapshot snap;
            using (Prof.Measure("sensor.Read (total)")) snap = sensors.Read();
            fans?.Tick(); // Fans: once a second, on this thread (LHM isn't thread-safe)
            if (rgb?.TemperatureSensor is { } rgbSensor) rgb.Temperature = sensors.Value(rgbSensor); // RGB: temperature effect (Sensors is loop-thread only)

            if (links.Count > 0 || engine.HasClients) // UI: the control app previews from the same lines
            {
                // Encode before Push: Push smooths the snapshot in place, and the screens smooth it themselves.
                double t = pcClock.Elapsed.TotalSeconds;
                float rate = Panels.ReactorSpinRate(snap);
                spin += (float)(t - lastT) * rate;
                lastT = t;
                // UI: one line per target (the GPU panel and the AIO pair can show different scenes); black while dark.
                var lines = engine.PublishUpdates(t, snap, game, spin, rate);
                foreach (var (name, l) in links) l.Send(lines[name.StartsWith("aio") ? "aio" : "gpu"]);
            }
            state.Push(snap);

            totalMs += timer.Elapsed.TotalMilliseconds;
            if (++reads == 40)
            {
                frameStats.Trim();
                Console.WriteLine($"sensor read: {totalMs / reads:0.0} ms average");
                totalMs = 0;
                reads = 0;
            }
        }
        catch (Exception e) when (!cts.IsCancellationRequested)
        {
            // One bad read must not end the loop: nothing else notices, and the screens would show frozen numbers.
            LoopFault("sensors", e);
        }
        var wait = TimeSpan.FromMilliseconds(pollMs) - timer.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait, cts.Token).ContinueWith(_ => { });
    }
});

// The GPU panel and the AIO pair run independent render/send loops so their work overlaps. Native mode streams
// nothing: HID is only used to find the screens' serial numbers, never opened.
var loops = native ? [] : new[]
{
    StreamLoop("gpu", ["gpu"], () => RenderGpu(state)),
    StreamLoop("aio", ["aio-top", "aio-bottom"], () => RenderAio(state)),
};
await Task.WhenAll(loops);
await sensorLoop;
await brightnessLoop; // it may be mid-command: the screens are closed only after it is done
await rediscoverLoop;
foreach (var l in links.Values) l.Dispose();
foreach (var s in screens.Values) s.Dispose();
return 0;

Task StreamLoop(string label, string[] targets, Func<List<(string Name, byte[] Jpeg)>> render) => Task.Run(async () =>
{
    var clock = Stopwatch.StartNew();
    var statsStart = clock.Elapsed;
    double renderMs = 0, sendMs = 0;
    int frameCount = 0;
    while (!cts.IsCancellationRequested)
    {
      try
      {
        if (targets.All(IsNative) || Updating())
        {
            // Every screen of this loop draws for itself (nothing to render here), or an update is pushing.
            await Task.Delay(500, cts.Token).ContinueWith(_ => { });
            continue;
        }
        if (power is { Active: false })
        {
            // A black frame keeps the OLED pixels off; without frames the screens play their standby video.
            foreach (var name in targets)
                if (!IsNative(name) && screens.TryGetValue(name, out var screen)) screen.Send(blackFrame);
            await Task.Delay(1000, cts.Token).ContinueWith(_ => { });
            continue;
        }
        var start = clock.Elapsed;
        var frameTime = TimeSpan.FromSeconds(1.0 / fps); // UI: fps can change with settings.json
        List<(string Name, byte[] Jpeg)> frames;
        using (Prof.Measure($"frame.{label} (total)")) frames = render();
        engine.FrameDone(label); // UI: status fps
        var rendered = clock.Elapsed;
        Parallel.ForEach(frames, f =>
        {
            if (!IsNative(f.Name) && screens.TryGetValue(f.Name, out var screen)) screen.Send(f.Jpeg);
        });
        renderMs += (rendered - start).TotalMilliseconds;
        sendMs += (clock.Elapsed - rendered).TotalMilliseconds;
        if (++frameCount == fps * 5)
        {
            double secs = (clock.Elapsed - statsStart).TotalSeconds;
            Console.WriteLine($"[{label}] {frameCount / secs:0.0} fps actual; render {renderMs / frameCount:0} ms, " +
                              $"send {sendMs / frameCount:0} ms per frame; jpeg {string.Join("/", frames.Select(f => f.Jpeg.Length / 1024))} KB");
            (frameCount, renderMs, sendMs, statsStart) = (0, 0, 0, clock.Elapsed);
        }
        var wait = frameTime - (clock.Elapsed - start);
        if (wait > TimeSpan.Zero) await Task.Delay(wait, cts.Token).ContinueWith(_ => { });
      }
      catch (Exception e) when (!cts.IsCancellationRequested)
      {
        // A failed render or send (a screen unplugged mid-frame, a bad scene) must not end this screen's loop for good.
        LoopFault(label, e);
        await Task.Delay(1000, cts.Token).ContinueWith(_ => { });
      }
    }
});

// Logs a loop's exception, at most once every 10 s per loop so a persistent fault doesn't flood the log.
void LoopFault(string loop, Exception e)
{
    lock (loopFaults)
    {
        if (loopFaults.TryGetValue(loop, out var last) && DateTime.UtcNow - last < TimeSpan.FromSeconds(10)) return;
        loopFaults[loop] = DateTime.UtcNow;
    }
    Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss} [{loop}] {e.GetType().Name}: {e.Message}; carrying on");
}

// UI: the scene for each target comes from EngineHost: an override from the control app, else game mode,
// else the target's playlist (by default monitor and theme alternating every 30 s, as --idle cycle did).
void DrawScene(SKCanvas c, DashboardState st, bool aio)
{
    c.Scale(scale);
    var (dx, dy) = engine.Shift();
    Scenes.Draw(c, st, aio, engine.SceneFor(aio ? "aio" : "gpu", st.Game), dx, dy);
}

// Layouts are authored at 2240x1080 and drawn scaled onto a frameW x frameH surface.
List<(string Name, byte[] Jpeg)> RenderGpu(DashboardState st)
{
    SKPixmap pixels;
    using (Prof.Measure("draw.gpu"))
        pixels = renderer.Render("gpu", frameW, frameH, c => DrawScene(c, st, aio: false));
    using (Prof.Measure("encode.gpu"))
        return [("gpu", Encode(pixels))];
}

// Renders the AIO as one tall canvas and encodes the two halves in parallel.
List<(string Name, byte[] Jpeg)> RenderAio(DashboardState st)
{
    SKPixmap pixels;
    using (Prof.Measure("draw.aio"))
        pixels = renderer.Render("aio", frameW, frameH * 2, c => DrawScene(c, st, aio: true));
    byte[]? top = null, bottom = null;
    Parallel.Invoke(
        () => { using var m = Prof.Measure("encode.aio (per half)"); top = Encode(pixels.ExtractSubset(new SKRectI(0, 0, frameW, frameH))!); },
        () => { using var m = Prof.Measure("encode.aio (per half)"); bottom = Encode(pixels.ExtractSubset(new SKRectI(0, frameH, frameW, frameH * 2))!); });
    return [("aio-top", top!), ("aio-bottom", bottom!)];
}

static byte[] Encode(SKPixmap pixels) => Jpeg.Encode(pixels);

byte[] BlackFrame()
{
    using var bmp = new SKBitmap(frameW, frameH);
    bmp.Erase(SKColors.Black);
    return Encode(bmp.PeekPixels());
}
// GPU panel = 0B05:1E5A; AIO screens = 0B05:1E2C, told apart by product string
// ("HID Interface USB2" is the top screen, "USB1" the bottom one).
static Dictionary<string, AsusScreen> DiscoverScreens()
{
    var found = new Dictionary<string, AsusScreen>();
    foreach (var d in AsusScreen.Enumerate())
    {
        string serial = AsusScreen.SafeSerial(d), product = "";
        try { product = d.GetProductName(); } catch { }
        string? name = d.ProductID == AsusScreen.PidAstral ? "gpu"
            : product.EndsWith("USB2") ? "aio-top"
            : product.EndsWith("USB1") ? "aio-bottom"
            : null;
        if (name != null && !found.ContainsKey(name)) found[name] = new AsusScreen(name, serial);
    }
    return found;
}

// --quit: the same "quit" message Rog20Control sends. The engine finishes the frame it's on, closes the screens
// and exits. Returns 0 once no engine is running.
static int QuitRunningEngine()
{
    var running = Process.GetProcessesByName("Rog20Monitor").Where(p => p.Id != Environment.ProcessId).ToArray();
    if (running.Length == 0) { Console.WriteLine("no engine running"); return 0; }
    try
    {
        using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", ControlProtocol.PipeName, System.IO.Pipes.PipeDirection.InOut);
        pipe.Connect(3000);
        using var writer = new StreamWriter(pipe, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        writer.WriteLine(ControlProtocol.Encode(new ControlMessage { Type = "quit" }));
    }
    catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"couldn't reach the engine's control channel: {e.Message}");
        return 1;
    }
    bool exited = running.All(p => p.WaitForExit(15_000));
    Console.WriteLine(exited ? "engine exited" : "engine still running after 15 s");
    return exited ? 0 : 1;
}
