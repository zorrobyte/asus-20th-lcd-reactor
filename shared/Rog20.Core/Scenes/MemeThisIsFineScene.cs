using System.Diagnostics;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// "This is fine": a cosy little room on the AIO's top screen where a calm coffee mug in a tiny bowler hat sits
/// at a table with its own cup of coffee. The CPU temperature sets the room on fire: nothing below 55 °C, flames
/// licking in from the corners around 70 °C, the whole room ablaze with a smoke-filled ceiling near 90 °C. The mug
/// stays calm throughout. The bottom screen is the incident report: an escalating caption, CPU temperature, load
/// and package power, and a Fine-o-meter whose every mark reads FINE.
/// </summary>
public sealed class MemeThisIsFineScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    public string Id => "meme-fine";
    public string Name => "This Is Fine";
    public string Description => "A calm coffee mug in a tiny hat sips coffee while its room catches fire with your CPU temperature: no flames below 55 °C, the whole room ablaze near 90 °C. Everything is fine.";
    public SceneTargets Targets => SceneTargets.Aio;
    public int Order => 90;

    // Only the AIO draws this scene, so one clock is the per-target animation state.
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    // ---------------------------------------------------------------- palette

    private static readonly SKColor WallCool = new(0x16, 0x12, 0x18), WallHot = new(0x2E, 0x12, 0x0C);
    private static readonly SKColor FloorCol = new(0x22, 0x17, 0x10), FloorLine = new(0x12, 0x0C, 0x08);
    private static readonly SKColor Wood = new(0x6E, 0x47, 0x28), WoodDark = new(0x4A, 0x2F, 0x1A);
    private static readonly SKColor Ceramic = new(0xE0, 0xA8, 0x40), CeramicDark = new(0xA8, 0x76, 0x26);
    private static readonly SKColor Coffee = new(0x3B, 0x22, 0x14), Ink = new(0x1A, 0x10, 0x0C);
    private static readonly SKColor Cream = new(0xE6, 0xDA, 0xC6);
    private static readonly SKColor FlameOuter = new(0xE2, 0x34, 0x18), FlameMid = new(0xFF, 0x7C, 0x1E), FlameCore = new(0xFF, 0xCC, 0x48);
    private static readonly SKColor Smoke = new(0x3A, 0x34, 0x36);

    /// <summary>Where flames can start: centre x, base y, width, height, and the heat (0..1) at which they ignite.</summary>
    private readonly record struct Site(float X, float Y, float Wd, float Ht, float Ignite);

    private static readonly Site[] Sites = BuildSites();

    private static Site[] BuildSites()
    {
        var list = new List<Site>();
        // Floor: the corners catch first, the middle of the room last.
        for (int i = 0; i < 15; i++)
        {
            float x = 60 + i * 151 + (i % 2) * 30;
            float fromEdge = 1 - MathF.Abs(x - W / 2f) / (W / 2f);
            list.Add(new Site(x, 1010 + (i % 3) * 28, 150, 250, 0.02f + 0.55f * fromEdge));
        }
        // Up the walls.
        list.Add(new Site(70, 900, 170, 520, 0.45f));
        list.Add(new Site(2170, 900, 170, 520, 0.42f));
        list.Add(new Site(190, 890, 120, 380, 0.6f));
        list.Add(new Site(2050, 890, 120, 380, 0.58f));
        // The picture frame, the table top, the chair back and the wall clock.
        list.Add(new Site(290, 236, 80, 140, 0.55f));
        list.Add(new Site(430, 236, 90, 170, 0.62f));
        list.Add(new Site(540, 236, 70, 120, 0.7f));
        list.Add(new Site(1560, 706, 100, 170, 0.72f));
        list.Add(new Site(1700, 706, 90, 150, 0.66f));
        list.Add(new Site(812, 530, 70, 120, 0.82f));
        list.Add(new Site(2050, 468, 70, 120, 0.86f));
        return [.. list];
    }

    // ---------------------------------------------------------------- scene

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        float temp = s.CpuTemp, load = s.CpuLoad;
        float target = float.IsNaN(temp) ? 0 : Math.Clamp((temp - 55) / 35f, 0, 1);
        float heat = st.Ease("meme-fine.heat", target);
        float t = (float)Clock.Elapsed.TotalSeconds;

        c.Save();
        c.ClipRect(new SKRect(0, 0, W, H));
        DrawRoom(c, heat, t);
        DrawBubble(c, temp, load, heat, t);
        c.Restore();

        c.Save();
        c.ClipRect(new SKRect(0, H, W, 2 * H));
        DrawReport(c, st, temp, load, heat, t);
        c.Restore();
    }

    // ---------------------------------------------------------------- top screen: the room

    private static void DrawRoom(SKCanvas c, float heat, float t)
    {
        using var p = new SKPaint { IsAntialias = true };

        // Wall and wallpaper.
        p.Color = Lerp(WallCool, WallHot, heat);
        c.DrawRect(0, 0, W, 880, p);
        p.Color = Gold.WithAlpha(12);
        for (int x = 30; x < W; x += 140) c.DrawRect(x, 0, 44, 880, p);
        p.Color = Gold.WithAlpha(18);
        for (int x = 100; x < W; x += 140)
            for (int y = 60; y < 860; y += 120)
                c.DrawCircle(x, y, 7, p);

        // Floor and skirting board.
        p.Color = FloorCol;
        c.DrawRect(0, 880, W, 200, p);
        p.Color = FloorLine;
        foreach (float y in new[] { 930f, 990f, 1050f }) c.DrawRect(0, y, W, 5, p);
        for (int row = 0; row < 3; row++)
            for (float x = (row * 170) % 340; x < W; x += 340)
                c.DrawRect(x, 880 + row * 60 + (row == 0 ? 0 : 50), 5, row == 0 ? 50 : 60, p);
        p.Color = WoodDark;
        c.DrawRect(0, 858, W, 26, p);

        // Fire light on everything.
        if (heat > 0.01f)
        {
            float flicker = 0.85f + 0.15f * MathF.Sin(t * 11) * MathF.Sin(t * 4.3f + 1);
            using var glow = new SKPaint
            {
                Shader = SKShader.CreateRadialGradient(new SKPoint(W / 2f, 1100), 1700,
                    [new SKColor(0xFF, 0x60, 0x18, (byte)(110 * heat * flicker)), SKColors.Transparent], SKShaderTileMode.Clamp),
            };
            c.DrawRect(0, 0, W, H, glow);
        }

        DrawPicture(c, p, heat, t);
        DrawWallClock(c, p);
        DrawChair(c, p);
        DrawTable(c, p);
        DrawCup(c, p, heat, t);

        foreach (var site in Sites)
        {
            float lit = Smooth(site.Ignite, site.Ignite + 0.22f, heat);
            if (lit <= 0.15f) continue;
            float grow = 0.65f + 0.6f * heat;
            float phase = site.X * 0.013f + site.Y * 0.007f;
            DrawFlame(c, p, site.X, site.Y, site.Wd * (0.3f + 0.7f * lit), site.Ht * lit * grow, t, phase);
        }

        DrawMug(c, p, heat, t);
        DrawSmoke(c, heat, t);
        DrawEmbers(c, p, heat, t, 1070, 1000, 40);
    }

    private static void DrawPicture(SKCanvas c, SKPaint p, float heat, float t)
    {
        // A framed sunset that slowly loses its grip on the wall.
        c.Save();
        float tilt = heat * 9 + (heat > 0.6f ? MathF.Sin(t * 2.1f) * heat * 1.5f : 0);
        c.RotateDegrees(tilt, 410, 240);
        var outer = new SKRect(250, 240, 570, 480);
        var inner = new SKRect(272, 262, 548, 458);
        p.Color = new SKColor(0x12, 0x18, 0x2C);
        c.DrawRect(inner, p);
        p.Color = Gold;
        c.DrawCircle(470, 340, 40, p);
        using (var hills = new SKPathBuilder())
        {
            hills.MoveTo(new SKPoint(272, 458));
            hills.LineTo(new SKPoint(272, 400));
            hills.QuadTo(new SKPoint(340, 340), new SKPoint(410, 395));
            hills.QuadTo(new SKPoint(470, 360), new SKPoint(548, 410));
            hills.LineTo(new SKPoint(548, 458));
            hills.Close();
            using var path = hills.Detach();
            p.Color = new SKColor(0x1E, 0x3A, 0x26);
            c.DrawPath(path, p);
        }
        using var frame = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 18, Color = GoldDim };
        c.DrawRect(new SKRect(outer.Left + 9, outer.Top + 9, outer.Right - 9, outer.Bottom - 9), frame);
        frame.StrokeWidth = 5;
        frame.Color = Gold;
        c.DrawRect(outer, frame);
        // The nail and its string.
        p.Color = Dim;
        c.DrawCircle(410, 170, 9, p);
        using var str = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 4, Color = Dim };
        c.DrawLine(410, 170, 300, 240, str);
        c.DrawLine(410, 170, 520, 240, str);
        c.Restore();
    }

    private static void DrawWallClock(SKCanvas c, SKPaint p)
    {
        // The real time, on the wall.
        var now = SceneClock.Now;
        var ctr = new SKPoint(2050, 570);
        const float r = 96;
        p.Color = CardFill;
        c.DrawCircle(ctr, r, p);
        using var rim = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 9, Color = Gold };
        c.DrawCircle(ctr, r, rim);
        p.Color = GoldDim;
        for (int i = 0; i < 12; i++)
        {
            float a = i * MathF.Tau / 12;
            c.DrawCircle(ctr.X + MathF.Sin(a) * (r - 22), ctr.Y - MathF.Cos(a) * (r - 22), i % 3 == 0 ? 7 : 4, p);
        }
        float hourA = ((now.Hour % 12) + now.Minute / 60f) * MathF.Tau / 12;
        float minA = (now.Minute + now.Second / 60f) * MathF.Tau / 60;
        using var hand = new SKPaint { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, Color = Text, StrokeWidth = 10 };
        c.DrawLine(ctr.X, ctr.Y, ctr.X + MathF.Sin(hourA) * 46, ctr.Y - MathF.Cos(hourA) * 46, hand);
        hand.StrokeWidth = 7;
        c.DrawLine(ctr.X, ctr.Y, ctr.X + MathF.Sin(minA) * 70, ctr.Y - MathF.Cos(minA) * 70, hand);
        p.Color = Gold;
        c.DrawCircle(ctr, 9, p);
    }

    private static void DrawChair(SKCanvas c, SKPaint p)
    {
        p.Color = WoodDark;
        c.DrawRoundRect(new SKRect(800, 500, 838, 990), 10, 10, p);   // back post
        c.DrawRoundRect(new SKRect(1060, 820, 1088, 990), 8, 8, p);   // front leg
        c.DrawRoundRect(new SKRect(840, 820, 866, 975), 8, 8, p);     // back leg
        p.Color = Wood;
        c.DrawRoundRect(new SKRect(790, 800, 1110, 834), 10, 10, p);  // seat
        c.DrawRoundRect(new SKRect(790, 560, 846, 590), 8, 8, p);     // back rails
        c.DrawRoundRect(new SKRect(790, 660, 846, 690), 8, 8, p);
    }

    private static void DrawTable(SKCanvas c, SKPaint p)
    {
        p.Color = WoodDark;
        c.DrawRoundRect(new SKRect(1220, 730, 1254, 1000), 8, 8, p);
        c.DrawRoundRect(new SKRect(1716, 730, 1750, 1000), 8, 8, p);
        c.DrawRoundRect(new SKRect(1300, 730, 1326, 960), 8, 8, p);
        c.DrawRoundRect(new SKRect(1640, 730, 1666, 960), 8, 8, p);
        p.Color = Wood;
        c.DrawRoundRect(new SKRect(1180, 702, 1790, 740), 12, 12, p);
        p.Color = Gold.WithAlpha(40);
        c.DrawRect(1190, 704, 590, 6, p);
    }

    private static void DrawCup(SKCanvas c, SKPaint p, float heat, float t)
    {
        // The mug's own coffee: a little cup and saucer. Its steam turns into a rolling boil as the room heats.
        p.Color = Cream.WithAlpha(210);
        c.DrawOval(new SKRect(1236, 692, 1384, 708), p);
        using (var b = new SKPathBuilder())
        {
            b.MoveTo(new SKPoint(1258, 626));
            b.LineTo(new SKPoint(1362, 626));
            b.QuadTo(new SKPoint(1356, 694), new SKPoint(1310, 696));
            b.QuadTo(new SKPoint(1264, 694), new SKPoint(1258, 626));
            b.Close();
            using var cup = b.Detach();
            p.Color = Cream;
            c.DrawPath(cup, p);
        }
        using var handle = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 10, Color = Cream };
        c.DrawOval(new SKRect(1236, 638, 1268, 670), handle);
        p.Color = Coffee;
        c.DrawOval(new SKRect(1262, 620, 1358, 636), p);
        DrawSteam(c, 1310, 610, 70 + 60 * heat, heat, t, 3);
        if (heat > 0.5f)
        {
            // Bubbles popping on the surface.
            p.Color = new SKColor(0x8A, 0x5A, 0x34);
            for (int i = 0; i < 4; i++)
            {
                float ph = (t * 1.7f + i * 0.31f) % 1;
                c.DrawCircle(1276 + i * 22, 628 - ph * 14, 5 + 3 * ph, p);
            }
        }
    }

    private static void DrawSteam(SKCanvas c, float x, float y, float h, float heat, float t, int wisps)
    {
        using var steam = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 7, StrokeCap = SKStrokeCap.Round };
        for (int i = 0; i < wisps; i++)
        {
            float ox = (i - (wisps - 1) / 2f) * 26;
            float cycle = (t * (0.5f + heat) + i * 0.37f) % 1;
            steam.Color = Text.WithAlpha((byte)(120 * MathF.Sin(cycle * MathF.PI)));
            float lift = cycle * 30;
            using var b = new SKPathBuilder();
            b.MoveTo(new SKPoint(x + ox, y - lift));
            float sw = 14 + 6 * heat;
            b.CubicTo(new SKPoint(x + ox - sw, y - lift - h * 0.33f), new SKPoint(x + ox + sw, y - lift - h * 0.66f),
                new SKPoint(x + ox + MathF.Sin(t * 2 + i) * 8, y - lift - h));
            using var path = b.Detach();
            c.DrawPath(path, steam);
        }
    }

    private static void DrawMug(SKCanvas c, SKPaint p, float heat, float t)
    {
        // The calm one: a coffee mug in a tiny bowler hat, sitting on the chair, one arm round its cup.
        float bob = MathF.Sin(t * 1.6f) * 4;
        c.Save();
        c.Translate(0, bob);

        // Arm resting on the table, holding the cup's handle.
        using var arm = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 12, StrokeCap = SKStrokeCap.Round, Color = CeramicDark };
        using (var b = new SKPathBuilder())
        {
            b.MoveTo(new SKPoint(1072, 712));
            b.QuadTo(new SKPoint(1170, 720), new SKPoint(1240, 656 - bob));
            using var path = b.Detach();
            c.DrawPath(path, arm);
        }

        // Handle on the left.
        using var handle = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 30, StrokeCap = SKStrokeCap.Round, Color = CeramicDark };
        using (var b = new SKPathBuilder())
        {
            b.MoveTo(new SKPoint(866, 615));
            b.CubicTo(new SKPoint(780, 610), new SKPoint(780, 760), new SKPoint(866, 752));
            using var path = b.Detach();
            c.DrawPath(path, handle);
        }

        // Body with a darker band at the foot and a shine stripe.
        var body = new SKRect(860, 560, 1084, 806);
        p.Color = Ceramic;
        c.DrawRoundRect(body, 34, 34, p);
        p.Color = CeramicDark;
        c.DrawRoundRect(new SKRect(860, 770, 1084, 806), 18, 18, p);
        p.Color = Text.WithAlpha(60);
        c.DrawRoundRect(new SKRect(880, 590, 900, 740), 10, 10, p);
        // Rim with coffee inside.
        p.Color = CeramicDark;
        c.DrawOval(new SKRect(860, 544, 1084, 584), p);
        p.Color = Coffee;
        c.DrawOval(new SKRect(874, 550, 1070, 578), p);

        // Face: content half-closed eyes (they blink), a serene smile, blush.
        // Blissfully closed eyes; every few seconds it opens them, looks around, and closes them again.
        bool open = (t % 6.5f) is > 3.2f and < 3.9f;
        using var lid = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 8, StrokeCap = SKStrokeCap.Round, Color = Ink };
        p.Color = Ink;
        foreach (float ex in new[] { 938f, 1012f })
        {
            if (open)
            {
                c.DrawOval(new SKRect(ex - 11, 640, ex + 11, 666), p);
                continue;
            }
            using var eb = new SKPathBuilder();
            eb.MoveTo(new SKPoint(ex - 20, 660));
            eb.QuadTo(new SKPoint(ex, 634), new SKPoint(ex + 20, 660));
            using var eye = eb.Detach();
            c.DrawPath(eye, lid);
        }
        using (var b = new SKPathBuilder())
        {
            b.MoveTo(new SKPoint(944, 698));
            b.QuadTo(new SKPoint(975, 728), new SKPoint(1006, 698));
            using var smile = b.Detach();
            c.DrawPath(smile, lid);
        }
        p.Color = new SKColor(0xFF, 0x6E, 0x5A, 90);
        c.DrawOval(new SKRect(900, 684, 936, 704), p);
        c.DrawOval(new SKRect(1014, 684, 1050, 704), p);

        // A single bead of sweat once it gets warm. Purely decorative. Everything is fine.
        if (heat > 0.3f)
        {
            float slide = (t * 0.45f) % 1;
            float sy = 610 + slide * 90;
            p.Color = Cool.WithAlpha((byte)(220 * Smooth(0.3f, 0.5f, heat) * (1 - slide * 0.7f)));
            using var b = new SKPathBuilder();
            b.MoveTo(new SKPoint(1060, sy - 30));
            b.QuadTo(new SKPoint(1076, sy - 4), new SKPoint(1060, sy + 6));
            b.QuadTo(new SKPoint(1044, sy - 4), new SKPoint(1060, sy - 30));
            b.Close();
            using var drop = b.Detach();
            c.DrawPath(drop, p);
        }

        // The tiny bowler hat, worn at a jaunty angle.
        c.Save();
        c.RotateDegrees(-9, 1000, 548);
        p.Color = new SKColor(0x1C, 0x1A, 0x22);
        c.DrawOval(new SKRect(918, 532, 1082, 556), p);
        c.DrawRoundRect(new SKRect(950, 478, 1050, 546), 46, 40, p);
        p.Color = Gold;
        c.DrawRect(950, 522, 100, 12, p);
        using var hatEdge = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 4, Color = Dim };
        c.DrawRoundRect(new SKRect(950, 478, 1050, 546), 46, 40, hatEdge);
        c.DrawOval(new SKRect(918, 532, 1082, 556), hatEdge);
        c.Restore();
        // When things get toasty the hat starts smouldering.
        if (heat > 0.75f) DrawSteam(c, 1000, 470, 90, heat, t * 0.8f, 2);
        c.Restore();
    }

    private static void DrawSmoke(SKCanvas c, float heat, float t)
    {
        if (heat < 0.15f) return;
        float k = Smooth(0.15f, 1f, heat);
        float depth = 140 + 460 * k;
        using var band = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, depth),
                [Smoke.WithAlpha((byte)(235 * k)), Smoke.WithAlpha((byte)(140 * k)), SKColors.Transparent],
                [0, 0.6f, 1], SKShaderTileMode.Clamp),
        };
        c.DrawRect(0, 0, W, depth, band);
        // Billows rolling along the underside of the smoke.
        for (int i = 0; i < 11; i++)
        {
            float x = ((i * 233 + t * (18 + i % 3 * 7)) % (W + 400)) - 200;
            float y = depth * 0.62f + MathF.Sin(t * 0.7f + i) * 22;
            float r = 120 + (i % 4) * 30;
            using var puff = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateRadialGradient(new SKPoint(x, y), r,
                    [Smoke.WithAlpha((byte)(170 * k)), Smoke.WithAlpha(0)], SKShaderTileMode.Clamp),
            };
            c.DrawCircle(x, y, r, puff);
        }
    }

    private static void DrawEmbers(SKCanvas c, SKPaint p, float heat, float t, float baseY, float rise, int max)
    {
        int n = (int)(max * Smooth(0.1f, 0.8f, heat));
        for (int i = 0; i < n; i++)
        {
            float h1 = Hash(i * 3 + 1), h2 = Hash(i * 3 + 2), h3 = Hash(i * 3 + 3);
            float life = (t / (2.5f + 2 * h2) + h3) % 1;
            float x = h1 * W + MathF.Sin(t * 1.3f + i) * 30;
            float y = baseY - life * rise;
            p.Color = Lerp(FlameCore, FlameOuter, life).WithAlpha((byte)(230 * (1 - life)));
            c.DrawCircle(x, y, 5 + 3 * h2, p);
        }
    }

    // ---------------------------------------------------------------- flames

    /// <summary>A three-layer cartoon flame whose tip sways and whose height flickers.</summary>
    private static void DrawFlame(SKCanvas c, SKPaint p, float x, float baseY, float w, float h, float t, float phase)
    {
        float flicker = 0.86f + 0.1f * MathF.Sin(t * 9.1f + phase * 3) + 0.04f * MathF.Sin(t * 23 + phase);
        float sway = MathF.Sin(t * 3.1f + phase) * 0.35f + MathF.Sin(t * 7.3f + phase * 2) * 0.12f;
        Tongue(c, p, x, baseY, w, h * flicker, sway, FlameOuter.WithAlpha(235));
        Tongue(c, p, x, baseY, w * 0.68f, h * flicker * 0.7f, sway * 0.8f, FlameMid);
        Tongue(c, p, x, baseY, w * 0.38f, h * flicker * 0.42f, sway * 0.6f, FlameCore);
    }

    private static void Tongue(SKCanvas c, SKPaint p, float x, float baseY, float w, float h, float sway, SKColor color)
    {
        if (h < 4) return;
        float tipX = x + sway * w;
        using var b = new SKPathBuilder();
        b.MoveTo(new SKPoint(x - w / 2, baseY));
        b.CubicTo(new SKPoint(x - w * 0.62f, baseY - h * 0.45f), new SKPoint(tipX - w * 0.22f, baseY - h * 0.72f), new SKPoint(tipX, baseY - h));
        b.CubicTo(new SKPoint(tipX + w * 0.22f, baseY - h * 0.72f), new SKPoint(x + w * 0.62f, baseY - h * 0.45f), new SKPoint(x + w / 2, baseY));
        b.QuadTo(new SKPoint(x, baseY + w * 0.3f), new SKPoint(x - w / 2, baseY));
        b.Close();
        using var path = b.Detach();
        p.Color = color;
        c.DrawPath(path, p);
    }

    // ---------------------------------------------------------------- the speech bubble

    private static void DrawBubble(SKCanvas c, float temp, float load, float heat, float t)
    {
        string line = float.IsNaN(temp) ? "THIS IS PROBABLY FINE."
            : temp < 55 ? "THIS IS ACTUALLY FINE."
            : temp < 92 ? "THIS IS FINE."
            : "THIS IS STILL FINE.";
        string sub = $"CPU {F0(temp)}°C  ·  LOAD {F0(load)}%";
        const float size = 108, subSize = 60;

        float wMain = Label(c, line, -10000, -10000, size, SKColors.Transparent, bold: true);
        float wSub = Label(c, sub, -10000, -10000, subSize, SKColors.Transparent, bold: true);
        float cx = 1330, half = Math.Max(wMain, wSub) / 2 + 70;
        // Hot enough and the bubble trembles a little. Not the mug, though.
        float shake = heat > 0.8f ? (heat - 0.8f) * 25 : 0;
        float jx = MathF.Sin(t * 37) * shake, jy = MathF.Cos(t * 29) * shake;
        var r = new SKRect(cx - half + jx, 96 + jy, cx + half + jx, 366 + jy);

        using var fill = new SKPaint { IsAntialias = true, Color = new SKColor(0x14, 0x12, 0x18, 245) };
        using var edge = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 7, Color = Text, StrokeJoin = SKStrokeJoin.Round };
        using var b = new SKPathBuilder();
        b.MoveTo(new SKPoint(r.Left + 120, r.Bottom - 2));
        b.LineTo(new SKPoint(1030, 450));
        b.LineTo(new SKPoint(r.Left + 230, r.Bottom - 2));
        b.Close();
        using var tail = b.Detach();
        c.DrawPath(tail, fill);
        c.DrawPath(tail, edge);
        c.DrawRoundRect(r, 70, 70, fill);
        c.DrawRoundRect(r, 70, 70, edge);
        // Cover the seam where the tail meets the bubble.
        c.DrawRect(r.Left + 126, r.Bottom - 12, 98, 14, fill);

        Label(c, line, cx + jx, r.Top + 140, size, Text, SKTextAlign.Center, bold: true);
        Label(c, sub, cx + jx, r.Top + 226, subSize, Heat(temp, 40, 65, 90), SKTextAlign.Center, bold: true);
    }

    // ---------------------------------------------------------------- bottom screen: the incident report

    private static void DrawReport(SKCanvas c, DashboardState st, float temp, float load, float heat, float t)
    {
        var s = st.Now;
        const float y0 = H, L = 120, R = W - 120;

        // The fire upstairs bleeds through the ceiling.
        if (heat > 0.01f)
        {
            using var glow = new SKPaint
            {
                Shader = SKShader.CreateLinearGradient(new SKPoint(0, y0), new SKPoint(0, y0 + 500),
                    [new SKColor(0xFF, 0x5A, 0x18, (byte)(60 * heat)), SKColors.Transparent], SKShaderTileMode.Clamp),
            };
            c.DrawRect(0, y0, W, 500, glow);
        }

        using var p = new SKPaint { IsAntialias = true, Color = Hot };
        c.DrawRoundRect(new SKRect(L, y0 + 108, L + 12, y0 + 160), 4, 4, p);
        Label(c, "INCIDENT REPORT", L + 34, y0 + 156, 56, Gold, bold: true);
        Label(c, SceneClock.Now.ToString("HH:mm"), R, y0 + 156, 56, Dim, SKTextAlign.Right, bold: true);

        Label(c, Caption(temp), L, y0 + 280, 112, heat > 0.5f ? Lerp(Text, FlameCore, (heat - 0.5f) * 2) : Text, bold: true);
        Label(c, Subline(temp, load), L, y0 + 362, 58, Dim);

        // Three cards: temperature, load, package power.
        float gap = 50, cw = (R - L - 2 * gap) / 3, top = y0 + 420, bottom = y0 + 780;
        var rTemp = new SKRect(L, top, L + cw, bottom);
        var rLoad = new SKRect(L + cw + gap, top, L + 2 * cw + gap, bottom);
        var rPow = new SKRect(R - cw, top, R, bottom);

        Card(c, rTemp, "CPU TEMP");
        Value(c, F0(temp), "°C", rTemp.Left + 60, top + 270, 190, Heat(temp, 40, 65, 90));
        Label(c, "COFFEE: " + CoffeeState(temp), rTemp.Left + 60, top + 338, 50, Dim, bold: true);

        Card(c, rLoad, "CPU LOAD");
        float wv = Value(c, F0(load), "%", rLoad.Left + 60, top + 270, 190, Text);
        Spark(c, new SKRect(Math.Max(rLoad.Left + 80 + wv, rLoad.Right - 240), top + 150, rLoad.Right - 40, top + 280),
            st.CpuLoad.ToArray()[^60..], 100, Gold);
        Label(c, "CORES: " + CoreState(load), rLoad.Left + 60, top + 338, 50, Dim, bold: true);

        Card(c, rPow, "PACKAGE");
        Value(c, F0(s.CpuPower), "W", rPow.Left + 60, top + 270, 190, Text);
        Label(c, PowerState(s.CpuPower), rPow.Left + 60, top + 338, 50, Dim, bold: true);

        // Flames reach the bottom of the report once the room upstairs is well alight (behind the meter's words).
        float lit = Smooth(0.5f, 1f, heat);
        if (lit > 0.02f)
        {
            for (int i = 0; i < 16; i++)
            {
                float x = 40 + i * 145 + (i % 2) * 40;
                DrawFlame(c, p, x, 2 * H + 24, 120 * (0.6f + 0.4f * lit), 84 * lit, t, i * 1.7f);
            }
        }

        DrawFineOMeter(c, temp, L, R, y0 + 800, t);
    }

    private static void DrawFineOMeter(SKCanvas c, float temp, float l, float r, float top, float t)
    {
        Label(c, "FINE-O-METER", l, top + 56, 54, Gold, bold: true);
        Label(c, "CALIBRATED TO ONE READING", r, top + 56, 48, Dim, SKTextAlign.Right);
        var bar = new SKRect(l, top + 90, r, top + 132);
        using var p = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(l, 0), new SKPoint(r, 0),
                [Cool.WithAlpha(170), Gold.WithAlpha(190), Hot], [0, 0.45f, 1], SKShaderTileMode.Clamp),
        };
        c.DrawRoundRect(bar, 21, 21, p);
        // Every mark on the scale says the same thing.
        for (int i = 0; i < 5; i++)
        {
            float x = l + 60 + i * (r - l - 120) / 4;
            Label(c, "FINE", x, top + 214, 52, i == 4 ? Hot : Dim, SKTextAlign.Center, bold: true);
        }
        if (float.IsNaN(temp)) return;
        float frac = Math.Clamp((temp - 30) / 70f, 0, 1);
        float nx = l + 21 + frac * (r - l - 42) + MathF.Sin(t * 13) * (frac > 0.85f ? 4 : 0);
        using var needle = new SKPaint { IsAntialias = true, Color = Text };
        c.DrawRoundRect(new SKRect(nx - 6, top + 76, nx + 6, top + 146), 6, 6, needle);
        using var b = new SKPathBuilder();
        b.MoveTo(new SKPoint(nx - 20, top + 64));
        b.LineTo(new SKPoint(nx + 20, top + 64));
        b.LineTo(new SKPoint(nx, top + 90));
        b.Close();
        using var tri = b.Detach();
        c.DrawPath(tri, needle);
    }

    // ---------------------------------------------------------------- words

    private static string Caption(float temp) => float.IsNaN(temp) ? "NO TEMPERATURE READING. PROBABLY FINE."
        : temp < 45 ? "COSY. GENUINELY, ACTUALLY COSY."
        : temp < 55 ? "A PLEASANT LITTLE ROOM. NOTHING TO SEE."
        : temp < 63 ? "IS IT WARM IN HERE, OR IS IT JUST ME?"
        : temp < 71 ? "SMELLS LIKE SOMEONE IS MAKING TOAST"
        : temp < 79 ? "THE COFFEE IS RE-HEATING ITSELF. HANDY."
        : temp < 86 ? "THE WALLPAPER WAS UGLY ANYWAY"
        : temp < 92 ? "EVERYTHING IS GOING EXACTLY TO PLAN"
        : "THERMAL THROTTLING? NEVER HEARD OF IT";

    private static string Subline(float temp, float load)
    {
        if (float.IsNaN(temp)) return "THE THERMOMETER HAS LEFT THE ROOM.";
        if (temp < 55) return "NOTHING IS ON FIRE. WE CHECKED. TWICE.";
        if (!float.IsNaN(load) && load < 25) return $"AND AT ONLY {F0(load)}% LOAD. IMPRESSIVE, REALLY.";
        if (!float.IsNaN(load) && load >= 80) return "EVERY CORE IS GIVING 110%. TO BEING FINE.";
        return temp < 80 ? "THE CPU IS DOING ITS BEST. SO IS THE MUG." : "THE SMOKE DETECTOR IS ON A COFFEE BREAK.";
    }

    private static string CoffeeState(float temp) => float.IsNaN(temp) ? "UNKNOWN"
        : temp < 50 ? "LUKEWARM" : temp < 65 ? "PERFECT" : temp < 80 ? "PIPING HOT" : "BOILING";

    private static string CoreState(float load) => float.IsNaN(load) ? "UNKNOWN"
        : load < 20 ? "MOSTLY NAPPING" : load < 60 ? "KEEPING BUSY" : load < 90 ? "SWEATING" : "GIVING 110%";

    private static string PowerState(float w) => float.IsNaN(w) ? "WATTS: UNKNOWN"
        : w < 60 ? "SIPPING POWER" : w < 150 ? "QUITE TOASTY" : "SPACE HEATER MODE";

    // ---------------------------------------------------------------- maths

    private static float Smooth(float a, float b, float x)
    {
        float k = Math.Clamp((x - a) / (b - a), 0, 1);
        return k * k * (3 - 2 * k);
    }

    private static float Hash(int n)
    {
        uint h = (uint)n * 2654435761u;
        h ^= h >> 15;
        h *= 2246822519u;
        h ^= h >> 13;
        return (h & 0xFFFFFF) / (float)0x1000000;
    }
}
