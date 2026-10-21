using System.Windows;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Rog20Control;

/// <summary>The notification-area icon: open, start the engine, quit. Closing the window only hides it.</summary>
public sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _start;
    private readonly AppModel _model;
    private bool _hintShown;

    public Tray(AppModel model, Action show, Action quit)
    {
        _model = model;
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))!.Stream;
        var menu = new Forms.ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new Drawing.Font("Segoe UI", 9.5f) };
        var open = new Forms.ToolStripMenuItem("Open Rog20 Control", null, (_, _) => show()) { Font = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Bold) };
        _start = new Forms.ToolStripMenuItem("Start engine", null, (_, _) => model.StartEngine.Execute(null));
        menu.Items.AddRange([open, new Forms.ToolStripSeparator(), _start, new Forms.ToolStripSeparator(),
            new Forms.ToolStripMenuItem("Quit", null, (_, _) => quit())]);
        menu.Opening += (_, _) => _start.Visible = model.StartEngine.CanExecute(null);
        _icon = new Forms.NotifyIcon
        {
            Icon = new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
            Text = "Rog20 Control",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) show(); };
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppModel.StateTitle)) _icon.Text = $"Rog20 Control: {model.StateTitle}";
        };
    }

    /// <summary>Called when the window hides to the tray; says so once per session.</summary>
    public void HiddenToTray()
    {
        if (_hintShown) return;
        _hintShown = true;
        _icon.ShowBalloonTip(3000, "Still running", "Rog20 Control keeps running in the notification area. Right-click the icon to quit.", Forms.ToolTipIcon.None);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }

    /// <summary>Menu colours matching the window.</summary>
    private sealed class DarkRenderer() : Forms.ToolStripProfessionalRenderer(new DarkColors())
    {
        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Selected ? Drawing.Color.FromArgb(0xE5, 0xB5, 0x44) : Drawing.Color.FromArgb(0xF4, 0xF2, 0xEE);
            base.OnRenderItemText(e);
        }
    }

    private sealed class DarkColors : Forms.ProfessionalColorTable
    {
        private static readonly Drawing.Color Bg = Drawing.Color.FromArgb(0x15, 0x15, 0x1C);
        private static readonly Drawing.Color Hover = Drawing.Color.FromArgb(0x2A, 0x25, 0x18);
        private static readonly Drawing.Color Edge = Drawing.Color.FromArgb(0x35, 0x32, 0x40);
        public override Drawing.Color ToolStripDropDownBackground => Bg;
        public override Drawing.Color MenuBorder => Edge;
        public override Drawing.Color MenuItemBorder => Hover;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color SeparatorDark => Edge;
        public override Drawing.Color SeparatorLight => Bg;
        public override Drawing.Color ImageMarginGradientBegin => Bg;
        public override Drawing.Color ImageMarginGradientMiddle => Bg;
        public override Drawing.Color ImageMarginGradientEnd => Bg;
    }
}
