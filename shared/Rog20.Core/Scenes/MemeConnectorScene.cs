using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// A meme: the 16-pin 12V-2x6 power connector as a lovingly nervous instrument. A big cartoon plug (twelve power
/// pins, four sense pins, a face) sits in the card's socket and glows from cool to cherry red with the GPU's board
/// power; above ~500 W cartoon smoke rises. Beside it, the board power, a five-chili "spice-o-meter" and a
/// pre-flight checklist. Everything is driven by total board power only: there is no per-pin current or
/// connector temperature sensor, and the scene says so in a footnote.
/// </summary>
public sealed class MemeConnectorScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>The RTX 5090's rated board power, W: the top of the heat scale.</summary>
    private const float RatedW = 575;

    /// <summary>Board power, W, at which each spice level starts (mild is below the first).</summary>
    private static readonly float[] LevelAt = [200, 350, 475, 560];

    private static readonly string[] LevelName = ["MILD", "MEDIUM", "HOT", "GHOST PEPPER", "CALL THE FIRE DEPT"];

    private static readonly string[] Status =
    [
        "STATUS: NOT ON FIRE",
        "STATUS: NOT ON FIRE (YET)",
        "STATUS: STILL NOT ON FIRE (PROBABLY)",
        "STATUS: IS THAT... A SMELL?",
        "STATUS: CALL THE FIRE DEPARTMENT (KIDDING. MOSTLY.)",
    ];

    private static readonly string[] Quip =
    [
        "The pins are basically napping.",
        "Warm, like a laptop on a blanket.",
        "Twelve pins sharing the load. Evenly. Hopefully.",
        "The smoke is a cartoon. Did you hear it click?",
        "Full send. Totally fine. Everything is fine.",
    ];

    // Layout of the plug (front view) and the card it sits in.
    private const float HX0 = 335, HX1 = 1155, HY0 = 280, HY1 = 700, HCx = (HX0 + HX1) / 2;
    private const float PinW = 100, PinH = 70, PinGap = 16, PinRow1 = 492, PinRow2 = 580;
    private const float SenseY = 448, SenseR = 17;
    private const float SleeveX = 745, SleeveY = 130;

    public string Id => "meme-connector";
    public string Name => "Spicy Connector";
    public string Description => "The 16-pin 12V-2x6 connector as a nervous cartoon: it glows from cool to cherry red with board power, smokes past 500 W and rates the spice. A joke driven by total board power, not a connector sensor.";
    public SceneTargets Targets => SceneTargets.Gpu;
    public int Order => 94;

    /// <summary>Animation state (GPU panel only, so one).</summary>
    private sealed class Motion
    {
        public readonly AnimClock Clock = new();
        public float Heat = float.NaN, Watts = float.NaN, Smoke;
        public float Look, LookTarget, NextLook;
        public float NextClick = 3, ClickAt = -10;
        public readonly float[] Flicker = new float[12];
    }

    private readonly Motion _m = new();

    // ---------------------------------------------------------------- data

    private static float PowerOf(Snapshot s) =>
        !float.IsNaN(s.GpuPower) ? s.GpuPower
        : !float.IsNaN(s.GpuPowerLimitPct) ? s.GpuPowerLimitPct / 100f * RatedW
        : float.NaN;

    private static int Level(float w)
    {
        if (float.IsNaN(w)) return -1;
        int l = 0;
        while (l < LevelAt.Length && w >= LevelAt[l]) l++;
        return l;
    }

    /// <summary>Continuous spice, 0..5: the level plus how far through it the power is.</summary>
    private static float Spice(float w)
    {
        if (float.IsNaN(w)) return 0;
        float lo = 0;
        for (int i = 0; i < LevelAt.Length; i++)
        {
            if (w < LevelAt[i]) return i + (w - lo) / (LevelAt[i] - lo);
            lo = LevelAt[i];
        }
        return Math.Min(5, 4 + (w - lo) / (RatedW + 40 - lo));
    }

    private void Advance(Snapshot s)
    {
        var m = _m;
        m.Clock.Tick();
        float dt = m.Clock.Dt, t = m.Clock.Time;
        float w = PowerOf(s);
        float k = 1 - MathF.Exp(-dt * 4);
        if (float.IsNaN(w)) m.Watts = float.NaN;
        else m.Watts = float.IsNaN(m.Watts) ? w : m.Watts + (w - m.Watts) * k;

        float heat = float.IsNaN(m.Watts) ? 0 : Math.Clamp((m.Watts - 80) / (RatedW - 80), 0, 1.1f);
        // The connector warms up and cools down slowly, like a real lump of plastic would.
        float kh = 1 - MathF.Exp(-dt * 1.2f);
        m.Heat = float.IsNaN(m.Heat) ? heat : m.Heat + (heat - m.Heat) * kh;
        float smoke = float.IsNaN(m.Watts) ? 0 : Math.Clamp((m.Watts - 500) / 75f, 0, 1);
        m.Smoke += (smoke - m.Smoke) * kh;

        // Eyes: a slow idle drift when calm, nervous darting when hot.
        if (t >= m.NextLook)
        {
            float nerves = Math.Clamp(m.Heat, 0, 1);
            m.LookTarget = (Random.Shared.NextSingle() * 2 - 1) * (0.4f + 0.6f * nerves);
            m.NextLook = t + Lerp(2.6f, 0.45f, nerves) * (0.6f + Random.Shared.NextSingle() * 0.8f);
        }
        m.Look += (m.LookTarget - m.Look) * (1 - MathF.Exp(-dt * 10));

        // Every so often it gets pushed in again, just to be sure.
        if (t >= m.NextClick)
        {
            m.ClickAt = t;
            m.NextClick = t + 7 + Random.Shared.NextSingle() * 5;
        }

        for (int i = 0; i < m.Flicker.Length; i++)
            m.Flicker[i] = 0.5f + 0.5f * MathF.Sin(t * (2.1f + i * 0.37f) + i * 1.7f);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    // ---------------------------------------------------------------- colour

    private static readonly SKColor Steel = new(0x2A, 0x5C, 0x7E);
    private static readonly SKColor Orange = new(0xFF, 0x7A, 0x1A);
    private static readonly SKColor Cherry = new(0xF0, 0x16, 0x1E);
    private static readonly SKColor Plastic = new(0x17, 0x17, 0x1D);

    /// <summary>Pin colour for heat 0..1.1: steel blue, gold, orange, cherry red, then a hint of white-hot.</summary>
    private static SKColor HeatColor(float h)
    {
        if (h < 0.4f) return Gfx.Lerp(Steel, Gold, h / 0.4f);
        if (h < 0.7f) return Gfx.Lerp(Gold, Orange, (h - 0.4f) / 0.3f);
        if (h <= 1f) return Gfx.Lerp(Orange, Cherry, (h - 0.7f) / 0.3f);
        return Gfx.Lerp(Cherry, new SKColor(0xFF, 0x9A, 0x80), Math.Clamp((h - 1) / 0.1f, 0, 1) * 0.5f);
    }

    private static SKColor LevelColor(int l) => l switch
    {
        < 0 => Dim,
        0 => new SKColor(0x5F, 0xB4, 0xE0),
        1 => Gold,
        2 => Orange,
        _ => Cherry,
    };

    // ---------------------------------------------------------------- layout

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        Advance(s);
        var m = _m;
        float t = m.Clock.Time;
        int level = Level(m.Watts);
        // The top level flashes, siren style.
        bool siren = level == 4 && (t * 2.2f % 1) < 0.5f;

        Background(c, W, H);
        Label(c, "SPICY CONNECTOR", 60, 96, 68, Gold, bold: true);
        Label(c, "12V-2x6  ·  16 PINS  ·  0 FIRES SO FAR", W - 60, 96, 46, Dim, SKTextAlign.Right);

        float click = Math.Clamp((t - m.ClickAt) / 0.9f, 0, 1);
        // A small push down into the socket at the start of a click.
        float push = click < 1 ? MathF.Sin(Math.Min(click / 0.25f, 1) * MathF.PI) * 10 : 0;

        HeatHalo(c, m, t);
        Wires(c, m, t, push);
        Card(c, m, t, push);
        Plug(c, m, t, level, push);
        Socket(c, m);
        Smoke(c, m, t);
        Click(c, click);

        // Captions under the art.
        SKColor statusCol = level < 0 ? Dim : siren ? Gold : LevelColor(level);
        string status = level < 0 ? "STATUS: SCHRÖDINGER'S CONNECTOR" : Status[level];
        Fit(c, status, HCx, 900, 66, 1380, statusCol);
        Fit(c, level < 0 ? "No board power reading. It is both fine and on fire." : Quip[level], HCx, 966, 48, 1380, Text.WithAlpha(200), bold: false);
        Label(c, "* Spice is based on total board power, not a real connector sensor.", 60, 1046, 44, Dim);

        RightColumn(c, s, m, level, siren, t);
    }

    /// <summary>Draws centred text, shrinking it (not below 44 px) to fit <paramref name="maxW"/>.</summary>
    private static void Fit(SKCanvas c, string text, float x, float y, float size, float maxW, SKColor col, bool bold = true)
    {
        // Measure by "drawing" off canvas (quick-rejected), since Gfx keeps its fonts private.
        float w = Label(c, text, -20000, -20000, size, SKColors.Transparent, bold: bold);
        if (w > maxW) size = Math.Max(44, size * maxW / w);
        Label(c, text, x, y, size, col, SKTextAlign.Center, bold);
    }

    private static void HeatHalo(SKCanvas c, Motion m, float t)
    {
        float h = Math.Clamp(m.Heat, 0, 1.1f);
        if (h < 0.05f) return;
        float pulse = 0.85f + 0.15f * MathF.Sin(t * (1.5f + h * 4));
        var col = HeatColor(h);
        var center = new SKPoint(HCx, (HY0 + HY1) / 2);
        using var p = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(center, 620,
                [col.WithAlpha((byte)(70 * h * pulse)), col.WithAlpha((byte)(18 * h)), SKColors.Transparent],
                [0, 0.55f, 1], SKShaderTileMode.Clamp),
        };
        c.DrawCircle(center, 620, p);
    }

    /// <summary>Twelve thick power wires and four thin sense wires, gathered into a sleeve that leaves the top.</summary>
    private static void Wires(SKCanvas c, Motion m, float t, float push)
    {
        var heatCol = HeatColor(m.Heat);
        using var sleeve = new SKPaint { Color = new SKColor(0x1C, 0x1B, 0x22), IsAntialias = true };
        using var sleeveEdge = new SKPaint { Color = GoldDim, IsStroke = true, StrokeWidth = 4, IsAntialias = true };
        var sr = new SKRect(SleeveX - 70, -20, SleeveX + 70, SleeveY + 20);
        c.DrawRoundRect(sr, 20, 20, sleeve);
        // Braid on the sleeve.
        using (var braid = new SKPaint { Color = GoldDim.WithAlpha(120), StrokeWidth = 4, IsAntialias = true })
            for (float y = -20; y < SleeveY + 10; y += 26)
                c.DrawLine(sr.Left + 10, y + 14, sr.Right - 10, y, braid);
        c.DrawRoundRect(sr, 20, 20, sleeveEdge);

        using var body = new SKPaint { Color = new SKColor(0x2E, 0x2D, 0x36), IsStroke = true, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        using var shine = new SKPaint { Color = new SKColor(0x5A, 0x58, 0x66), IsStroke = true, StrokeWidth = 4, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        using var warm = new SKPaint { IsStroke = true, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        float y0 = HY0 + push;
        for (int i = 0; i < 16; i++)
        {
            bool sense = i >= 12;
            float x0, x1;
            if (!sense)
            {
                int col = i / 2;
                x0 = PinX(col) + (i % 2 == 0 ? -22 : 22);
                x1 = SleeveX - 55 + i * 10;
            }
            else
            {
                x0 = SenseX(i - 12);
                x1 = SleeveX - 20 + (i - 12) * 13;
            }
            float sway = MathF.Sin(t * 0.9f + i * 0.6f) * 6;
            using var pb = new SKPathBuilder();
            pb.MoveTo(x0, y0 + 6);
            pb.CubicTo(x0 + sway, y0 - 90, x1 + sway, SleeveY + 120, x1, SleeveY + 10);
            using var path = pb.Detach();
            body.StrokeWidth = sense ? 9 : 20;
            c.DrawPath(path, body);
            // The ends near the plug take on its heat.
            warm.StrokeWidth = body.StrokeWidth;
            warm.Shader = SKShader.CreateLinearGradient(new SKPoint(0, y0), new SKPoint(0, y0 - 120),
                [heatCol.WithAlpha((byte)(170 * Math.Clamp(m.Heat, 0, 1))), SKColors.Transparent], SKShaderTileMode.Clamp);
            c.DrawPath(path, warm);
            warm.Shader?.Dispose();
            warm.Shader = null;
            if (!sense)
            {
                using var pb2 = new SKPathBuilder();
                pb2.MoveTo(x0 - 5, y0 - 4);
                pb2.CubicTo(x0 - 5 + sway, y0 - 90, x1 - 5 + sway, SleeveY + 120, x1 - 5, SleeveY + 14);
                using var hl = pb2.Detach();
                c.DrawPath(hl, shine);
            }
        }
    }

    private static float PinX(int col) => HCx - (6 * PinW + 5 * PinGap) / 2 + col * (PinW + PinGap) + PinW / 2;

    private static float SenseX(int i) => HCx - 1.5f * 74 + i * 74;

    /// <summary>The top edge of the graphics card: a dark PCB with gold traces.</summary>
    private static void Card(SKCanvas c, Motion m, float t, float push)
    {
        var pcb = new SKRect(90, 735, 1400, 830);
        using var fill = new SKPaint { Color = new SKColor(0x0F, 0x0F, 0x14), IsAntialias = true };
        using var edge = new SKPaint { Color = CardEdge, IsStroke = true, StrokeWidth = 4, IsAntialias = true };
        c.DrawRoundRect(pcb, 14, 14, fill);
        using var trace = new SKPaint { Color = GoldDim.WithAlpha(150), IsStroke = true, StrokeWidth = 5, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round };
        for (int i = 0; i < 5; i++)
        {
            float y = 760 + i * 14;
            c.DrawLine(130, y, 260 + i * 12, y, trace);
            c.DrawLine(1230 - i * 12, y, 1360, y, trace);
        }
        // A current pulse running along the traces, faster with more heat.
        float run = (t * (0.3f + m.Heat * 1.4f)) % 1;
        using var dot = new SKPaint { Color = HeatColor(m.Heat).WithAlpha(200), IsAntialias = true };
        c.DrawCircle(130 + run * 160, 788, 7, dot);
        c.DrawCircle(1360 - run * 160, 788, 7, dot);
        c.DrawRoundRect(pcb, 14, 14, edge);
    }

    private static void Socket(SKCanvas c, Motion m)
    {
        var lip = new SKRect(HX0 - 30, 690, HX1 + 30, 760);
        using var fill = new SKPaint { Color = new SKColor(0x1E, 0x1D, 0x24), IsAntialias = true };
        using var edge = new SKPaint { Color = Gold.WithAlpha(170), IsStroke = true, StrokeWidth = 4, IsAntialias = true };
        c.DrawRoundRect(lip, 12, 12, fill);
        c.DrawRoundRect(lip, 12, 12, edge);
        using var ridge = new SKPaint { Color = GoldDim, StrokeWidth = 4, IsAntialias = true };
        for (float x = lip.Left + 40; x < lip.Right - 30; x += 40) c.DrawLine(x, lip.Top + 16, x, lip.Bottom - 16, ridge);
    }

    /// <summary>The plug itself: a face, four sense pins and twelve power pins, glowing with board power.</summary>
    private static void Plug(SKCanvas c, Motion m, float t, int level, float push)
    {
        c.Save();
        c.Translate(0, push);
        float h = Math.Clamp(m.Heat, 0, 1.1f);
        var heatCol = HeatColor(h);

        // Latch tab on top.
        using var tab = new SKPaint { Color = new SKColor(0x22, 0x21, 0x29), IsAntialias = true };
        using var tabEdge = new SKPaint { Color = GoldDim, IsStroke = true, StrokeWidth = 4, IsAntialias = true };
        var latch = new SKRect(HCx - 90, HY0 - 40, HCx + 90, HY0 + 12);
        c.DrawRoundRect(latch, 10, 10, tab);
        c.DrawRoundRect(latch, 10, 10, tabEdge);

        // Body, tinted toward the heat colour.
        var body = new SKRect(HX0, HY0, HX1, HY1);
        using var fill = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, HY0), new SKPoint(0, HY1),
                [Gfx.Lerp(Plastic, heatCol, 0.10f * h + 0.04f), Gfx.Lerp(Plastic, heatCol, 0.28f * h)], SKShaderTileMode.Clamp),
        };
        c.DrawRoundRect(body, 34, 34, fill);
        using var edge = new SKPaint { Color = Gfx.Lerp(GoldDim, heatCol, h * 0.6f), IsStroke = true, StrokeWidth = 5, IsAntialias = true };
        c.DrawRoundRect(body, 34, 34, edge);

        Face(c, m, t, level, h);

        // Sense pins: four small round ones.
        using var hole = new SKPaint { Color = new SKColor(0x08, 0x08, 0x0B), IsAntialias = true };
        using var pin = new SKPaint { IsAntialias = true };
        for (int i = 0; i < 4; i++)
        {
            float x = SenseX(i);
            c.DrawCircle(x, SenseY, SenseR + 6, hole);
            pin.Color = HeatColor(h * 0.85f).WithAlpha(230);
            c.DrawCircle(x, SenseY, SenseR - 3, pin);
        }

        // Power pins: a soft glow behind the block, then each pin in its square well.
        if (h > 0.35f)
        {
            using var glow = new SKPaint
            {
                Color = heatCol.WithAlpha((byte)(Math.Clamp((h - 0.35f) / 0.65f, 0, 1) * 150)), IsAntialias = true,
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 30),
            };
            c.DrawRoundRect(new SKRect(PinX(0) - 60, PinRow1 - 20, PinX(5) + 60, PinRow2 + PinH + 20), 30, 30, glow);
        }
        using var hot = new SKPaint { IsAntialias = true };
        using var core = new SKPaint { IsAntialias = true };
        for (int row = 0; row < 2; row++)
            for (int col = 0; col < 6; col++)
            {
                int i = row * 6 + col;
                float x = PinX(col), y = row == 0 ? PinRow1 : PinRow2;
                var well = new SKRect(x - PinW / 2, y, x + PinW / 2, y + PinH);
                c.DrawRoundRect(well, 12, 12, hole);
                float ph = h * (0.92f + 0.08f * m.Flicker[i]);
                var pc = HeatColor(ph);
                var inner = new SKRect(well.Left + 12, well.Top + 12, well.Right - 12, well.Bottom - 12);
                hot.Shader = SKShader.CreateLinearGradient(new SKPoint(0, inner.Top), new SKPoint(0, inner.Bottom),
                    [Gfx.Lerp(pc, SKColors.White, 0.15f * Math.Clamp(ph - 0.5f, 0, 1)), Gfx.Lerp(pc, SKColors.Black, 0.35f)], SKShaderTileMode.Clamp);
                c.DrawRoundRect(inner, 8, 8, hot);
                hot.Shader.Dispose();
                hot.Shader = null;
                // The contact slot in each pin.
                core.Color = SKColors.Black.WithAlpha(150);
                c.DrawRoundRect(new SKRect(x - 18, inner.MidY - 5, x + 18, inner.MidY + 5), 5, 5, core);
            }

        // Sweat, from HOT up.
        if (level >= 2)
        {
            float cyc = (t * 0.55f) % 1;
            DrawDrop(c, HX1 - 40, HY0 + 70 + cyc * 120, 1 - cyc);
            if (level >= 3)
            {
                float cyc2 = (t * 0.55f + 0.5f) % 1;
                DrawDrop(c, HX0 + 40, HY0 + 90 + cyc2 * 110, 1 - cyc2);
            }
        }
        c.Restore();
    }

    private static void DrawDrop(SKCanvas c, float x, float y, float alpha)
    {
        using var pb = new SKPathBuilder();
        pb.MoveTo(x, y - 30);
        pb.CubicTo(x + 6, y - 14, x + 18, y, x + 18, y + 10);
        pb.CubicTo(x + 18, y + 22, x + 9, y + 30, x, y + 30);
        pb.CubicTo(x - 9, y + 30, x - 18, y + 22, x - 18, y + 10);
        pb.CubicTo(x - 18, y, x - 6, y - 14, x, y - 30);
        pb.Close();
        using var path = pb.Detach();
        using var p = new SKPaint { Color = new SKColor(0x7F, 0xD0, 0xFF).WithAlpha((byte)(200 * alpha)), IsAntialias = true };
        c.DrawPath(path, p);
        using var hl = new SKPaint { Color = SKColors.White.WithAlpha((byte)(160 * alpha)), IsAntialias = true };
        c.DrawCircle(x - 7, y + 8, 4, hl);
    }

    private static void Face(SKCanvas c, Motion m, float t, int level, float h)
    {
        float ey = HY0 + 72, gap = 150;
        // Blink about every four seconds; much more often when stressed.
        float blinkPeriod = level >= 3 ? 1.6f : 4.2f;
        float bp = t % blinkPeriod;
        float open = bp < 0.14f ? Math.Abs(bp / 0.07f - 1) : 1;
        // Wide-eyed panic at the top.
        float ry = (38 + Math.Clamp(h - 0.6f, 0, 0.5f) * 30) * Math.Max(0.08f, open);
        float rx = 36 + Math.Clamp(h - 0.6f, 0, 0.5f) * 14;
        using var white = new SKPaint { Color = new SKColor(0xE6, 0xE2, 0xD8), IsAntialias = true };
        using var pupil = new SKPaint { Color = new SKColor(0x0A, 0x0A, 0x0E), IsAntialias = true };
        using var brow = new SKPaint { Color = new SKColor(0xE6, 0xE2, 0xD8), IsStroke = true, StrokeWidth = 9, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        float worry = Math.Clamp(h, 0, 1.1f);
        for (int side = -1; side <= 1; side += 2)
        {
            float ex = HCx + side * gap;
            c.DrawOval(ex, ey, rx, ry, white);
            if (open > 0.5f)
            {
                float pr = 16 - Math.Clamp(h - 0.7f, 0, 0.4f) * 15; // pupils shrink in fear
                c.DrawCircle(ex + m.Look * (rx - pr - 6), ey + 4, pr, pupil);
            }
            // Brows: relaxed when cool, tilted up in the middle when worried.
            float inner = ey - 56 - worry * 20, outer = ey - 52 + worry * 10;
            c.DrawLine(ex - side * 8, inner, ex + side * 50, outer, brow);
        }

        // Mouth: a smile that gives up as the watts climb.
        using var mouth = new SKPaint { Color = new SKColor(0xE6, 0xE2, 0xD8), IsStroke = true, StrokeWidth = 8, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        float my = HY0 + 120, mw = 52;
        using var pb = new SKPathBuilder();
        switch (level)
        {
            case < 0:
                pb.MoveTo(HCx - mw, my);
                pb.QuadTo(HCx - mw / 2, my - 10, HCx, my);
                pb.QuadTo(HCx + mw / 2, my + 10, HCx + mw, my);
                break;
            case 0:
                pb.MoveTo(HCx - mw, my - 8);
                pb.QuadTo(HCx, my + 22, HCx + mw, my - 8);
                break;
            case 1:
                pb.MoveTo(HCx - mw, my);
                pb.QuadTo(HCx, my + 10, HCx + mw, my - 4);
                break;
            case 2:
                pb.MoveTo(HCx - mw, my + 2);
                pb.LineTo(HCx + mw, my + 2);
                break;
            case 3:
                pb.MoveTo(HCx - mw, my);
                for (int i = 1; i <= 6; i++)
                    pb.LineTo(HCx - mw + i * mw / 3, my + (i % 2 == 0 ? 0 : 10) + MathF.Sin(t * 20) * 2);
                break;
            default:
                mouth.Style = SKPaintStyle.Fill;
                mouth.Color = new SKColor(0x0A, 0x0A, 0x0E);
                c.DrawOval(HCx, my + 4, 22, 18 + MathF.Sin(t * 9) * 4, mouth);
                mouth.Style = SKPaintStyle.Stroke;
                mouth.Color = new SKColor(0xE6, 0xE2, 0xD8);


                c.DrawOval(HCx, my + 4, 22, 18 + MathF.Sin(t * 9) * 4, mouth);
                return;
        }
        using var path = pb.Detach();
        c.DrawPath(path, mouth);
    }

    /// <summary>Cartoon smoke puffs above ~500 W, drifting up and out of the plug.</summary>
    private static void Smoke(SKCanvas c, Motion m, float t)
    {
        if (m.Smoke < 0.02f) return;
        const int N = 14;
        using var fill = new SKPaint { IsAntialias = true };
        using var line = new SKPaint { IsStroke = true, StrokeWidth = 4, IsAntialias = true };
        for (int i = 0; i < N; i++)
        {
            if (i >= N * m.Smoke + 1) break;
            float age = (t * 0.28f + i * 0.618f) % 1;
            int side = i % 2 == 0 ? -1 : 1;
            float baseX = HCx + side * (150 + (i * 53) % 190);
            float x = baseX + side * age * 90 + MathF.Sin(age * 7 + i) * 26;
            float y = HY0 - 10 - age * 210;
            float r = 22 + age * 46;
            byte a = (byte)(MathF.Sin(age * MathF.PI) * 150 * Math.Min(1, m.Smoke * 1.5f)
                * Math.Clamp((y - 90) / 90f, 0, 1)); // fade out before reaching the title
            fill.Color = new SKColor(0x6A, 0x68, 0x72).WithAlpha((byte)(a * 0.55f));
            line.Color = new SKColor(0xB8, 0xB4, 0xC0).WithAlpha(a);
            for (int pass = 0; pass < 2; pass++)
            {
                var p = pass == 0 ? fill : line;
                c.DrawCircle(x, y, r, p);
                c.DrawCircle(x - r * 0.75f, y + r * 0.25f, r * 0.68f, p);
                c.DrawCircle(x + r * 0.7f, y + r * 0.3f, r * 0.6f, p);
            }
        }
    }

    /// <summary>"CLICK!" with motion lines, popping by the latch now and then.</summary>
    private static void Click(SKCanvas c, float click)
    {
        if (click >= 1) return;
        float a = click < 0.15f ? click / 0.15f : 1 - (click - 0.15f) / 0.85f;
        float pop = 1 + 0.25f * MathF.Max(0, 1 - click * 4);
        var col = Gold.WithAlpha((byte)(255 * a));
        float x = HCx + 120, y = HY0 - 40;
        c.Save();
        c.Translate(x, y);
        c.Scale(pop);
        c.RotateDegrees(-8);
        Label(c, "CLICK!", 0, 0, 60, col, bold: true);
        c.Restore();
        using var lines = new SKPaint { Color = col, StrokeWidth = 5, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        float lx = HCx - 104, ly = HY0 - 20;
        c.DrawLine(lx - 16, ly - 30, lx - 40, ly - 54, lines);
        c.DrawLine(lx - 24, ly - 4, lx - 60, ly - 8, lines);
        c.DrawLine(lx - 16, ly + 22, lx - 44, ly + 40, lines);
    }

    // ---------------------------------------------------------------- right column

    private static void RightColumn(SKCanvas c, Snapshot s, Motion m, int level, bool siren, float t)
    {
        const float L = 1480, R = 2190;

        // Board power.
        var pr = new SKRect(L, 140, R, 440);
        Gfx.Card(c, pr, "BOARD POWER");
        float w = m.Watts;
        SKColor wc = level < 0 ? Dim : HeatColor(Math.Clamp(m.Heat, 0, 1));
        Value(c, F0(w), "W", L + 50, 368, 150, wc);
        float pct = !float.IsNaN(s.GpuPowerLimitPct) ? s.GpuPowerLimitPct : w / RatedW * 100;
        Value(c, F0(pct), "% of limit", R - 40, 368, 84, Text, SKTextAlign.Right);
        Bar(c, new SKRect(L + 50, 394, R - 50, 418), float.IsNaN(w) ? 0 : w / 600f, wc);

        // Spice-o-meter: five chilies.
        var sr = new SKRect(L, 458, R, 740);
        Gfx.Card(c, sr, "SPICE-O-METER");
        float spice = Spice(w);
        for (int i = 0; i < 5; i++)
        {
            float lit = Math.Clamp(spice - i, 0, 1);
            float cx = L + 105 + i * 128, cy = 612;
            bool current = level == i;
            float wob = current ? MathF.Sin(t * (3 + i * 2)) * (2 + i * 2) : 0;
            Chili(c, cx, cy + wob * 0.5f, wob, lit, ChiliColor(i), current);
        }
        string ln = level < 0 ? "UNKNOWN" : LevelName[level];
        SKColor lc = level < 0 ? Dim : siren ? Gold : LevelColor(level);
        Fit(c, ln, (L + R) / 2, 712, 64, R - L - 80, lc);

        // Checklist.
        var cr = new SKRect(L, 758, R, 1040);
        Gfx.Card(c, cr, "PRE-FLIGHT CHECKLIST");
        Check(c, L + 50, 900, true, "FULLY SEATED?", "CLICK", Gold);
        Check(c, L + 50, 958, true, "NO SHARP BENDS", null, Gold);
        bool ext = level >= 3;
        Check(c, L + 50, 1016, ext, ext ? "EXTINGUISHER: READY" : "EXTINGUISHER?", ext ? null : "NAH", Dim, compact: true);
    }

    private static SKColor ChiliColor(int i) => i switch
    {
        0 => new SKColor(0x7C, 0xC8, 0x5A), // jalapeño-ish green
        1 => Gold,
        2 => Orange,
        3 => Cherry,
        _ => new SKColor(0xC8, 0x10, 0x40),
    };

    private static void Chili(SKCanvas c, float x, float y, float tilt, float lit, SKColor col, bool current)
    {
        c.Save();
        c.Translate(x, y);
        c.RotateDegrees(-20 + tilt);
        c.Scale(0.82f);
        using var pb = new SKPathBuilder();
        pb.MoveTo(-40, -16);
        pb.CubicTo(-6, -26, 30, -16, 52, 28);
        pb.CubicTo(56, 40, 48, 42, 42, 34);
        pb.CubicTo(22, 8, -10, 16, -40, 14);
        pb.Close();
        using var body = pb.Detach();
        using var fill = new SKPaint { IsAntialias = true };
        using var edge = new SKPaint { IsStroke = true, StrokeWidth = 5, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round };
        if (lit > 0.02f)
        {
            if (current)
            {
                using var glow = new SKPaint { Color = col.WithAlpha(110), IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 14) };
                c.DrawPath(body, glow);
            }
            fill.Color = Gfx.Lerp(Track, col, lit);
            c.DrawPath(body, fill);
            // Shine.
            using var shine = new SKPaint { Color = SKColors.White.WithAlpha((byte)(90 * lit)), IsStroke = true, StrokeWidth = 5, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
            c.DrawLine(-24, -10, 6, -12, shine);
        }
        edge.Color = lit > 0.02f ? Gfx.Lerp(GoldDim, col, lit) : CardEdge;
        c.DrawPath(body, edge);
        // Cap and stem.
        using var cap = new SKPaint { Color = lit > 0.02f ? new SKColor(0x4E, 0x8A, 0x3A) : Track, IsAntialias = true };
        c.DrawOval(-42, 0, 10, 18, cap);
        using var stem = new SKPaint { Color = lit > 0.02f ? new SKColor(0x6E, 0xA8, 0x4E) : CardEdge, IsStroke = true, StrokeWidth = 7, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        c.DrawLine(-46, -4, -62, -24, stem);
        c.Restore();
    }

    private static void Check(SKCanvas c, float x, float y, bool done, string text, string? tag, SKColor tagCol, bool compact = false)
    {
        var box = new SKRect(x, y - 40, x + 44, y + 4);
        using var edge = new SKPaint { Color = done ? Gold : Dim, IsStroke = true, StrokeWidth = 5, IsAntialias = true };
        c.DrawRoundRect(box, 8, 8, edge);
        if (done)
        {
            using var tick = new SKPaint { Color = Gold, IsStroke = true, StrokeWidth = 7, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true };
            using var pb = new SKPathBuilder();
            pb.MoveTo(x + 8, y - 18);
            pb.LineTo(x + 19, y - 6);
            pb.LineTo(x + 40, y - 36);
            using var path = pb.Detach();
            c.DrawPath(path, tick);
        }
        float tw = Label(c, text, x + 66, y, 48, done ? Text : Dim);
        if (tag != null) Label(c, tag, x + 66 + tw + 22, y, 48, tagCol, bold: true);
    }
}
