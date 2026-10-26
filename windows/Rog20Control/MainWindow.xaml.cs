using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace Rog20Control;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, FrameworkElement> _pages = [];

    public MainWindow()
    {
        InitializeComponent();
        StateChanged += (_, _) =>
        {
            // A maximized WindowChrome window overhangs the screen by its resize border.
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
        };
        Loaded += (_, _) => Navigate("LIVE");
    }

    /// <summary>The page names: LIVE, SCENES, PLAYLISTS, FANS, RGB, SETTINGS, ENGINE.</summary>
    public void Navigate(string page)
    {
        foreach (RadioButton nav in Nav.Children)
            if ((string)nav.Content == page && nav.IsChecked != true) { nav.IsChecked = true; return; }
        if (!_pages.TryGetValue(page, out var view))
        {
            view = page switch
            {
                "SCENES" => new GalleryPage(),
                "PLAYLISTS" => new PlaylistsPage(),
                "FANS" => new FansPage(),
                "RGB" => new RgbPage(),
                "SETTINGS" => new SettingsPage(),
                "ENGINE" => new EnginePage(),
                _ => new LivePage(),
            };
            _pages[page] = view;
        }
        Page.Content = view;
    }

    private void OnNav(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) Navigate((string)((RadioButton)sender).Content);
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>Closing hides to the tray; Quit (tray menu) really exits.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!App.Quitting)
        {
            e.Cancel = true;
            Hide();
            (Application.Current as App)?.Tray?.HiddenToTray();
        }
        base.OnClosing(e);
    }
}
