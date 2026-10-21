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
//   Rog20Monitor --bench SECS    run sensors and both render loops for SECS seconds without opening
//                                any screen, then print per-component CPU time
//   Rog20Monitor --jpeg E        turbo (libjpeg-turbo, default; falls back to skia if missing) or skia
//   Rog20Monitor --render R      gpu (default: Skia Direct3D 12 on the AMD Radeon iGPU only;
//                                falls back to cpu if that adapter or context is unavailable) or cpu

string? previewDir = null;
string renderMode = "gpu", jpegMode = "turbo";
int fps = 10, pollMs = 250, benchSecs = 0;
float scale = 1f;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--preview" && i + 1 < args.Length) previewDir = args[++i];
    else if (args[i] == "--bench" && i + 1 < args.Length) benchSecs = Math.Max(1, int.Parse(args[++i]));
    else if (args[i] == "--render" && i + 1 < args.Length && args[i + 1] is "gpu" or "cpu") renderMode = args[++i];
    else if (args[i] == "--jpeg" && i + 1 < args.Length && args[i + 1] is "turbo" or "skia") jpegMode = args[++i];
    else if (args[i] == "--fps" && i + 1 < args.Length) fps = Math.Clamp(int.Parse(args[++i]), 1, 30);
    else if (args[i] == "--poll" && i + 1 < args.Length) pollMs = Math.Clamp(int.Parse(args[++i]), 100, 5000);
    else if (args[i] == "--scale" && i + 1 < args.Length)
        scale = Math.Clamp(float.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture), 0.25f, 1f);
    else
    {
        Console.Error.WriteLine($"unknown or incomplete argument: {args[i]}");
        return 2;
    }
}
int frameW = (int)MathF.Round(Panels.W * scale), frameH = (int)MathF.Round(Panels.H * scale);

IFrameRenderer renderer = new CpuRenderer();
if (renderMode == "gpu")
{
    var gpu = GpuRenderer.TryCreate(out var why);
    if (gpu != null) renderer = gpu;
    else Console.WriteLine($"GPU rendering unavailable ({why}); falling back to CPU raster");
}
Console.WriteLine($"renderer: {renderer.Description}");
if (Jpeg.Init(jpegMode == "turbo") is string jpegWhy)
    Console.WriteLine($"libjpeg-turbo unavailable ({jpegWhy}); falling back to Skia's JPEG encoder");
Console.WriteLine($"jpeg encoder: {Jpeg.Description}");
using var rendererScope = renderer;

using var sensors = new Sensors();
var state = new DashboardState();
state.Push(sensors.Read());

if (previewDir != null)
{
    Thread.Sleep(1000); // throughput sensors need two samples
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
if (benchSecs == 0)
{
    if (Process.GetProcessesByName("ASUS InfoHub Edition 20").Length > 0)
        Console.WriteLine("warning: ASUS InfoHub is running and will fight over the screens; close it first.");
    screens = DiscoverScreens();
    if (screens.Count == 0)
    {
        Console.Error.WriteLine(AsusScreen.HidDisabled ? "HID disabled by ROG20_NO_HID=1" : "no ROG Edition 20 screens found");
        return 1;
    }
}

using var cts = new CancellationTokenSource();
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

var sensorLoop = Task.Run(async () =>
{
    var timer = new Stopwatch();
    double totalMs = 0;
    int reads = 0;
    while (!cts.IsCancellationRequested)
    {
        timer.Restart();
        using (Prof.Measure("sensor.Read (total)")) state.Push(sensors.Read());
        totalMs += timer.Elapsed.TotalMilliseconds;
        if (++reads == 40)
        {
            Console.WriteLine($"sensor read: {totalMs / reads:0.0} ms average");
            totalMs = 0;
            reads = 0;
        }
        var wait = TimeSpan.FromMilliseconds(pollMs) - timer.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait, cts.Token).ContinueWith(_ => { });
    }
});

if (benchSecs == 0)
    Console.WriteLine($"streaming to {string.Join(", ", screens.Keys)} at {fps} fps (Ctrl+C to stop)");

// The GPU panel and the AIO pair run independent render/send loops so their work overlaps.
var loops = new[]
{
    StreamLoop("gpu", () => RenderGpu(state)),
    StreamLoop("aio", () => RenderAio(state)),
};
await Task.WhenAll(loops);
await sensorLoop;
foreach (var s in screens.Values) s.Dispose();
return 0;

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
        List<(string Name, byte[] Jpeg)> frames;
        using (Prof.Measure($"frame.{label} (total)")) frames = render();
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

// Layouts are authored at 2240x1080 and drawn scaled onto a frameW x frameH surface.
List<(string Name, byte[] Jpeg)> RenderGpu(DashboardState st)
{
    SKPixmap pixels;
    using (Prof.Measure("draw.gpu"))
        pixels = renderer.Render("gpu", frameW, frameH, c => { c.Scale(scale); Panels.Gpu(c, st); });
    using (Prof.Measure("encode.gpu"))
        return [("gpu", Encode(pixels))];
}

// Renders the AIO as one tall canvas and encodes the two halves in parallel.
List<(string Name, byte[] Jpeg)> RenderAio(DashboardState st)
{
    SKPixmap pixels;
    using (Prof.Measure("draw.aio"))
        pixels = renderer.Render("aio", frameW, frameH * 2, c => { c.Scale(scale); Panels.Aio(c, st); });
    byte[]? top = null, bottom = null;
    Parallel.Invoke(
        () => { using var m = Prof.Measure("encode.aio (per half)"); top = Encode(pixels.ExtractSubset(new SKRectI(0, 0, frameW, frameH))); },
        () => { using var m = Prof.Measure("encode.aio (per half)"); bottom = Encode(pixels.ExtractSubset(new SKRectI(0, frameH, frameW, frameH * 2))); });
    return [("aio-top", top!), ("aio-bottom", bottom!)];
}

static byte[] Encode(SKPixmap pixels) => Jpeg.Encode(pixels);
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
