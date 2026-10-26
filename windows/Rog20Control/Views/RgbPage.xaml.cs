using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Rog20Control;

public partial class RgbPage : UserControl
{
    public RgbPage()
    {
        InitializeComponent();
        DataContext = App.Model;
    }

    /// <summary>Enter commits a typed value.</summary>
    private void OnFieldKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Keyboard.ClearFocus();
    }

    /// <summary>The engine effect, or one of the device's hardware modes.</summary>
    private void OnModeClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var device = (RgbDeviceModel)button.Tag;
        var items = new List<(string, string?, bool, Action)>
        {
            ("Engine effect", device.UsesEffect ? "current" : null, true, () => device.PickMode(null)),
        };
        items.AddRange(device.Modes.Select(m => (m, m == device.ModeText && device.UsesMode ? "current" : (string?)"hardware", true, (Action)(() => device.PickMode(m)))));
        if (!device.HasModes) items.Add(("No hardware modes reported", null, false, () => { }));
        Menus.Show(button, items);
    }

    private void OnProfileClick(object sender, RoutedEventArgs e)
    {
        var rgb = App.Model!.Rgb;
        Menus.Show((Button)sender, rgb.HasProfiles
            ? rgb.Profiles.Select(p => (p, p == rgb.Profile ? "current" : (string?)null, true, (Action)(() => rgb.Profile = p)))
            : [("No profiles reported by OpenRGB", null, false, () => { })]);
    }
}
