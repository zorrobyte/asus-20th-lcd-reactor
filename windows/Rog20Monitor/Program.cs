using System.Diagnostics;
using Rog20Monitor;
using SkiaSharp;

// Usage:
//   Rog20Monitor                 stream dashboards to every connected Edition 20 screen
//   Rog20Monitor --preview DIR   render each screen once to DIR as JPEG and exit
//   Rog20Monitor --fps N         frames per second per screen (default 10)
//   Rog20Monitor --poll MS       sensor poll interval in milliseconds (default 250)
//   Rog20Monitor --scale S       frame size relative to the 2240x1080 panel (default 1.0). The screens
//                                decode each JPEG on-device, so smaller frames display at higher rates.

//   Rog20Monitor --idle MODE     what to show when no game is running: monitor (default), theme
//                                (animated reactor/warp scenes) or cycle (alternate every 30 s)

//   Rog20Monitor --brightness-day N / --brightness-night N   screen brightness 0-100 (default 100 / 30)
//   Rog20Monitor --location LAT,LON   compute sunrise/sunset for the daylight fade (default 07:00 / 19:00)

string? previewDir = null;
int fps = 10, pollMs = 250, brightDay = 100, brightNight = 30;
float scale = 1f;
string idle = "monitor";
(double, double)? location = null;
var inv = System.Globalization.CultureInfo.InvariantCulture;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--idle" && i + 1 < args.Length) idle = args[++i].ToLowerInvariant();
    else if (args[i] == "--brightness-day" && i + 1 < args.Length) brightDay = Math.Clamp(int.Parse(args[++i]), 0, 100);
    else if (args[i] == "--brightness-night" && i + 1 < args.Length) brightNight = Math.Clamp(int.Parse(args[++i]), 0, 100);
    else if (args[i] == "--location" && i + 1 < args.Length)
    {
        var ll = args[++i].Split(',');
        location = (double.Parse(ll[0], inv), double.Parse(ll[1], inv));
    }
    if (args[i] == "--preview" && i + 1 < args.Length) previewDir = args[++i];
    else if (args[i] == "--fps" && i + 1 < args.Length) fps = Math.Clamp(int.Parse(args[++i]), 1, 30);
    else if (args[i] == "--poll" && i + 1 < args.Length) pollMs = Math.Clamp(int.Parse(args[++i]), 100, 5000);
    else if (args[i] == "--scale" && i + 1 < args.Length)
        scale = Math.Clamp(float.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture), 0.25f, 1f);
}
int frameW = (int)MathF.Round(Panels.W * scale), frameH = (int)MathF.Round(Panels.H * scale);

using var sensors = new Sensors();
using var frameStats = new FrameStats();
var state = new DashboardState();
state.Push(sensors.Read());

if (args.Contains("--frames-debug"))
{
    for (int i = 0; i < 4; i++)
    {
        Thread.Sleep(1500);
        Console.WriteLine(frameStats.Describe());
    }
    return;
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
    Console.WriteLine($"wrote previews to {previewDir}");
    return;
}

// Two writers interleaving 0x5C reports corrupt every frame, so only one instance may drive the screens.
using var screenLock = new Mutex(initiallyOwned: true, @"Global\Rog20Monitor.Screens", out bool ownsScreens);
if (!ownsScreens)
{
    Console.Error.WriteLine("another Rog20Monitor instance is already driving the screens; exiting");
    return;
}

if (Process.GetProcessesByName("ASUS InfoHub Edition 20").Length > 0)
    Console.WriteLine("warning: ASUS InfoHub is running and will fight over the screens; close it first.");

var screens = DiscoverScreens();
if (screens.Count == 0)
{
    Console.Error.WriteLine("no ROG Edition 20 screens found");
    return;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var sensorLoop = Task.Run(async () =>
{
    var timer = new Stopwatch();
    double totalMs = 0;
    int reads = 0;
    while (!cts.IsCancellationRequested)
    {
        timer.Restart();
        var game = frameStats.Current();
        if ((game == null) != (state.Game == null))
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} " + (game == null ? "game mode off" : $"game mode: {game.Name}"));
        state.Game = game;
        state.Push(sensors.Read());
        totalMs += timer.Elapsed.TotalMilliseconds;
        if (++reads == 40)
        {
            frameStats.Trim();
            Console.WriteLine($"sensor read: {totalMs / reads:0.0} ms average");
            totalMs = 0;
            reads = 0;
        }
        var wait = TimeSpan.FromMilliseconds(pollMs) - timer.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait, cts.Token).ContinueWith(_ => { });
    }
});

Console.WriteLine($"streaming to {string.Join(", ", screens.Keys)} at {fps} fps (Ctrl+C to stop)");

// Brightness follows daylight. Re-sent every minute so a screen that reconnected or rebooted picks it up.
var daylight = new Daylight(brightDay, brightNight, location);
var (sunrise, sunset) = daylight.SunTimes(DateTime.Today);
Console.WriteLine($"brightness: day {brightDay}, night {brightNight}; sunrise {sunrise:HH:mm}, sunset {sunset:HH:mm}");
var brightnessLoop = Task.Run(async () =>
{
    int last = -1;
    while (!cts.IsCancellationRequested)
    {
        int level = daylight.BrightnessAt(DateTime.Now);
        if (level != last) Console.WriteLine($"{DateTime.Now:HH:mm:ss} brightness {level}");
        last = level;
        foreach (var screen in screens.Values) screen.SendCommand("brightness", $"{{\"value\":{level}}}");
        await Task.Delay(TimeSpan.FromMinutes(1), cts.Token).ContinueWith(_ => { });
    }
});

// The GPU panel and the AIO pair run independent render/send loops so their work overlaps.
var loops = new[]
{
    StreamLoop("gpu", () => RenderGpu(state)),
    StreamLoop("aio", () => RenderAio(state)),
};
await Task.WhenAll(loops);
await sensorLoop;
foreach (var s in screens.Values) s.Dispose();

Task StreamLoop(string label, Func<List<(string Name, byte[] Jpeg)>> render) => Task.Run(async () =>
{
    var frameTime = TimeSpan.FromSeconds(1.0 / fps);
    var clock = Stopwatch.StartNew();
    var statsStart = clock.Elapsed;
    double renderMs = 0, sendMs = 0;
    int frameCount = 0;
    while (!cts.IsCancellationRequested)
    {
        var start = clock.Elapsed;
        var frames = render();
        var rendered = clock.Elapsed;
        Parallel.ForEach(frames, f =>
        {
            if (screens.TryGetValue(f.Name, out var screen)) screen.Send(f.Jpeg);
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
});

// OLED burn-in guard: every frame is drawn shifted along a slow Lissajous path (±14 px at full
// resolution, ~6-7 minute cycle) so static edges and labels never sit on the same pixels for long.
void ApplyPixelShift(SKCanvas c)
{
    double t = DateTime.UtcNow.TimeOfDay.TotalSeconds;
    c.Clear(Gfx.Bg);
    c.Translate((float)(14 * Math.Sin(t * Math.Tau / 397)), (float)(14 * Math.Sin(t * Math.Tau / 331 + 1.3)));
}

bool ShowTheme() => idle switch
{
    "theme" => true,
    "cycle" => DateTime.Now.Second / 30 % 2 == 1,
    _ => false,
};

// Layouts are authored at 2240x1080 and drawn scaled onto a frameW x frameH surface.
List<(string Name, byte[] Jpeg)> RenderGpu(DashboardState st)
{
    using var surface = SKSurface.Create(new SKImageInfo(frameW, frameH));
    surface.Canvas.Scale(scale);
    ApplyPixelShift(surface.Canvas);
    if (st.Game is { } game) Panels.GameGpu(surface.Canvas, st, game);
    else if (ShowTheme()) Panels.WarpGpu(surface.Canvas, st);
    else Panels.Gpu(surface.Canvas, st);
    using var img = surface.Snapshot();
    return [("gpu", Encode(img))];
}

// Renders the AIO as one tall canvas and encodes the two halves in parallel.
List<(string Name, byte[] Jpeg)> RenderAio(DashboardState st)
{
    using var surface = SKSurface.Create(new SKImageInfo(frameW, frameH * 2));
    surface.Canvas.Scale(scale);
    ApplyPixelShift(surface.Canvas);
    if (st.Game is { } game) Panels.GameAio(surface.Canvas, st, game);
    else if (ShowTheme()) Panels.ReactorAio(surface.Canvas, st);
    else Panels.Aio(surface.Canvas, st);
    using var img = surface.Snapshot();
    byte[]? top = null, bottom = null;
    Parallel.Invoke(
        () => { using var half = img.Subset(new SKRectI(0, 0, frameW, frameH)); top = Encode(half); },
        () => { using var half = img.Subset(new SKRectI(0, frameH, frameW, frameH * 2)); bottom = Encode(half); });
    return [("aio-top", top!), ("aio-bottom", bottom!)];
}

static byte[] Encode(SKImage img)
{
    using var data = img.Encode(SKEncodedImageFormat.Jpeg, 88);
    return data.ToArray();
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
