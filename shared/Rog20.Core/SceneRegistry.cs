using System.Reflection;
using SkiaSharp;

namespace Rog20Monitor;

/// <summary>The physical screens a scene can be drawn on.</summary>
[Flags]
public enum SceneTargets
{
    None = 0,

    /// <summary>The Astral RTX 5090 panel: one 2240x1080 canvas.</summary>
    Gpu = 1,

    /// <summary>The Ryujin AIO pair: one 2240x2160 canvas, top screen above bottom (the halves always share a scene).</summary>
    Aio = 2,

    Both = Gpu | Aio,
}

/// <summary>
/// One thing to display on the screens. To add a scene, add a class implementing this interface (with a
/// public parameterless constructor) anywhere in Rog20.Core: <see cref="SceneRegistry"/> finds it, the
/// engine can play it, and the control app lists it in its gallery and playlist editor.
///
/// Layouts are authored at full resolution, <see cref="Panels.W"/> x <see cref="Panels.H"/> per screen; the
/// caller scales the canvas, clears it to <see cref="Gfx.Bg"/> and offsets it for OLED pixel shift. Keep text
/// at 44 px or larger. The GPU panel and the AIO pair are drawn on different threads, so a scene that keeps
/// animation state keeps it per target.
/// </summary>
public interface IScene
{
    /// <summary>Stable id used in settings.json, on the wire and on the command line. Never rename one.</summary>
    string Id { get; }

    /// <summary>Display name, e.g. "System monitor".</summary>
    string Name { get; }

    /// <summary>One or two sentences for the gallery.</summary>
    string Description { get; }

    SceneTargets Targets { get; }

    /// <summary>Only meaningful while a game is in the foreground; drawn as the monitor scene otherwise.</summary>
    bool RequiresGame => false;

    /// <summary>Older ids that resolve to this scene on the targets it supports.</summary>
    IReadOnlyList<string> Aliases => [];

    /// <summary>Position in the gallery, lowest first; ties sort by name.</summary>
    int Order => 100;

    /// <summary>Draws the 2240x1080 GPU panel. Called only if <see cref="Targets"/> includes <see cref="SceneTargets.Gpu"/>.</summary>
    void DrawGpu(SKCanvas c, DashboardState st) => throw new NotSupportedException($"scene {Id} has no GPU panel layout");

    /// <summary>Draws the 2240x2160 AIO canvas. Called only if <see cref="Targets"/> includes <see cref="SceneTargets.Aio"/>.</summary>
    void DrawAio(SKCanvas c, DashboardState st) => throw new NotSupportedException($"scene {Id} has no AIO layout");
}

/// <summary>
/// Every scene, discovered by reflection over this assembly (so adding a scene is adding one class).
/// Rog20.Core is not marked trimmable, so trimmed apps keep every scene class.
/// </summary>
public static class SceneRegistry
{
    /// <summary>What an unknown id, an unsupported target or a game scene without a game falls back to.</summary>
    public const string FallbackId = "monitor";

    private static readonly object Gate = new();
    private static IScene[] _all = Sort(Discover(typeof(IScene).Assembly));

    /// <summary>All scenes in gallery order.</summary>
    public static IReadOnlyList<IScene> All => Volatile.Read(ref _all);

    /// <summary>Adds a scene defined outside Rog20.Core (e.g. one only the screen app has).</summary>
    public static void Register(IScene scene)
    {
        lock (Gate)
        {
            if (_all.Any(s => s.Id == scene.Id)) throw new InvalidOperationException($"duplicate scene id '{scene.Id}'");
            Volatile.Write(ref _all, Sort([.. _all, scene]));
        }
    }

    /// <summary>The scene with exactly this id, or null.</summary>
    public static IScene? Find(string? id) => All.FirstOrDefault(s => s.Id == id);

    public static bool Supports(this IScene scene, SceneTargets target) => (scene.Targets & target) == target;

    /// <summary>
    /// The scene <paramref name="id"/> names for <paramref name="target"/> (by id, then by alias), or null if
    /// none fits. "theme" is the warp streaks on the GPU panel and the instrument dial on the AIO.
    /// </summary>
    public static IScene? Lookup(string? id, SceneTargets target)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var all = All;
        return all.FirstOrDefault(s => s.Id == id && s.Supports(target))
               ?? all.FirstOrDefault(s => s.Supports(target) && s.Aliases.Contains(id));
    }

    /// <summary>What actually gets drawn: <see cref="Lookup"/>, falling back to the monitor scene.</summary>
    public static IScene Resolve(string? id, SceneTargets target, bool hasGame)
    {
        var scene = Lookup(id, target);
        if (scene == null || (scene.RequiresGame && !hasGame)) scene = Find(FallbackId)!;
        return scene;
    }

    private static IScene[] Discover(Assembly assembly)
    {
        var found = assembly.GetTypes()
            .Where(t => typeof(IScene).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false }
                        && t.GetConstructor(Type.EmptyTypes) != null)
            .Select(t => (IScene)Activator.CreateInstance(t)!)
            .ToArray();
        var dup = found.GroupBy(s => s.Id).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) throw new InvalidOperationException($"duplicate scene id '{dup.Key}'");
        return found;
    }

    private static IScene[] Sort(IEnumerable<IScene> scenes) =>
        scenes.OrderBy(s => s.Order).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray();
}
