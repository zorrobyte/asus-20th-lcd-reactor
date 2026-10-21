using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Rog20Control;

public partial class PlaylistsPage : UserControl
{
    public PlaylistsPage()
    {
        InitializeComponent();
        DataContext = App.Model;
    }

    private void OnAddScene(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var screen = (ScreenModel)button.Tag;
        Menus.Scenes(button, screen, screen.AddScene);
    }

    /// <summary>Clicking a row (not its controls) switches the screen to that entry now.</summary>
    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d != sender; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase or TextBoxBase) return;
        var entry = (EntryModel)((FrameworkElement)sender).DataContext;
        entry.Jump();
    }

    /// <summary>Enter commits a typed duration.</summary>
    private void OnDurationKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Keyboard.ClearFocus();
    }
}
