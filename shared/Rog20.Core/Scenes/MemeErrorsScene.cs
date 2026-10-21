using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// "Task failed successfully": a never-ending cascade of absurd retro alert dialogs across the two AIO screens,
/// each one written from a live reading ("Your CPU is at 72 °C. Would you like it to be? [Yes] [Also yes]",
/// "Not enough RAM: only 95.3 GB free."). Dialogs pop in one per second, alternating screens, and a little
/// pointer flies over to click each one closed after nine seconds; its colour, icon and urgency follow the
/// reading it is about (cool blue info, gold warning, red error). The bottom screen ends in a taskbar with
/// an OK-click counter and a progress bar that is always almost done.
/// </summary>
public sealed class MemeErrorsScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    public string Id => "meme-errors";
    public string Name => "Task Failed Successfully";
    public string Description => "A cascade of absurd retro error dialogs written from live readings (\"Your CPU is at 72 °C. Would you like it to be?\"), clicked closed one by one, with an OK counter and a progress bar stuck at 99%.";
    public SceneTargets Targets => SceneTargets.Aio;
    public int Order => 97;

    // ---------------------------------------------------------------- timeline
    // Dialog g spawns at g * Step on screen g % 2 and is clicked at spawn + Life. Life is an odd number of
    // Steps, so a dialog's last second (raised to the front for its click) never overlaps a new dialog on the
    // same screen. Five cascade slots per screen > Life / (2 Step) alive at once, so slots never collide.
    private const float Step = 1.0f, Life = 9.0f, Preroll = 9.6f, CloseAnim = 0.26f, OpenAnim = 0.22f, ZoomIn = 0.16f;
    private const float RaiseLead = 0.95f, PressTime = 0.32f;
    private const int Slots = 5;

    // ---------------------------------------------------------------- geometry
    private const float DlgW = 1320, TitleH = 76, BtnH = 92, LineH = 72, BodyX = 196, Pad = 12;
    private const float TopMin = 150, TopMax = H - 18, BotMin = H + 24, BotMax = 2 * H - 146;
    private const float TaskTop = 2 * H - 124;

    private static readonly SKTypeface BoldFace = Face("BarlowSemiCondensed-Bold.ttf");
    private static readonly SKTypeface SemiFace = Face("BarlowSemiCondensed-SemiBold.ttf");
    private static readonly SKColor Panel = new(0x0E, 0x0D, 0x13);
    private static readonly SKColor ButtonFill = new(0x19, 0x17, 0x1F);
    private static readonly SKPoint[] DotGrid = BuildDots();

    // Only the AIO draws this scene, so one start time is all the per-target state there is.
    private DateTime? _start;

    private enum Icon { Info, Warn, Error, Question }

    /// <summary>A dialog's content. In <see cref="Body"/>, text between '|' marks is a live value.</summary>
    private sealed record Msg(string Title, string Body, string[] Buttons, float Sev, Icon? Icon = null);

    private readonly record struct Token(string Text, bool Value, bool Space);

    private sealed class Dlg
    {
        public int G;
        public Msg M = null!;
        public SKRect R;
        public List<List<(Token T, float X)>> Lines = [];
        public SKRect[] Buttons = [];
        public float Spawn => G * Step;
        public float Close => G * Step + Life;
        public bool Top => G % 2 == 0;
    }

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var now = SceneClock.Now;
        _start ??= now;
        if (now < _start.Value || (now - _start.Value).TotalHours > 12) _start = now;   // clock jumped / long run
        float t = (float)(now - _start.Value).TotalSeconds + Preroll;

        using var semi = new SKFont(SemiFace, 58) { Edging = SKFontEdging.SubpixelAntialias };
        using var bold = new SKFont(BoldFace, 58) { Edging = SKFontEdging.SubpixelAntialias };
        using var titleFont = new SKFont(BoldFace, 48) { Edging = SKFontEdging.SubpixelAntialias };
        using var btnFont = new SKFont(BoldFace, 50) { Edging = SKFontEdging.SubpixelAntialias };
        var fonts = (semi, bold, titleFont, btnFont);

        // Every dialog still on screen (including ones finishing their close animation).
        int first = Math.Max(0, (int)MathF.Ceiling((t - Life - CloseAnim) / Step));
        int last = (int)MathF.Floor(t / Step);
        int alive = 0;
        for (int g = first; g <= last; g++) if (g * Step + Life > t) alive++;
        var dlgs = new List<Dlg>();
        for (int g = first; g <= last; g++) dlgs.Add(Layout(g, st, alive, fonts));

        DrawBackdrop(c);
        DrawHeader(c, alive);

        // Z-order: newest on top, except a dialog in its last second, which the pointer has raised to the front.
        float Key(Dlg d) => t >= d.Close - RaiseLead ? d.Close + 100 : d.Spawn;
        foreach (bool top in new[] { true, false })
        {
            var mine = dlgs.Where(d => d.Top == top).OrderBy(Key).ToList();
            var active = mine.LastOrDefault(d => t < d.Close);
            foreach (var d in mine) DrawDialog(c, d, t, d == active, fonts);
        }

        DrawTaskbar(c, t, alive, now);
        DrawPointer(c, t, st, alive, fonts);
    }

    // ---------------------------------------------------------------- content

    // Order the dialogs come in; the classics first so the scene opens strong.
    private static readonly int[] Sequence = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18];

    private static float S(float v, float lo, float hi) => float.IsNaN(v) ? 0.3f : Math.Clamp((v - lo) / (hi - lo), 0, 1);
    private static string C(float v) => $"{F0(v)} °C";

    private static Msg? Make(int kind, DashboardState st, int alive)
    {
        var s = st.Now;
        switch (kind)
        {
            case 0:
            {
                float load = float.IsNaN(s.GpuLoad) ? s.CpuLoad : s.GpuLoad;
                return new("Success", $"Task failed successfully. The GPU still did |{F0(load)}%| of it.",
                    ["OK"], S(load, 0, 100), Icon.Error);
            }
            case 1:
                if (float.IsNaN(s.CpuTemp)) return null;
                return new("Thermal Survey", $"Your CPU is at |{C(s.CpuTemp)}|. Would you like it to be?",
                    ["Yes", "Also yes"], S(s.CpuTemp, 40, 90), Icon.Question);
            case 2:
            {
                if (s.CoreLoads.Length == 0) return null;
                int i = 0;
                for (int k = 1; k < s.CoreLoads.Length; k++) if (s.CoreLoads[k] > s.CoreLoads[i]) i = k;
                float l = s.CoreLoads[i];
                return l >= 15
                    ? new("HR Department", $"Thread |{i}| is working too hard (|{F0(l)}%|). Tell it to stop?",
                        ["No"], S(l, 0, 100), Icon.Question)
                    : new("HR Department", $"All |{s.CoreLoads.Length}| threads are slacking off (busiest: |{F0(l)}%|). Fire them?",
                        ["Not yet"], 0.1f, Icon.Question);
            }
            case 3:
                if (float.IsNaN(s.RamUsedGb) || float.IsNaN(s.RamTotalGb)) return null;
                return new("Low Memory", $"Not enough RAM: only |{F1(s.RamTotalGb - s.RamUsedGb)} GB| free out of |{F1(s.RamTotalGb)} GB|.",
                    ["Download more", "OK"], S(s.RamUsedGb / s.RamTotalGb, 0.1f, 0.95f));
            case 4:
                if (float.IsNaN(s.PumpRpm)) return null;
                return new("Pump Control", $"Pump is spinning at |{F0(s.PumpRpm)} RPM|. Please spin it back.",
                    ["Rewind", "OK"], S(s.PumpRpm, 800, 4200));
            case 5:
                if (float.IsNaN(s.GpuTemp)) return null;
                return new("Error", $"Error: no error. The GPU is a perfectly normal |{C(s.GpuTemp)}|.",
                    ["Panic", "OK"], S(s.GpuTemp, 35, 85), Icon.Error);
            case 6:
                if (float.IsNaN(s.GpuPower)) return null;
                return new("Power Notice", $"Your GPU is drawing |{F0(s.GpuPower)} W|. The lights dimmed. Coincidence?",
                    ["Blame the CPU"], S(s.GpuPower, 0, 575));
            case 7:
                return new("Confirm", $"Close all |{alive}| open errors?", ["No", "Open more"], S(alive, 0, 12), Icon.Question);
            case 8:
                if (float.IsNaN(s.VramUsedMb) || float.IsNaN(s.VramTotalMb)) return null;
                return new("Video Memory", $"|{F1(s.VramUsedMb / 1024)} GB| of VRAM in use. The other |{F1((s.VramTotalMb - s.VramUsedMb) / 1024)} GB| feel left out.",
                    ["Include them"], S(s.VramUsedMb / s.VramTotalMb, 0, 1));
            case 9:
                if (float.IsNaN(s.CpuPower)) return null;
                return new("Energy Report", $"The CPU is drawing |{F0(s.CpuPower)} W| just to display this message.",
                    ["Worth it"], S(s.CpuPower, 0, 230));
            case 10:
            {
                if (s.GpuFans.Length == 0) return null;
                float rpm = s.GpuFans.Where(f => !float.IsNaN(f)).DefaultIfEmpty(float.NaN).Average();
                if (float.IsNaN(rpm)) return null;
                return rpm < 100
                    ? new("Labour Dispute", $"GPU fans are at |{F0(rpm)} RPM|. They are on strike.", ["Negotiate"], 0.12f)
                    : new("Labour Dispute", $"GPU fans are at |{F0(rpm)} RPM|. They would like a raise.", ["Deny"], S(rpm, 600, 3000));
            }
            case 11:
            {
                var hot = s.Drives.Where(d => !float.IsNaN(d.Temp)).OrderByDescending(d => d.Temp).FirstOrDefault();
                if (hot == null) return null;
                return new("Storage", $"Your SSD is |{C(hot.Temp)}|. It's not hot, it's thermally confident.",
                    ["Sure"], S(hot.Temp, 30, 72));
            }
            case 12:
                if (float.IsNaN(s.CpuClock)) return null;
                return new("Traffic Control", $"CPU clock is |{(s.CpuClock / 1000):0.00} GHz|. The speed limit is 5.0. Pull over?",
                    ["No", "Faster"], S(s.CpuClock, 3000, 5800), Icon.Question);
            case 13:
            {
                float rpm = s.RadiatorFans.Where(f => !float.IsNaN(f)).DefaultIfEmpty(float.NaN).Average();
                if (float.IsNaN(rpm)) return null;
                return new("Forecast", $"Radiator fans at |{F0(rpm)} RPM|. Your desk now has weather.",
                    ["OK"], S(rpm, 500, 2200));
            }
            case 14:
                if (float.IsNaN(s.DimmMax)) return null;
                return new("Nostalgia", $"Your RAM is |{C(s.DimmMax)}|. It remembers being cooler.",
                    ["Forget it"], S(s.DimmMax, 30, 60));
            case 15:
                if (float.IsNaN(s.CpuLoad)) return null;
                return new("Resource Plan", $"CPU at |{F0(s.CpuLoad)}%|. The other |{F0(100 - s.CpuLoad)}%| is reserved for error messages.",
                    ["Fair"], S(s.CpuLoad, 0, 100));
            case 16:
            {
                if (float.IsNaN(s.NetDown)) return null;
                var (n, u) = Rate(s.NetDown);
                return new("Network", $"Downloading at |{n} {u}|. Downloading what? Nobody knows.",
                    ["Keep going"], S(s.NetDown, 0, 1e8f));
            }
            case 17:
            {
                var game = st.Game;
                if (game != null && !float.IsNaN(game.Fps))
                    return new("Frame Police", $"Game running at |{F0(game.Fps)} FPS|. Your eyes have been notified.",
                        ["Blink"], S(144 - game.Fps, 0, 100));
                if (float.IsNaN(s.GpuLoad)) return null;
                return s.GpuLoad >= 60
                    ? new("Pep Talk", $"GPU at |{F0(s.GpuLoad)}%|. It says it's fine. It is not fine.", ["Believe it"], S(s.GpuLoad, 0, 100))
                    : new("Pep Talk", $"GPU at |{F0(s.GpuLoad)}%|. It's doing its best. Be nice.", ["Be nice"], S(s.GpuLoad, 0, 100));
            }
            case 18:
                if (float.IsNaN(s.GpuMemJunction)) return null;
                return new("Memory Lane", $"GPU memory is at |{C(s.GpuMemJunction)}|. Hot memories.",
                    ["Cherish"], S(s.GpuMemJunction, 45, 100));
        }
        return null;
    }

    private static Msg Fallback() =>
        new("Error", $"Error: no error. It is |{SceneClock.Now:HH:mm}| and nothing is wrong. Suspicious.", ["OK"], 0.2f, Icon.Error);

    // ---------------------------------------------------------------- layout

    private static uint Hash(int g)
    {
        uint x = (uint)g * 2654435761u + 0x9E3779B9u;
        x ^= x >> 15; x *= 2246822519u; x ^= x >> 13;
        return x;
    }

    private static Dlg Layout(int g, DashboardState st, int alive, (SKFont semi, SKFont bold, SKFont title, SKFont btn) f)
    {
        var d = new Dlg { G = g };
        d.M = Make(Sequence[g % Sequence.Length], st, alive) ?? Fallback();

        // Word-wrap the body; values stay whole, punctuation stays glued to the value before it.
        float maxW = DlgW - BodyX - 56, space = f.semi.MeasureText(" ");
        var line = new List<(Token, float)>();
        d.Lines.Add(line);
        float x = 0;
        foreach (var tok in Tokens(d.M.Body))
        {
            float w = (tok.Value ? f.bold : f.semi).MeasureText(tok.Text);
            float lead = tok.Space && line.Count > 0 ? space : 0;
            if (line.Count > 0 && tok.Space && x + lead + w > maxW)
            {
                line = [];
                d.Lines.Add(line);
                x = 0; lead = 0;
            }
            line.Add((tok, x + lead));
            x += lead + w;
        }

        float h = TitleH + Pad + 40 + d.Lines.Count * LineH + 30 + BtnH + 30;
        uint hs = Hash(g);
        int slot = g / 2 % Slots;
        float jx = (int)(hs & 63) - 32, jy = (int)((hs >> 6) & 31) - 16;
        float left, top;
        if (d.Top)
        {
            left = 80 + slot * 170 + jx;
            top = Math.Clamp(TopMin + slot * 118 + jy, TopMin, TopMax - h);
        }
        else
        {
            left = W - 80 - DlgW - slot * 170 + jx;
            top = Math.Clamp(BotMin + slot * 118 + jy, BotMin, BotMax - h);
        }
        d.R = SKRect.Create(left, top, DlgW, h);

        // Buttons right-aligned along the bottom, in reading order.
        var widths = d.M.Buttons.Select(b => Math.Max(220, f.btn.MeasureText(b) + 90)).ToArray();
        float bx = d.R.Right - 44 - widths.Sum() - 30 * (widths.Length - 1), by = d.R.Bottom - 30 - BtnH;
        d.Buttons = new SKRect[widths.Length];
        for (int i = 0; i < widths.Length; i++)
        {
            d.Buttons[i] = SKRect.Create(bx, by, widths[i], BtnH);
            bx += widths[i] + 30;
        }
        return d;
    }

    private static IEnumerable<Token> Tokens(string body)
    {
        var segs = body.Split('|');
        bool pendingSpace = false;
        for (int i = 0; i < segs.Length; i++)
        {
            string seg = segs[i];
            if (i % 2 == 1)
            {
                if (seg.Length > 0) yield return new(seg, true, pendingSpace);
                pendingSpace = false;
                continue;
            }
            var parts = seg.Split(' ');
            for (int p = 0; p < parts.Length; p++)
                if (parts[p].Length > 0) yield return new(parts[p], false, p > 0 || (i == 0 && p == 0));
            pendingSpace = seg.EndsWith(' ') || (i == 0 && seg.Length == 0);
        }
    }

    // ---------------------------------------------------------------- drawing

    private static SKColor SevColor(float sev) => Heat(sev, 0, 0.5f, 1);

    private static Icon IconFor(Msg m) => m.Icon ?? (m.Sev < 0.4f ? Icon.Info : m.Sev < 0.75f ? Icon.Warn : Icon.Error);

    private static float EaseOutBack(float x)
    {
        const float c1 = 1.70158f, c3 = c1 + 1;
        return 1 + c3 * MathF.Pow(x - 1, 3) + c1 * MathF.Pow(x - 1, 2);
    }

    private static void DrawDialog(SKCanvas c, Dlg d, float t, bool active, (SKFont semi, SKFont bold, SKFont title, SKFont btn) f)
    {
        float age = t - d.Spawn, rem = d.Close - t;
        if (rem < -CloseAnim) return;
        // Retro window zoom: outlines grow out of the centre on open and collapse into the clicked button on close.
        if (age < ZoomIn)
        {
            float k = age / ZoomIn;
            var from = SKRect.Create(d.R.MidX - 60, d.R.MidY - 30, 120, 60);
            DrawZoom(c, from, d.R, k * k * (3 - 2 * k));
            return;
        }
        if (rem < 0)
        {
            float k = Math.Clamp(-rem / CloseAnim, 0, 1);
            DrawZoom(c, d.R, d.Buttons[0], k * k * (3 - 2 * k));
            return;
        }
        float a = Math.Clamp((age - ZoomIn) / OpenAnim, 0, 1);
        float scale = 0.94f + 0.06f * EaseOutBack(a);
        bool pressed = rem >= 0 && rem < PressTime;
        var m = d.M;
        var sevCol = SevColor(m.Sev);
        var r = d.R;

        c.Save();
        // Urgent dialogs arrive with a shudder.
        if (m.Sev >= 0.75f && age < 0.6f) c.Translate(MathF.Sin(age * 70) * 14 * (1 - age / 0.6f), 0);
        c.Scale(scale, scale, r.MidX, r.MidY);

        using var p = new SKPaint { IsAntialias = true };
        // Hard retro drop shadow, then the frame: outer border, panel, bevel.
        p.Color = SKColors.Black.WithAlpha(230);
        c.DrawRect(SKRect.Create(r.Left + 20, r.Top + 20, r.Width, r.Height), p);
        p.Color = Panel;
        c.DrawRect(r, p);
        var edge = active ? Lerp(Gold, sevCol, 0.35f) : GoldDim;
        p.Style = SKPaintStyle.Stroke;
        p.StrokeWidth = 5;
        p.Color = edge;
        c.DrawRect(Inset(r, 2.5f), p);
        p.StrokeWidth = 4;
        var inner = Inset(r, 9);
        p.Color = Gold.WithAlpha((byte)(active ? 70 : 34));
        c.DrawLine(inner.Left, inner.Bottom, inner.Left, inner.Top, p);
        c.DrawLine(inner.Left, inner.Top, inner.Right, inner.Top, p);
        p.Color = SKColors.Black;
        c.DrawLine(inner.Right, inner.Top, inner.Right, inner.Bottom, p);
        c.DrawLine(inner.Left, inner.Bottom, inner.Right, inner.Bottom, p);
        p.Style = SKPaintStyle.Fill;

        // Title bar: the reading's colour, bright when this is the focused window.
        var bar = SKRect.Create(r.Left + Pad, r.Top + Pad, r.Width - 2 * Pad, TitleH);
        var barCol = active ? sevCol : Lerp(Bg, sevCol, 0.32f);
        p.Shader = SKShader.CreateLinearGradient(new SKPoint(bar.Left, 0), new SKPoint(bar.Right, 0),
            [barCol, Lerp(Bg, barCol, 0.45f)], SKShaderTileMode.Clamp);
        c.DrawRect(bar, p);
        p.Shader = null;
        var titleInk = active ? Bg : Text.WithAlpha(170);
        using (var tp = new SKPaint { Color = titleInk, IsAntialias = true })
            c.DrawText(m.Title, bar.Left + 24, bar.MidY + 17, SKTextAlign.Left, f.title, tp);
        // Window controls: minimise, maximise, close (none of which work).
        float cs = 54, cy = bar.MidY - cs / 2;
        for (int i = 0; i < 3; i++)
        {
            var box = SKRect.Create(bar.Right - 14 - (3 - i) * (cs + 10) + 10, cy, cs, cs);
            p.Color = Panel;
            c.DrawRect(box, p);
            p.Style = SKPaintStyle.Stroke;
            p.StrokeWidth = 4;
            p.Color = active ? Gold.WithAlpha(150) : GoldDim.WithAlpha(150);
            c.DrawRect(Inset(box, 2), p);
            p.Color = active ? Text : Dim;
            p.StrokeWidth = 5;
            p.StrokeCap = SKStrokeCap.Round;
            var g = Inset(box, 16);
            if (i == 0) c.DrawLine(g.Left, g.Bottom, g.Right, g.Bottom, p);
            else if (i == 1) c.DrawRect(g, p);
            else { c.DrawLine(g.Left, g.Top, g.Right, g.Bottom, p); c.DrawLine(g.Right, g.Top, g.Left, g.Bottom, p); }
            p.StrokeCap = SKStrokeCap.Butt;
            p.Style = SKPaintStyle.Fill;
        }

        // Icon and message.
        float bodyTop = bar.Bottom + 40;
        DrawIcon(c, IconFor(m), new SKPoint(r.Left + 100, bodyTop + 58), 58, sevCol, active);
        using (var tp = new SKPaint { IsAntialias = true })
        {
            float y = bodyTop + 50;
            foreach (var ln in d.Lines)
            {
                foreach (var (tok, x) in ln)
                {
                    tp.Color = tok.Value ? (active ? Lerp(sevCol, Text, 0.15f) : sevCol) : (active ? Text : Text.WithAlpha(190));
                    c.DrawText(tok.Text, r.Left + BodyX + x, y, SKTextAlign.Left, tok.Value ? f.bold : f.semi, tp);
                }
                y += LineH;
            }
        }

        // Buttons; the first is the default (focus ring) and is the one that gets clicked.
        for (int i = 0; i < d.Buttons.Length; i++)
        {
            var b = d.Buttons[i];
            bool down = pressed && i == 0;
            if (down) b.Offset(4, 4);
            p.Color = down ? Gold : ButtonFill;
            c.DrawRect(b, p);
            p.Style = SKPaintStyle.Stroke;
            p.StrokeWidth = 4;
            p.Color = down ? Gold : active ? Gold.WithAlpha(200) : GoldDim;
            c.DrawRect(Inset(b, 2), p);
            if (!down)
            {
                p.Color = SKColors.Black;
                c.DrawLine(b.Left + 4, b.Bottom - 4, b.Right - 4, b.Bottom - 4, p);
                c.DrawLine(b.Right - 4, b.Top + 4, b.Right - 4, b.Bottom - 4, p);
            }
            if (i == 0)
            {
                p.Color = (down ? Bg : Gold).WithAlpha(active ? (byte)170 : (byte)80);
                p.PathEffect = SKPathEffect.CreateDash([10, 8], 0);
                c.DrawRect(Inset(b, 14), p);
                p.PathEffect = null;
            }
            p.Style = SKPaintStyle.Fill;
            using var tp = new SKPaint { Color = down ? Bg : active ? Text : Dim, IsAntialias = true };
            c.DrawText(m.Buttons[i], b.MidX, b.MidY + 18, SKTextAlign.Center, f.btn, tp);
        }

        c.Restore();
    }

    /// <summary>Three trailing outlines moving from <paramref name="a"/> to <paramref name="b"/> at progress <paramref name="k"/>.</summary>
    private static void DrawZoom(SKCanvas c, SKRect a, SKRect b, float k)
    {
        using var p = new SKPaint { IsStroke = true, StrokeWidth = 5, IsAntialias = true };
        for (int i = 0; i < 3; i++)
        {
            float u = Math.Clamp(k - i * 0.18f, 0, 1);
            p.Color = Gold.WithAlpha((byte)(220 - i * 70));
            c.DrawRect(new SKRect(a.Left + (b.Left - a.Left) * u, a.Top + (b.Top - a.Top) * u,
                a.Right + (b.Right - a.Right) * u, a.Bottom + (b.Bottom - a.Bottom) * u), p);
        }
    }

    private static SKRect Inset(SKRect r, float by) => new(r.Left + by, r.Top + by, r.Right - by, r.Bottom - by);

    private static void DrawIcon(SKCanvas c, Icon icon, SKPoint o, float rad, SKColor col, bool active)
    {
        if (!active) col = Lerp(Bg, col, 0.6f);
        using var p = new SKPaint { Color = col, IsAntialias = true };
        using var ink = new SKPaint { Color = Bg, IsAntialias = true, StrokeWidth = 13, StrokeCap = SKStrokeCap.Round, IsStroke = true };
        switch (icon)
        {
            case Icon.Warn:
            {
                var b = new SKPathBuilder();
                b.MoveTo(o.X, o.Y - rad * 1.05f);
                b.LineTo(o.X + rad * 1.1f, o.Y + rad * 0.85f);
                b.LineTo(o.X - rad * 1.1f, o.Y + rad * 0.85f);
                b.Close();
                using var path = b.Detach();
                p.StrokeJoin = SKStrokeJoin.Round;
                p.Style = SKPaintStyle.StrokeAndFill;
                p.StrokeWidth = 12;
                c.DrawPath(path, p);
                c.DrawLine(o.X, o.Y - rad * 0.45f, o.X, o.Y + rad * 0.22f, ink);
                ink.Style = SKPaintStyle.Fill;
                c.DrawCircle(o.X, o.Y + rad * 0.58f, 8, ink);
                break;
            }
            case Icon.Error:
                c.DrawCircle(o, rad, p);
                float k = rad * 0.38f;
                c.DrawLine(o.X - k, o.Y - k, o.X + k, o.Y + k, ink);
                c.DrawLine(o.X + k, o.Y - k, o.X - k, o.Y + k, ink);
                break;
            case Icon.Info:
                c.DrawCircle(o, rad, p);
                c.DrawLine(o.X, o.Y - rad * 0.08f, o.X, o.Y + rad * 0.5f, ink);
                ink.Style = SKPaintStyle.Fill;
                c.DrawCircle(o.X, o.Y - rad * 0.45f, 9, ink);
                break;
            case Icon.Question:
            {
                c.DrawCircle(o, rad, p);
                using var font = new SKFont(BoldFace, rad * 1.5f);
                ink.Style = SKPaintStyle.Fill;
                c.DrawText("?", o.X, o.Y + rad * 0.52f, SKTextAlign.Center, font, ink);
                break;
            }
        }
    }

    private static SKPoint[] BuildDots()
    {
        var pts = new List<SKPoint>();
        for (float y = 40; y < 2 * H; y += 72)
            for (float x = 40; x < W; x += 72)
                if (y < H - 10 || y > H + 10) pts.Add(new SKPoint(x, y));
        return [.. pts];
    }

    private static void DrawBackdrop(SKCanvas c)
    {
        using var p = new SKPaint { Color = Gold.WithAlpha(16), StrokeWidth = 6, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        c.DrawPoints(SKPointMode.Points, DotGrid, p);
    }

    private static void DrawHeader(SKCanvas c, int alive)
    {
        using var p = new SKPaint { Color = Bg.WithAlpha(235) };
        c.DrawRect(0, 0, W, 128, p);
        Label(c, "TASK FAILED SUCCESSFULLY", 64, 92, 70, Gold, bold: true);
        Label(c, $"{alive} ERRORS  ·  0 PROBLEMS", W - 64, 90, 52, Dim, SKTextAlign.Right, bold: true);
        p.Color = GoldDim;
        c.DrawRect(64, 120, W - 128, 4, p);
    }

    private static void DrawTaskbar(SKCanvas c, float t, int alive, DateTime now)
    {
        using var p = new SKPaint { IsAntialias = true };
        p.Color = new SKColor(0x0B, 0x0A, 0x0F);
        c.DrawRect(0, TaskTop, W, 2 * H - TaskTop, p);
        p.Color = GoldDim;
        c.DrawRect(0, TaskTop, W, 4, p);

        // A panic button that doesn't do anything.
        var panic = new SKRect(40, TaskTop + 22, 300, 2 * H - 20);
        p.Color = ButtonFill;
        c.DrawRect(panic, p);
        p.Style = SKPaintStyle.Stroke;
        p.StrokeWidth = 4;
        p.Color = Hot.WithAlpha(200);
        c.DrawRect(Inset(panic, 2), p);
        p.Style = SKPaintStyle.Fill;
        Label(c, "PANIC", panic.MidX, panic.MidY + 18, 52, Hot, SKTextAlign.Center, bold: true);

        // OK counter: every click the pointer has made this session.
        int clicks = Math.Max(0, (int)MathF.Floor((t - Life) / Step) + 1);
        float x = 350;
        x += Label(c, "OK ×", x, 2 * H - 38, 52, Dim, bold: true) + 12;
        Label(c, clicks.ToString("N0"), x, 2 * H - 38, 72, Gold, bold: true);

        // Progress bar that is always almost done: climbs to 99%, sits there, then quietly goes backwards.
        const float Cycle = 26;
        float u = t % Cycle / Cycle, frac;
        string what;
        if (u < 0.5f) { frac = 0.99f * (1 - MathF.Pow(1 - u / 0.5f, 2.2f)); what = $"Fixing {alive} problems…"; }
        else if (u < 0.82f) { frac = 0.99f; what = "Almost there…"; }
        else { frac = 0.99f - 0.85f * Math.Clamp((u - 0.82f) / 0.18f, 0, 1); what = "Un-fixing problems…"; }
        float bl = 760, br = 1880, bt = 2 * H - 64, bb = 2 * H - 26;
        Label(c, what, bl, bt - 12, 46, Text.WithAlpha(210), bold: true);
        Label(c, $"{MathF.Floor(frac * 100):0}%", br, bt - 12, 46, Gold, SKTextAlign.Right, bold: true);
        p.Style = SKPaintStyle.Stroke;
        p.StrokeWidth = 4;
        p.Color = GoldDim;
        c.DrawRect(bl, bt, br - bl, bb - bt, p);
        p.Style = SKPaintStyle.Fill;
        p.Color = Gold;
        float inner = br - bl - 16, seg = 30, gap = 8;
        int n = (int)(inner * frac / (seg + gap));
        for (int i = 0; i < n; i++) c.DrawRect(bl + 8 + i * (seg + gap), bt + 8, seg, bb - bt - 16, p);

        Label(c, now.ToString("HH:mm"), W - 48, 2 * H - 34, 72, Text, SKTextAlign.Right, bold: true);
    }

    /// <summary>The pointer flies from one dialog's default button to the next and clicks it closed.</summary>
    private static void DrawPointer(SKCanvas c, float t, DashboardState st, int alive, (SKFont semi, SKFont bold, SKFont title, SKFont btn) f)
    {
        int next = Math.Max(1, (int)MathF.Ceiling((t - Life) / Step));
        var to = Layout(next, st, alive, f);
        var from = Layout(next - 1, st, alive, f);
        static SKPoint Aim(Dlg d) => new(d.Buttons[0].Left + d.Buttons[0].Width * 0.55f, d.Buttons[0].MidY + 6);
        float leave = from.Close + 0.06f, arrive = to.Close - RaiseLead + 0.45f;
        float u = Math.Clamp((t - leave) / (arrive - leave), 0, 1);
        u = u * u * (3 - 2 * u);
        SKPoint a = Aim(from), b = Aim(to);
        // A slight arc so it reads as a hand moving, not a slide.
        float lift = MathF.Sin(u * MathF.PI) * 120;
        var pos = new SKPoint(a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u - lift);
        // Keep the pointer out of the gap between the screens.
        if (pos.Y > H - 40 && pos.Y < H + 40) pos.Y = pos.Y < H ? H - 40 : H + 40;

        float rem = to.Close - t;
        bool pressing = rem >= 0 && rem < PressTime;
        if (pressing)
        {
            float k = 1 - rem / PressTime;
            using var ring = new SKPaint { Color = Gold.WithAlpha((byte)(200 * (1 - k))), IsStroke = true, StrokeWidth = 6, IsAntialias = true };
            c.DrawCircle(pos, 30 + 70 * k, ring);
        }

        var pb = new SKPathBuilder();
        SKPoint[] arrow = [new(0, 0), new(0, 66), new(16, 52), new(29, 80), new(42, 74), new(29, 47), new(50, 47)];
        float sc = pressing ? 1.15f : 1.3f;
        pb.MoveTo(pos.X + arrow[0].X * sc, pos.Y + arrow[0].Y * sc);
        for (int i = 1; i < arrow.Length; i++) pb.LineTo(pos.X + arrow[i].X * sc, pos.Y + arrow[i].Y * sc);
        pb.Close();
        using var path = pb.Detach();
        using var fill = new SKPaint { Color = Text, IsAntialias = true };
        using var outline = new SKPaint { Color = Bg, IsStroke = true, StrokeWidth = 6, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true };
        c.DrawPath(path, outline);
        c.DrawPath(path, fill);
        outline.Color = GoldDim;
        outline.StrokeWidth = 4;
        c.DrawPath(path, outline);
    }

    private static SKTypeface Face(string file)
    {
        using var stream = typeof(Gfx).Assembly.GetManifestResourceStream("Fonts." + file);
        return stream == null ? SKTypeface.Default : SKTypeface.FromStream(stream) ?? SKTypeface.Default;
    }
}
