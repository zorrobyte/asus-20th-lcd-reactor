using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Rog20Monitor;

namespace Rog20Control;

/// <summary>Dropdown menus built on demand (their items depend on the registry and the target).</summary>
public static class Menus
{
    public static void Show(FrameworkElement anchor, IEnumerable<(string Header, string? Hint, bool Enabled, Action Run)> items)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom, VerticalOffset = 6 };
        foreach (var (header, hint, enabled, run) in items)
        {
            var item = new MenuItem { Header = header, InputGestureText = hint ?? "", IsEnabled = enabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>Every scene <paramref name="screen"/> can show; picking one runs <paramref name="pick"/>.</summary>
    public static void Scenes(FrameworkElement anchor, ScreenModel screen, Action<string> pick) =>
        Show(anchor, screen.Available.Select(s => (s.Name, s.RequiresGame ? "needs a game" : (string?)null, true, (Action)(() => pick(s.Id)))));
}
