using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rog20Control;

/// <summary>
/// --screenshot DIR: opens the window off-screen, renders every page to DIR as PNG and exits. Used for the
/// README and for reviewing the design without clicking through the app. Long pages (FANS, RGB) also get a
/// "-full" render of their whole scrolled content. With --fake-engine (DemoEngine.cs) a few extra states are
/// shot: an open channel editor, the custom effect's LED painter.
/// </summary>
public static class Screenshots
{
    public static async Task Run(MainWindow window, string dir, string size, bool fakeEngine)
    {
        // A page that throws would otherwise leave a hidden window running forever.
        try { await Shoot(window, dir, size, fakeEngine); }
        catch (Exception e) { File.WriteAllText(Path.Combine(dir, "error.txt"), e.ToString()); }
        App.Model?.Flush();
        Application.Current.Shutdown();
    }

    private static async Task Shoot(MainWindow window, string dir, string size, bool fakeEngine)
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
        foreach (var page in new[] { "LIVE", "SCENES", "FANS", "RGB", "SETTINGS", "ENGINE" })
        {
            window.Navigate(page);
            await Task.Delay(1500);
            string name = page.ToLowerInvariant();
            Save(window, Path.Combine(dir, $"{name}.png"));
            if (page is "FANS" or "RGB") SaveFull(window, Path.Combine(dir, $"{name}-full.png"));
            if (page == "SCENES" && window.Page.Content is ScenesPage scenes)
            {
                scenes.Pick("aio");
                await Task.Delay(1500);
                Save(window, Path.Combine(dir, "scenes-aio.png"));
                scenes.Pick("gpu");
            }
            if (page == "FANS" && fakeEngine && App.Model is { Fans.Channels.Count: > 1 } m)
            {
                m.Fans.Channels[1].IsExpanded = true;
                await Task.Delay(800);
                SaveFull(window, Path.Combine(dir, "fans-editing-full.png"));
                m.Fans.Channels[1].IsExpanded = false;
            }
            if (page == "RGB" && fakeEngine && App.Model is { } model)
            {
                // Only with the fake engine, which needs a scratch ROG20_PIPE: these change (and then restore) settings.
                string effect = model.Rgb.Effect;
                model.Rgb.Effect = "custom";
                model.Rgb.PaintColor = "#E5B544";
                if (model.Rgb.Devices.FirstOrDefault(d => d.Type == "DRAM") is { Zones.Count: > 1 } ram)
                    ram.Zones[1].Fill.Execute(null);
                if (model.Rgb.Devices.FirstOrDefault(d => d.Name.Contains("Mouse Dock")) is { } dock)
                {
                    dock.PickMode("Static");
                    dock.IsPainting = true;
                }
                await Task.Delay(1200);
                Save(window, Path.Combine(dir, "rgb-custom.png"));
                SaveFull(window, Path.Combine(dir, "rgb-custom-full.png"));
                model.Rgb.Effect = "temperature";
                await Task.Delay(800);
                Save(window, Path.Combine(dir, "rgb-temperature.png"));
                model.Rgb.Effect = effect;
            }
        }
    }

    private static void Save(Window window, string path)
    {
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        Write(root, root.ActualWidth, root.ActualHeight, path, null);
    }

    /// <summary>The page's whole scrolled content, on the window background.</summary>
    private static void SaveFull(MainWindow window, string path)
    {
        if (window.Page.Content is not UserControl { Content: ScrollViewer { Content: FrameworkElement content } }) return;
        content.UpdateLayout();
        Write(content, content.ActualWidth, content.ActualHeight, path, (Brush)Application.Current.FindResource("Bg"), content.Margin);
    }

    private static void Write(FrameworkElement element, double width, double height, string path, Brush? background, Thickness pad = default)
    {
        var inner = new Rect(pad.Left, pad.Top, width, height);
        (width, height) = (width + pad.Left + pad.Right, height + pad.Top + pad.Bottom);
        var dpi = VisualTreeHelper.GetDpi(element);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(width * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        if (background != null)
        {
            // Render through a brush so the content's offset inside the scroll viewer doesn't matter.
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(background, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null,
                    inner);
            }
            bmp.Render(visual);
        }
        else bmp.Render(element);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        png.Save(f);
    }
}
