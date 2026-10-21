using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// "Download more RAM": a lovingly fake retro download dialog in Edition 20 gold. The top screen downloads
/// more RAM from the cloud (RAM sticks fly into slot 5 of 4); its pace follows how full the real memory is and
/// the real download rate, and the time remaining is computed from that rate (an idle network means a very long
/// wait). The bottom screen has the real usage, a setup log and a Cancel button that dodges the cursor. Past
/// 75 % in use a modal asks whether to download more, offering YES and ALSO YES. AIO only.
/// </summary>
public sealed class MemeDownloadRamScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    public string Id => "meme-ram";
    public string Name => "Download More RAM";
    public string Description => "A retro download dialog fetching more RAM from the cloud, urgently paced by the real memory use and network speed. Past 75 % it asks the important question.";
    public SceneTargets Targets => SceneTargets.Aio;
    public int Order => 92;

    // ---------------------------------------------------------------- state (AIO only, so one copy)

    private readonly AnimClock _clock = new();
    private float _progress;          // fake download, 0..1
    private float _stallUntil = -1;   // the classic stall at 99 %
    private float _doneUntil = -1;    // "installed" celebration
    private int _attempt = 1;
    private int _logStep = 4;
    private float _nextLogAt;
    private float _cx = 700, _cy = 900; // cursor, bottom-screen coordinates
    private int _cancelSlot;
    private float _dodgedAt = -10, _restUntil;
    private bool _modal;
    private float _modalSince = -10;
    private float _flyPhase;

    private static readonly string[] Steps =
    [
        "Resolving the cloud",
        "Installing DIMM.exe",
        "Unzipping RAM.zip (mostly zeros)",
        "Defragmenting the RAM",
        "Warming up the electrons",
        "Bribing the motherboard",
        "Allocating RAM for the RAM",
        "Verifying RAM is not a hoax",
        "Converting MB/s into GB",
        "Asking the browser to share",
        "Polishing the gold contacts",
        "Teaching slot 5 to exist",
    ];

    private static readonly string[] PanicSteps =
    [
        "Panic-downloading",
        "Requesting emergency gigabytes",
        "Telling the browser to calm down",
        "Closing nothing, on principle",
        "Downloading RAM to store the RAM",
    ];

    private static readonly float[] CancelX = [1880, 1440, 1700];

    private static readonly SKColor Panel = new(0x0E, 0x0D, 0x12);
    private static readonly SKColor BevelHi = new(0x5A, 0x4A, 0x24);
    private static readonly SKColor BevelLo = new(0x02, 0x02, 0x03);

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        _clock.Tick();
        float t = _clock.Time, dt = _clock.Dt;
        var s = st.Now;

        float used = s.RamUsedGb, total = s.RamTotalGb;
        bool haveRam = !float.IsNaN(used) && !float.IsNaN(total) && total > 0;
        float frac = haveRam ? Math.Clamp(used / total, 0, 1) : 0;
        float fracE = st.Ease("memeram.frac", frac);
        float urgency = Math.Clamp((frac - 0.3f) / 0.6f, 0, 1);
        float net = s.NetDown;
        float netNorm = float.IsNaN(net) ? 0 : Math.Clamp(MathF.Log10(MathF.Max(net, 1) / 1e3f) / 5f, 0, 1);

        // Modal with a little hysteresis so it does not flicker at the threshold.
        bool wantModal = haveRam && (_modal ? frac >= 0.72f : frac >= 0.75f);
        if (wantModal && !_modal) _modalSince = t;
        _modal = wantModal;

        Advance(t, dt, urgency, netNorm);

        Background(c, W, H * 2);
        DrawTop(c, t, s, total, urgency, net);
        c.Save();
        c.Translate(0, H);
        DrawBottom(c, t, dt, used, total, haveRam, frac, fracE, urgency);
        c.Restore();
    }

    // ---------------------------------------------------------------- the fake download

    private void Advance(float t, float dt, float urgency, float netNorm)
    {
        _flyPhase += dt * (0.35f + 1.1f * urgency + 0.5f * netNorm);
        if (_doneUntil > 0)
        {
            if (t < _doneUntil) return;
            _doneUntil = -1;
            _progress = 0;
            _attempt++;
        }
        if (_stallUntil > 0)
        {
            if (t < _stallUntil) return;
            _stallUntil = -1;
            _progress = 1;
            _doneUntil = t + 4.5f;
            return;
        }
        _progress += dt * (0.012f + 0.05f * urgency + 0.03f * netNorm);
        if (_progress >= 0.99f)
        {
            _progress = 0.99f;
            _stallUntil = t + 3.5f;
        }

        if (t >= _nextLogAt)
        {
            _logStep++;
            _nextLogAt = t + (2.6f - 1.6f * urgency);
        }
    }

    private bool Done => _doneUntil > 0;

    private string StepText(int i, float urgency)
    {
        if (urgency > 0.6f && i % 2 == 1) return PanicSteps[(i / 2) % PanicSteps.Length];
        return Steps[i % Steps.Length];
    }

    // ---------------------------------------------------------------- top screen: the download

    private void DrawTop(SKCanvas c, float t, Snapshot s, float total, float urgency, float net)
    {
        var win = new SKRect(60, 40, W - 60, 1030);
        bool urgent = _modal;
        SKColor titleCol = urgent ? Lerp(new SKColor(0x5A, 0x12, 0x10), Hot, 0.35f + 0.35f * Pulse(t, 1.6f)) : GoldDim;
        Window(c, win, urgent ? "Downloading more RAM  —  URGENT" : "Downloading more RAM", titleCol);

        // Cloud -> flying sticks -> slot 5 of 4.
        var from = new SKPoint(560, 330);
        var to = new SKPoint(1720, 300);
        var ctrl = new SKPoint(1140, 150);
        Cloud(c, new SKPoint(400, 360), t);
        int sticks = 3 + (int)MathF.Round(3 * urgency);
        if (!Done)
            for (int i = 0; i < sticks; i++)
            {
                float u = (_flyPhase + i / (float)sticks) % 1f;
                float a = 1 - u;
                var p = new SKPoint(a * a * from.X + 2 * a * u * ctrl.X + u * u * to.X, a * a * from.Y + 2 * a * u * ctrl.Y + u * u * to.Y);
                float fade = Math.Clamp(MathF.Min(u, 1 - u) * 6, 0, 1);
                MiniStick(c, p, 0.75f + 0.35f * MathF.Sin(u * MathF.PI), (u - 0.5f) * 30, (byte)(255 * fade));
            }
        Slot(c, new SKRect(1480, 270, 2080, 470), _progress, t);
        Label(c, "SLOT 5 (of 4)", 1780, 545, 46, Dim, SKTextAlign.Center, bold: true);
        Label(c, "THE CLOUD", 400, 545, 46, Dim, SKTextAlign.Center, bold: true);

        // Headline + percent.
        string head;
        SKColor headCol = Text;
        if (Done) { head = "RAM installed successfully!"; headCol = Gold; }
        else if (_stallUntil > 0) head = "Almost there" + Dots(t);
        else head = (urgency > 0.6f ? "Urgently downloading more RAM" : "Downloading more RAM") + Dots(t);
        Label(c, head, 130, 645, 76, headCol, bold: true);
        Label(c, $"{MathF.Floor(_progress * 100):0}%", W - 130, 645, 76, Gold, SKTextAlign.Right, bold: true);

        string totalTxt = float.IsNaN(total) ? "128" : $"{MathF.Round(total):0}";
        string sub = Done
            ? $"You now have {totalTxt} GB. Same as before. Retrying" + Dots(t)
            : $"RAM_{totalTxt}GB_DDR5_totally_legit.zip   from the cloud";
        Label(c, sub, 130, 715, 48, Dim);

        ProgressBar(c, new SKRect(130, 750, W - 130, 850), _progress, t, _stallUntil > 0);

        // Time remaining (from the real network rate) and the transfer rate itself.
        float remainingGb = (1 - _progress) * (float.IsNaN(total) ? 128 : total);
        string eta = Done ? "0 s (nothing happened)" : _stallUntil > 0 ? "1 s (for a while)" : Eta(net, remainingGb);
        float lw = Label(c, "Time remaining:", 130, 935, 56, Dim);
        Label(c, eta, 130 + lw + 20, 935, 56, Text, bold: true);
        var (rv, ru) = Rate(net);
        float rw = Label(c, $"{rv} {ru}", W - 130, 935, 56, Text, SKTextAlign.Right, bold: true);
        Label(c, "Transfer rate:", W - 130 - rw - 20, 935, 56, Dim, SKTextAlign.Right);

        float got = _progress * (float.IsNaN(total) ? 128 : total);
        Label(c, $"{got:0.0} GB of new RAM received  ·  0.0 GB detected", 130, 1000, 46, Dim);
        Label(c, $"Attempt #{_attempt}", W - 130, 1000, 46, GoldDim, SKTextAlign.Right, bold: true);
    }

    private static string Eta(float bps, float gb)
    {
        if (float.IsNaN(bps)) return "ask the cloud";
        if (bps < 5e3f) return "4 million years";
        double secs = gb * 1e9 / bps;
        if (secs >= 3.156e7 * 2) return $"{secs / 3.156e7:0} years";
        if (secs >= 86400 * 2) return $"{secs / 86400:0} days";
        if (secs >= 3600) return $"{(int)(secs / 3600)} h {(int)(secs % 3600 / 60)} min";
        if (secs >= 60) return $"{(int)(secs / 60)} min {(int)(secs % 60)} s";
        return $"{secs:0} s";
    }

    // ---------------------------------------------------------------- bottom screen: real numbers

    private void DrawBottom(SKCanvas c, float t, float dt, float used, float total, bool haveRam, float frac,
        float fracE, float urgency)
    {
        var win = new SKRect(60, 50, W - 60, 1040);
        Window(c, win, "Memory Properties", GoldDim);

        // Left: the real numbers.
        Label(c, "RAM IN USE (REAL)", 130, 255, 50, Gold, bold: true);
        Value(c, haveRam ? used.ToString("0.0") : "--", "GB", 130, 455, 200, UseColor(frac));
        Label(c, haveRam ? $"of {total:0.0} GB installed" : "of -- GB installed", 130, 530, 56, Dim);
        SunkenBar(c, new SKRect(130, 575, 1060, 645), fracE, UseColor(frac));
        Label(c, haveRam ? $"{frac * 100:0}% used" : "--% used", 130, 715, 56, Text, bold: true);
        string mood = !haveRam ? "Unknown" : frac < 0.4f ? "Relaxed" : frac < 0.6f ? "Peckish" : frac < 0.75f ? "Concerned" : frac < 0.9f ? "Needs more" : "PANIC";
        Label(c, $"Mood: {mood}", 1060, 715, 56, frac >= 0.75f ? Hot : Gold, SKTextAlign.Right, bold: true);

        // Right: setup log.
        var log = new SKRect(1140, 200, W - 130, 740);
        Sunken(c, log);
        Label(c, "Setup log", log.Left + 30, log.Top + 70, 50, Gold, bold: true);
        for (int k = 0; k < 5; k++)
        {
            int i = _logStep - 4 + k;
            if (i < 0) continue;
            float y = log.Top + 150 + k * 78;
            bool current = k == 4;
            string msg = StepText(i, urgency) + (current ? Dots(t) : "");
            Label(c, current ? ">" : "OK", log.Left + 30, y, 46, current ? Text : GoldDim, bold: true);
            Label(c, msg, log.Left + 120, y, 46, current ? Text : Dim);
        }

        // Buttons: Details, and a Cancel that does not want to be clicked.
        var details = new SKRect(130, 830, 520, 950);
        Button(c, details, "Details >>", false, false);
        Label(c, "Tip: closing apps works too.", 570, 905, 46, Dim);

        float cxCancel = CancelX[_cancelSlot];
        var cancel = new SKRect(cxCancel - 190, 830, cxCancel + 190, 950);
        if (!_modal) Button(c, cancel, "Cancel", false, false);
        if (!_modal && t - _dodgedAt < 1.4f)
        {
            byte a = (byte)(255 * Math.Clamp((1.4f - (t - _dodgedAt)) * 2, 0, 1));
            Label(c, "nope", cxCancel, 805, 50, Gold.WithAlpha(a), SKTextAlign.Center, bold: true);
        }

        // The modal.
        SKRect yes = default;
        if (_modal)
        {
            float pop = Math.Clamp((t - _modalSince) / 0.35f, 0, 1);
            float ease = 1 - (1 - pop) * (1 - pop) * (1 - pop);
            using (var shade = new SKPaint { Color = Bg.WithAlpha((byte)(120 * ease)) })
                c.DrawRect(win, shade);
            var m = new SKRect(800, 170, W - 100, 960);
            c.Save();
            float sc = 0.85f + 0.15f * ease;
            c.Translate(m.MidX, m.MidY);
            c.Scale(sc);
            c.Translate(-m.MidX, -m.MidY);
            Window(c, m, "Low on RAM", Lerp(new SKColor(0x5A, 0x12, 0x10), Hot, 0.3f + 0.3f * Pulse(t, 1.2f)));
            Warning(c, new SKPoint(m.Left + 160, m.Top + 340), t);
            Label(c, $"Your PC is using {F0(used)} GB of RAM.", m.Left + 300, m.Top + 250, 66, Text, bold: true);
            Label(c, $"That is {frac * 100:0}% of {total:0} GB.", m.Left + 300, m.Top + 330, 52, Dim);
            Label(c, "Download more?", m.Left + 300, m.Top + 440, 72, Gold, bold: true);
            yes = new SKRect(m.Left + 300, m.Top + 560, m.Left + 620, m.Top + 680);
            var also = new SKRect(m.Left + 670, m.Top + 560, m.Left + 1090, m.Top + 680);
            bool hoverYes = Dist(_cx, _cy, yes.MidX, yes.MidY) < 80;
            bool press = hoverYes && t % 1.5f < 0.25f;
            Button(c, yes, "YES", press, true);
            Button(c, also, "ALSO YES", false, true);
            c.Restore();
        }

        // Cursor: chases Cancel (which dodges), or goes straight for YES.
        float tx, ty;
        if (_modal) { tx = yes.MidX + 20; ty = yes.MidY + 10; }
        else { tx = cxCancel; ty = 890; }
        if (t >= _restUntil)
        {
            float k = Math.Clamp(dt * 3.2f, 0, 1);
            _cx += (tx - _cx) * k;
            _cy += (ty - _cy) * k;
        }
        if (!_modal && Dist(_cx, _cy, tx, ty) < 170)
        {
            _cancelSlot = (_cancelSlot + 1) % CancelX.Length;
            _dodgedAt = t;
            _restUntil = t + 0.7f;
        }
        Cursor(c, _cx, _cy);
    }

    // ---------------------------------------------------------------- retro chrome

    private static void Window(SKCanvas c, SKRect r, string title, SKColor titleCol)
    {
        using var p = new SKPaint { IsAntialias = true };
        p.Color = Panel;
        c.DrawRect(r, p);
        Bevel(c, r, BevelHi, BevelLo, 6);
        var bar = new SKRect(r.Left + 12, r.Top + 12, r.Right - 12, r.Top + 112);
        p.Shader = SKShader.CreateLinearGradient(new SKPoint(bar.Left, 0), new SKPoint(bar.Right, 0),
            [titleCol, titleCol.WithAlpha(60)], SKShaderTileMode.Clamp);
        c.DrawRect(bar, p);
        p.Shader = null;
        Label(c, title, bar.Left + 30, bar.MidY + 20, 56, Text, bold: true);

        // Caption buttons: minimise, maximise, close.
        float bw = 76, gap = 12, top = bar.Top + 12;
        for (int i = 0; i < 3; i++)
        {
            float right = bar.Right - 12 - i * (bw + gap);
            var b = new SKRect(right - bw, top, right, top + bw);
            p.Color = Panel;
            c.DrawRect(b, p);
            Bevel(c, b, BevelHi, BevelLo, 4);
            using var g = new SKPaint { Color = Gold, IsStroke = true, StrokeWidth = 6, IsAntialias = true };
            float x0 = b.Left + 22, x1 = b.Right - 22, y0 = b.Top + 22, y1 = b.Bottom - 22;
            if (i == 0) { c.DrawLine(x0, y0, x1, y1, g); c.DrawLine(x1, y0, x0, y1, g); } // close (rightmost)
            else if (i == 1) c.DrawRect(new SKRect(x0, y0, x1, y1), g);
            else c.DrawLine(x0, y1, x1, y1, g);
        }
    }

    private static void Bevel(SKCanvas c, SKRect r, SKColor hi, SKColor lo, float w)
    {
        using var p = new SKPaint { StrokeWidth = w, IsStroke = true };
        float h = w / 2;
        p.Color = hi;
        c.DrawLine(r.Left + h, r.Bottom, r.Left + h, r.Top + h, p);
        c.DrawLine(r.Left, r.Top + h, r.Right, r.Top + h, p);
        p.Color = lo;
        c.DrawLine(r.Right - h, r.Top, r.Right - h, r.Bottom - h, p);
        c.DrawLine(r.Right, r.Bottom - h, r.Left, r.Bottom - h, p);
    }

    private static void Sunken(SKCanvas c, SKRect r)
    {
        using var p = new SKPaint { Color = new SKColor(0x05, 0x05, 0x07) };
        c.DrawRect(r, p);
        Bevel(c, r, BevelLo, BevelHi, 5);
    }

    private static void Button(SKCanvas c, SKRect r, string text, bool pressed, bool accent)
    {
        using var p = new SKPaint { Color = pressed ? new SKColor(0x1C, 0x18, 0x0E) : new SKColor(0x16, 0x14, 0x1A) };
        c.DrawRect(r, p);
        if (pressed) Bevel(c, r, BevelLo, BevelHi, 6); else Bevel(c, r, BevelHi, BevelLo, 6);
        if (accent)
        {
            using var f = new SKPaint { Color = Gold, IsStroke = true, StrokeWidth = 4 };
            var fr = r; fr.Inflate(-14, -14);
            f.PathEffect = SKPathEffect.CreateDash([8, 8], 0);
            c.DrawRect(fr, f);
        }
        float o = pressed ? 4 : 0;
        Label(c, text, r.MidX + o, r.MidY + 20 + o, 54, accent ? Gold : Text, SKTextAlign.Center, bold: true);
    }

    private static void SunkenBar(SKCanvas c, SKRect r, float frac, SKColor col)
    {
        Sunken(c, r);
        var inner = r; inner.Inflate(-10, -10);
        using var p = new SKPaint { Color = col };
        c.DrawRect(new SKRect(inner.Left, inner.Top, inner.Left + inner.Width * Math.Clamp(frac, 0, 1), inner.Bottom), p);
    }

    /// <summary>Classic segmented progress bar, with a soft shimmer and a nervous blink while stalled.</summary>
    private static void ProgressBar(SKCanvas c, SKRect r, float frac, float t, bool stalled)
    {
        Sunken(c, r);
        var inner = r; inner.Inflate(-14, -14);
        const int n = 30;
        float gap = 10, bw = (inner.Width - gap * (n - 1)) / n;
        float filled = frac * n;
        using var p = new SKPaint { IsAntialias = true };
        float shimmer = (t * 0.6f) % 1.4f - 0.2f;
        for (int i = 0; i < n; i++)
        {
            float x = inner.Left + i * (bw + gap);
            float f = Math.Clamp(filled - i, 0, 1);
            if (f <= 0) break;
            float pos = (i + 0.5f) / n;
            float glow = MathF.Max(0, 1 - MathF.Abs(pos - shimmer) * 8);
            var col = Lerp(Gold, Text, glow * 0.45f);
            if (stalled && i == n - 1 || stalled && i >= (int)filled - 1) col = Lerp(GoldDim, Gold, Pulse(t, 0.7f));
            p.Color = col;
            c.DrawRect(new SKRect(x, inner.Top, x + bw * f, inner.Bottom), p);
        }
    }

    // ---------------------------------------------------------------- art

    private static void Cloud(SKCanvas c, SKPoint ctr, float t)
    {
        float bob = 8 * MathF.Sin(t * 1.3f);
        using var fill = new SKPaint { Color = new SKColor(0x15, 0x13, 0x18), IsAntialias = true };
        using var edge = new SKPaint { Color = Gold, IsAntialias = true, IsStroke = true, StrokeWidth = 7 };
        (float dx, float dy, float r)[] puffs = [(-110, 30, 70), (-40, -30, 95), (60, -10, 85), (130, 35, 62), (10, 30, 70)];
        foreach (var (dx, dy, r) in puffs) c.DrawCircle(ctr.X + dx, ctr.Y + dy + bob, r + 4, edge);
        foreach (var (dx, dy, r) in puffs) c.DrawCircle(ctr.X + dx, ctr.Y + dy + bob, r, fill);
        // Flat base.
        c.DrawRect(new SKRect(ctr.X - 120, ctr.Y + 40 + bob, ctr.X + 140, ctr.Y + 104 + bob), fill);
        c.DrawLine(ctr.X - 110, ctr.Y + 104 + bob, ctr.X + 130, ctr.Y + 104 + bob, edge);
        Label(c, "RAM", ctr.X + 10, ctr.Y + 50 + bob, 70, GoldDim, SKTextAlign.Center, bold: true);
    }

    /// <summary>A little DIMM in flight.</summary>
    private static void MiniStick(SKCanvas c, SKPoint p, float scale, float angle, byte alpha)
    {
        c.Save();
        c.Translate(p.X, p.Y);
        c.RotateDegrees(angle);
        c.Scale(scale);
        using var paint = new SKPaint { IsAntialias = true };
        paint.Color = new SKColor(0x12, 0x30, 0x1E).WithAlpha(alpha);
        var body = new SKRect(-110, -34, 110, 26);
        c.DrawRoundRect(body, 6, 6, paint);
        paint.Color = Gold.WithAlpha(alpha);
        for (int i = 0; i < 4; i++) c.DrawRect(new SKRect(-96 + i * 50, -24, -60 + i * 50, 8), paint);
        for (int i = 0; i < 12; i++) c.DrawRect(new SKRect(-104 + i * 17.5f, 26, -94 + i * 17.5f, 40), paint);
        c.Restore();
    }

    /// <summary>Slot 5: a full-size DIMM whose chips light up as the download progresses.</summary>
    private static void Slot(SKCanvas c, SKRect r, float progress, float t)
    {
        using var p = new SKPaint { IsAntialias = true };
        // Slot rails.
        p.Color = new SKColor(0x1A, 0x18, 0x20);
        c.DrawRect(new SKRect(r.Left - 30, r.Bottom - 20, r.Right + 30, r.Bottom + 30), p);
        p.Color = Gold.WithAlpha(110);
        c.DrawRect(new SKRect(r.Left - 30, r.Bottom - 20, r.Left - 10, r.Bottom + 30), p);
        c.DrawRect(new SKRect(r.Right + 10, r.Bottom - 20, r.Right + 30, r.Bottom + 30), p);
        // PCB (outline only when nothing is there yet).
        var pcb = new SKRect(r.Left, r.Top, r.Right, r.Bottom - 20);
        p.Color = new SKColor(0x0F, 0x24, 0x18);
        c.DrawRoundRect(pcb, 8, 8, p);
        using var edge = new SKPaint { Color = GoldDim, IsStroke = true, StrokeWidth = 5, IsAntialias = true, PathEffect = SKPathEffect.CreateDash([20, 12], -t * 30) };
        c.DrawRoundRect(pcb, 8, 8, edge);
        const int chips = 8;
        float cw = (pcb.Width - 60) / chips;
        float lit = progress * chips;
        for (int i = 0; i < chips; i++)
        {
            var ch = new SKRect(pcb.Left + 30 + i * cw + 6, pcb.Top + 30, pcb.Left + 30 + (i + 1) * cw - 6, pcb.Bottom - 50);
            float f = Math.Clamp(lit - i, 0, 1);
            p.Color = Lerp(new SKColor(0x1E, 0x1D, 0x25), Gold, f);
            c.DrawRect(ch, p);
        }
        // Contacts.
        p.Color = GoldDim;
        for (float x = pcb.Left + 20; x < pcb.Right - 20; x += 24) c.DrawRect(new SKRect(x, pcb.Bottom - 34, x + 12, pcb.Bottom - 8), p);
    }

    private static void Warning(SKCanvas c, SKPoint ctr, float t)
    {
        float s = 1 + 0.05f * MathF.Sin(t * 6);
        using var pb = new SKPathBuilder();
        pb.MoveTo(ctr.X, ctr.Y - 110 * s);
        pb.LineTo(ctr.X + 120 * s, ctr.Y + 95 * s);
        pb.LineTo(ctr.X - 120 * s, ctr.Y + 95 * s);
        pb.Close();
        using var path = pb.Detach();
        using var fill = new SKPaint { Color = Gold.WithAlpha(40), IsAntialias = true };
        using var edge = new SKPaint { Color = Gold, IsStroke = true, StrokeWidth = 10, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true };
        c.DrawPath(path, fill);
        c.DrawPath(path, edge);
        Label(c, "!", ctr.X, ctr.Y + 80 * s, 150 * s, Gold, SKTextAlign.Center, bold: true);
    }

    private static void Cursor(SKCanvas c, float x, float y)
    {
        using var pb = new SKPathBuilder();
        SKPoint[] pts = [new(0, 0), new(0, 92), new(24, 70), new(40, 106), new(56, 99), new(40, 64), new(70, 64)];
        pb.MoveTo(x + pts[0].X, y + pts[0].Y);
        for (int i = 1; i < pts.Length; i++) pb.LineTo(x + pts[i].X, y + pts[i].Y);
        pb.Close();
        using var path = pb.Detach();
        using var fill = new SKPaint { Color = Text, IsAntialias = true };
        using var edge = new SKPaint { Color = BevelLo, IsStroke = true, StrokeWidth = 6, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true };
        c.DrawPath(path, edge);
        c.DrawPath(path, fill);
    }

    // ---------------------------------------------------------------- helpers

    private static SKColor UseColor(float frac) => Lerp(Gold, Hot, Math.Clamp((frac - 0.6f) / 0.3f, 0, 1));

    private static float Pulse(float t, float period) => 0.5f + 0.5f * MathF.Sin(t * MathF.Tau / period);

    private static string Dots(float t) => new('.', 1 + (int)(t * 2.5f) % 3);

    private static float Dist(float ax, float ay, float bx, float by) => MathF.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));
}
