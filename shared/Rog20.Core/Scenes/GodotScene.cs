using System.Collections.Concurrent;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// A scene rendered by a Godot project (`godot/&lt;Project&gt;`) on the PC's Radeon iGPU, never the RTX 5090.
/// Drawing it only shows the newest frame that project produced; the engine's GodotHost starts the project
/// while the scene is on screen (see <see cref="ExternalFrames.Wanted"/>), feeds it the sensor readings and
/// publishes its frames. Until the first frame arrives, and wherever no host runs (the control app's previews,
/// the screen app), a "starting" card is drawn instead. A Godot scene is one subclass naming its project.
/// </summary>
public abstract class GodotScene : IScene
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract string Description { get; }
    public virtual SceneTargets Targets => SceneTargets.Both;
    public abstract int Order { get; }

    /// <summary>Folder under <c>godot/</c> holding the project (built from <c>godot/_template</c>).</summary>
    public abstract string Project { get; }

    public void DrawGpu(SKCanvas c, DashboardState st) => Draw(c, "gpu", Panels.W, Panels.H);
    public void DrawAio(SKCanvas c, DashboardState st) => Draw(c, "aio", Panels.W, Panels.H * 2);

    private void Draw(SKCanvas c, string target, int w, int h)
    {
        string key = ExternalFrames.Key(Id, target);
        ExternalFrames.Want(key);
        var frame = ExternalFrames.Latest(key);
        if (frame != null)
        {
            c.Clear(SKColors.Black);
            c.DrawImage(frame, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear));
            return;
        }
        Background(c, w, h);
        float y = target == "aio" ? Panels.H / 2f : h / 2f; // AIO: centred on the top screen, clear of the seam
        Label(c, Name.ToUpperInvariant(), w / 2f, y - 20, 96, Gold, SKTextAlign.Center, bold: true);
        Label(c, "STARTING ON THE RADEON iGPU", w / 2f, y + 70, 48, Dim, SKTextAlign.Center, bold: true);
    }
}

/// <summary>
/// Frames produced outside the scene code (Godot renderers), keyed "&lt;scene id&gt;:&lt;gpu|aio&gt;", and which keys
/// scenes asked for recently. Thread-safe: the host publishes from network threads while scenes draw.
/// </summary>
public static class ExternalFrames
{
    private sealed class Slot
    {
        public SKImage? Image;
        // Replaced frames stay alive a few more frames: a draw that fetched one just before it was replaced
        // finishes long before it's disposed (a draw takes milliseconds; frames arrive every ~40 ms).
        public readonly Queue<SKImage> Retired = new();
    }

    private const int RetireDepth = 4;

    private static readonly ConcurrentDictionary<string, Slot> Frames = new();
    private static readonly ConcurrentDictionary<string, DateTime> Requests = new();

    public static string Key(string sceneId, string target) => $"{sceneId}:{target}";

    /// <summary>Called by a scene on every draw.</summary>
    public static void Want(string key) => Requests[key] = DateTime.UtcNow;

    /// <summary>Keys drawn within <paramref name="within"/>.</summary>
    public static IEnumerable<string> Wanted(TimeSpan within)
    {
        var since = DateTime.UtcNow - within;
        return Requests.Where(kv => kv.Value >= since).Select(kv => kv.Key).ToArray();
    }

    /// <summary>Replaces the frame for <paramref name="key"/>; takes ownership of <paramref name="image"/>.</summary>
    public static void Publish(string key, SKImage image)
    {
        var slot = Frames.GetOrAdd(key, _ => new Slot());
        lock (slot)
        {
            if (slot.Image != null) slot.Retired.Enqueue(slot.Image);
            slot.Image = image;
            while (slot.Retired.Count > RetireDepth) slot.Retired.Dequeue().Dispose();
        }
    }

    /// <summary>
    /// The newest frame, or null. Owned by this class: don't dispose it, and draw it right away (it stays valid
    /// for the next few published frames, far longer than a draw takes).
    /// </summary>
    public static SKImage? Latest(string key)
    {
        if (!Frames.TryGetValue(key, out var slot)) return null;
        lock (slot) return slot.Image;
    }

    /// <summary>Drops a key's frame (its renderer stopped), so the "starting" card shows next time.</summary>
    public static void Clear(string key)
    {
        if (!Frames.TryRemove(key, out var slot)) return;
        lock (slot)
        {
            // A draw may still hold the current frame; let it go to the finalizer rather than free it now.
            slot.Image = null;
            while (slot.Retired.Count > 0) slot.Retired.Dequeue().Dispose();
        }
    }
}
