using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rog20Control;

/// <summary>
/// --screenshot DIR: opens the window off-screen, renders every page to DIR as PNG and exits. Used for the
/// README and for reviewing the design without clicking through the app.
/// </summary>
public static class Screenshots
{
    public static async Task Run(MainWindow window, string dir, string size)
    {
        var wh = size.Split('x');
        window.Width = double.Parse(wh[0]);
        window.Height = double.Parse(wh[1]);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -30000;
        window.Top = 0;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();
        Directory.CreateDirectory(dir);

        // Give the engine connection and the smoothed values a few seconds to settle.
        await Task.Delay(5000);
        foreach (var page in new[] { "LIVE", "SCENES", "PLAYLISTS", "SETTINGS", "ENGINE" })
        {
            window.Navigate(page);
            await Task.Delay(1500);
            Save(window, Path.Combine(dir, $"{page.ToLowerInvariant()}.png"));
            if (page == "SCENES" && window.Page.Content is GalleryPage gallery)
            {
                gallery.Select("clock");
                await Task.Delay(1500);
                Save(window, Path.Combine(dir, "scenes-detail.png"));
            }
        }
        Application.Current.Shutdown();
    }

    private static void Save(Window window, string path)
    {
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(root);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        png.Save(f);
    }
}
