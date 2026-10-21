using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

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

    /// <summary>Enter commits a typed duration.</summary>
    private void OnDurationKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Keyboard.ClearFocus();
    }
}
