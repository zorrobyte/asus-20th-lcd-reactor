using System.Windows;
using System.Windows.Controls;

namespace Rog20Control;

public partial class LivePage : UserControl
{
    public LivePage()
    {
        InitializeComponent();
        DataContext = App.Model;
    }

    private void OnShowNow(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var screen = (ScreenModel)button.Tag;
        Menus.Scenes(button, screen, id => App.Model!.ShowNow(screen.Target, id));
    }

    private void OnOpen(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as MainWindow)?.Navigate((string)((Button)sender).Tag);
}
