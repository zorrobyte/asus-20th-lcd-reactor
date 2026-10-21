using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Meme: the CPU as a stock. The top AIO screen is a trading terminal for $CPU, whose "price" is CPU load × clock
/// (GHz), drawn as live candlesticks (one every 5 s, from the scene's own short OHLC history) over package power as
/// "volume". The bottom screen gives the verdict, STONKS or NOT STONKS, from the price's move over the last 15 s (with
/// hysteresis so it doesn't flicker), over a hand-drawn zig-zag arrow, beside analyst ratings made from load, temperature
/// and clock, a market cap of cores × GHz, and a ticker tape of $CPU, $RAM, $NET, $HEAT and $WATT.
/// </summary>
public sealed class MemeStonksScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>Seconds per candle.</summary>
    private const float Period = 5f;

    /// <summary>Candles kept (more than the chart shows) and candles shown.</summary>
    private const int Capacity = 64, Visible = 34;

    /// <summary>Candles back the verdict compares against (3 × 5 s = 15 s).</summary>
    private const int Lookback = 3;

    private static readonly SKColor Up = new(0x34, 0xE0, 0x8A);
    private static readonly SKColor Down = Hot;

    public string Id => "meme-stonks";
    public string Name => "Stonks";
    public string Description => "Your CPU as a hot stock: live $CPU candlesticks of load × clock, analyst ratings, a market cap of cores × GHz, a ticker tape, and a giant STONKS or NOT STONKS verdict. Not financial advice.";
    public SceneTargets Targets => SceneTargets.Aio;
    public int Order => 95;

    private readonly Market _aio = new();

    // ---------------------------------------------------------------- per-target state

    private struct Candle
    {
        public float Open, High, Low, Close, VolSum;
        public int VolN;
        public readonly float Volume => VolN > 0 ? VolSum / VolN : float.NaN;
    }

    private sealed class Market
    {
        public readonly AnimClock Clock = new();
        public readonly Candle[] Candles = new Candle[Capacity];
        public int Head = -1, Count;
        public float NextAt;

        public bool Stonks = true;
        public float FlipAt = -10;
        public float Lo = float.NaN, Hi = float.NaN;
        public float TapeScroll, TapeWidth;

        /// <summary>Ticker values at the last candle close, for the tape's up/down arrows.</summary>
        public float[] Ref = [];

        /// <summary>Adds a price sample; returns how far (0..1) the forming candle is through its period.</summary>
        public float Update(float price, float volume, float[] tape)
        {
            Clock.Tick();
            if (Head < 0)
            {
                Backfill();
                Open(price);
                NextAt = Clock.Time + Period;
                Ref = (float[])tape.Clone();
            }
            while (Clock.Time >= NextAt)
            {
                Open(float.IsNaN(Candles[Head].Close) ? price : Candles[Head].Close);
                NextAt += Period;
                Ref = (float[])tape.Clone();
                if (Clock.Time - NextAt > Period * 4) NextAt = Clock.Time + Period; // resumed after a pause
            }
            Sample(price, volume);
            if (Ref.Length != tape.Length) Ref = (float[])tape.Clone();
            return Math.Clamp(1 - (NextAt - Clock.Time) / Period, 0, 1);
        }

        private void Open(float price)
        {
            Head = (Head + 1) % Capacity;
            Candles[Head] = new Candle { Open = price, High = price, Low = price, Close = price };
            Count = Math.Min(Count + 1, Capacity);
        }

        private void Sample(float price, float volume)
        {
            ref var k = ref Candles[Head];
            if (float.IsNaN(price)) return;
            if (float.IsNaN(k.Open)) k = new Candle { Open = price, High = price, Low = price };
            k.Close = price;
            k.High = Math.Max(k.High, price);
            k.Low = Math.Min(k.Low, price);
            if (!float.IsNaN(volume)) { k.VolSum += volume; k.VolN++; }
        }

        /// <summary>Candle <paramref name="age"/> (0 = the forming one), or null if there is none yet.</summary>
        public Candle? At(int age) => age >= Count ? null : Candles[((Head - age) % Capacity + Capacity) % Capacity];

        /// <summary>Under ROG20_DEMO the synthetic sensors have a past, so the preview shows a full chart.</summary>
        private void Backfill()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROG20_DEMO"))) return;
            for (int k = Capacity - 1; k >= 1; k--)
            {
                bool first = true;
                for (float t = 0; t < Period; t += 0.5f)
                {
                    var s = DemoData.Snapshot(-k * Period + t);
                    float p = Price(s);
                    if (first) { Open(p); first = false; }
                    Sample(p, s.CpuPower);
                }
            }
        }
    }

    /// <summary>The $CPU share price: load (%) × clock (GHz). Both real, both meaningless as money.</summary>
    private static float Price(Snapshot s) => s.CpuLoad * (s.CpuClock / 1000f);

    // ---------------------------------------------------------------- layout

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        float price = Price(s);
        float[] tape = [price, s.RamUsedGb, s.NetDown, s.CpuTemp, s.CpuPower];
        var m = _aio;
        float frac = m.Update(price, s.CpuPower, tape);
        float t = m.Clock.Time;

        // Move over the last 15 s decides the verdict; ±2 % hysteresis keeps it from flickering.
        float refPrice = m.At(Lookback)?.Close ?? float.NaN;
        float move = float.IsNaN(price) || float.IsNaN(refPrice) || refPrice < 1 ? float.NaN : (price - refPrice) / refPrice * 100;
        if (!float.IsNaN(move) && (m.Stonks ? move < -2 : move > 2))
        {
            m.Stonks = !m.Stonks;
            m.FlipAt = t;
        }

        Background(c, W, H * 2);
        Terminal(c, s, m, frac, price, move, t);
        Verdict(c, m, move, t);
        Analysts(c, s, new SKRect(1460, H + 40, 2200, H + 620));
        MarketCap(c, s, price, new SKRect(1460, H + 645, 2200, H + 860));
        Tape(c, m, tape, H + 880);
        Label(c, "NOT FINANCIAL ADVICE  ·  PAST PERFORMANCE IS JUST TASK MANAGER", W / 2f, H + 1050, 44, Dim.WithAlpha(150), SKTextAlign.Center);
    }

    // ---------------------------------------------------------------- top screen: the terminal

    private void Terminal(SKCanvas c, Snapshot s, Market m, float frac, float price, float move, float t)
    {
        // Header: ticker, company, price and change.
        float x = 60;
        x += Label(c, "$CPU", x, 150, 120, Gold, bold: true) + 34;
        Label(c, "ROG SILICON CORP.", x, 100, 48, Text, bold: true);
        Label(c, "PRICE = LOAD × GHZ  ·  5 S CANDLES", x, 152, 44, Dim);

        bool up = float.IsNaN(move) ? m.Stonks : move >= 0;
        var col = up ? Up : Down;
        float pw = Label(c, float.IsNaN(price) ? "--" : price.ToString("0.00"), 2180, 150, 120, Text, SKTextAlign.Right, bold: true);
        float cx = 2180 - pw - 40;
        string chg = float.IsNaN(move) ? "--" : (move >= 0 ? "+" : "") + move.ToString("0.0") + "%";
        float cw = Label(c, chg, cx, 112, 64, col, SKTextAlign.Right, bold: true);
        Triangle(c, cx - cw - 34, 92, 22, up, col);
        Label(c, "15 S", cx, 158, 44, Dim, SKTextAlign.Right);

        var card = new SKRect(40, 196, 2200, 1044);
        Card(c, card);
        Chart(c, m, frac, price, t, new SKRect(90, 290, 1960, 800), new SKRect(90, 840, 1960, 1004));
    }

    private static void Chart(SKCanvas c, Market m, float frac, float price, float t, SKRect plot, SKRect vol)
    {
        float slot = plot.Width / Visible;

        // Price range of the visible candles, eased so the chart breathes instead of jumping.
        float lo = float.MaxValue, hi = float.MinValue, vmax = 1;
        for (int age = 0; age <= Visible; age++)
        {
            if (m.At(age) is not { } k || float.IsNaN(k.Open)) continue;
            lo = Math.Min(lo, k.Low);
            hi = Math.Max(hi, k.High);
            if (!float.IsNaN(k.Volume)) vmax = Math.Max(vmax, k.Volume);
        }
        if (lo > hi) { lo = 0; hi = 100; }
        float pad = Math.Max(4, (hi - lo) * 0.12f);
        lo = Math.Max(0, lo - pad);
        hi += pad;
        float e = 1 - MathF.Exp(-m.Clock.Dt * 3);
        m.Lo = float.IsNaN(m.Lo) ? lo : m.Lo + (lo - m.Lo) * e;
        m.Hi = float.IsNaN(m.Hi) ? hi : m.Hi + (hi - m.Hi) * e;
        float Y(float v) => plot.Bottom - (v - m.Lo) / Math.Max(1, m.Hi - m.Lo) * plot.Height;

        // Grid with price labels on the right.
        float step = NiceStep((m.Hi - m.Lo) / 4);
        using (var grid = new SKPaint { Color = Track, StrokeWidth = 4, IsAntialias = true, PathEffect = SKPathEffect.CreateDash([4, 16], 0) })
        {
            for (float g = MathF.Ceiling(m.Lo / step) * step; g <= m.Hi; g += step)
            {
                float y = Y(g);
                if (y < plot.Top - 10 || y > plot.Bottom + 10) continue;
                c.DrawLine(plot.Left, y, plot.Right, y, grid);
                if (!float.IsNaN(price) && MathF.Abs(y - Math.Clamp(Y(price), plot.Top, plot.Bottom)) < 60) continue; // under the price tag
                Label(c, g.ToString("0"), 2160, y + 16, 44, Dim, SKTextAlign.Right);
            }
        }
        Label(c, "VOLUME (CPU W)", vol.Left, vol.Top + 4, 44, Dim);

        // "LIVE" badge, blinking.
        using (var dot = new SKPaint { Color = Down.WithAlpha((byte)(120 + 135 * (0.5f + 0.5f * MathF.Sin(t * 5)))), IsAntialias = true })
            c.DrawCircle(plot.Left + 16, 252, 14, dot);
        Label(c, "LIVE", plot.Left + 46, 268, 44, Text, bold: true);
        Label(c, "1 CANDLE = 5 S", plot.Right, 268, 44, Dim, SKTextAlign.Right);

        // Candles slide left as the forming one fills; older ones fade out.
        c.Save();
        c.ClipRect(new SKRect(plot.Left, plot.Top - 40, plot.Right, vol.Bottom));
        using var p = new SKPaint { IsAntialias = true };
        for (int age = 0; age <= Visible + 1; age++)
        {
            if (m.At(age) is not { } k || float.IsNaN(k.Open)) break;
            float cx = plot.Right - slot * (age + frac * 0.999f + 0.5f);
            if (cx < plot.Left - slot) break;
            bool up = k.Close >= k.Open;
            float fade = Math.Clamp((cx - plot.Left) / (plot.Width * 0.3f), 0.25f, 1);
            var col = (up ? Up : Down).WithAlpha((byte)(255 * fade));
            p.Color = col;
            float bw = slot * 0.62f;
            c.DrawRect(new SKRect(cx - 3, Y(k.High), cx + 3, Y(k.Low)), p);
            float y0 = Y(Math.Max(k.Open, k.Close)), y1 = Y(Math.Min(k.Open, k.Close));
            if (y1 - y0 < 6) { y0 = (y0 + y1) / 2 - 3; y1 = y0 + 6; }
            var body = new SKRect(cx - bw / 2, y0, cx + bw / 2, y1);
            if (up)
            {
                // Hollow green candles, solid red ones: less lit area on the OLED.
                p.Color = CardFill;
                c.DrawRect(body, p);
                p.Color = col;
                using var edge = new SKPaint { Color = col, IsStroke = true, StrokeWidth = 5, IsAntialias = true };
                c.DrawRect(body, edge);
            }
            else c.DrawRect(body, p);

            if (!float.IsNaN(k.Volume))
            {
                float vh = k.Volume / vmax * vol.Height * 0.72f;
                p.Color = (up ? Up : Down).WithAlpha((byte)(80 * fade));
                c.DrawRect(new SKRect(cx - bw / 2, vol.Bottom - vh, cx + bw / 2, vol.Bottom), p);
            }
        }
        c.Restore();

        // Last-price line and tag.
        if (!float.IsNaN(price))
        {
            float y = Math.Clamp(Y(price), plot.Top, plot.Bottom);
            bool up = (m.At(0)?.Open ?? price) <= price;
            var col = up ? Up : Down;
            using var line = new SKPaint { Color = col.WithAlpha(150), StrokeWidth = 4, IsAntialias = true, PathEffect = SKPathEffect.CreateDash([16, 12], -t * 40) };
            c.DrawLine(plot.Left, y, plot.Right + 20, y, line);
            using var tag = new SKPaint { Color = col, IsAntialias = true };
            var r = new SKRect(plot.Right + 24, y - 34, 2180, y + 34);
            c.DrawRoundRect(r, 12, 12, tag);
            Label(c, price.ToString("0"), r.MidX, y + 17, 48, Bg, SKTextAlign.Center, bold: true);
        }
    }

    private static float NiceStep(float raw)
    {
        if (raw <= 0 || float.IsNaN(raw)) return 10;
        float mag = MathF.Pow(10, MathF.Floor(MathF.Log10(raw)));
        float n = raw / mag;
        return (n < 1.5f ? 1 : n < 3.5f ? 2 : n < 7.5f ? 5 : 10) * mag;
    }

    // ---------------------------------------------------------------- bottom screen: the verdict

    private static readonly string[] UpLines = ["NUMBER GO UP", "TO THE MOON (THERMALLY)", "DIAMOND CORES", "BUY HIGH, RENDER HIGHER", "THIS IS FINE. THIS IS GREAT."];
    private static readonly string[] DownLines = ["NUMBER GO DOWN", "BUY THE DIP", "PAPER-HANDED CORES", "IDLE IS A STRATEGY", "HAVE YOU TRIED OPENING CHROME?"];

    /// <summary>Normalised zig-zag of the arrow, rising left to right (y = 0 at the top).</summary>
    private static readonly SKPoint[] Zig =
    [
        new(0.00f, 0.95f), new(0.17f, 0.62f), new(0.29f, 0.76f), new(0.47f, 0.40f),
        new(0.58f, 0.54f), new(0.80f, 0.12f),
    ];

    private static void Verdict(SKCanvas c, Market m, float move, float t)
    {
        bool up = m.Stonks;
        var col = up ? Up : Down;
        var area = new SKRect(80, H + 70, 1380, H + 820);
        float since = t - m.FlipAt;

        // The arrow: drawn in after each flip, then a bright pulse runs along it.
        var pts = Zig.Select(q => new SKPoint(area.Left + q.X * area.Width,
            area.Top + (up ? q.Y : 1 - q.Y) * area.Height)).ToArray();
        float len = 0;
        for (int i = 1; i < pts.Length; i++) len += SKPoint.Distance(pts[i - 1], pts[i]);
        float reveal = Math.Clamp(since / 1.1f, 0, 1);
        reveal = 1 - (1 - reveal) * (1 - reveal);
        var pb = new SKPathBuilder();
        pb.MoveTo(pts[0]);
        for (int i = 1; i < pts.Length; i++) pb.LineTo(pts[i]);
        using var path = pb.Detach();
        using (var glow = new SKPaint
        {
            Color = col.WithAlpha(60), IsStroke = true, StrokeWidth = 70, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round,
            StrokeCap = SKStrokeCap.Round, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 24),
            PathEffect = SKPathEffect.CreateDash([len * reveal + 0.1f, len + 1], 0),
        })
            c.DrawPath(path, glow);
        using (var stroke = new SKPaint
        {
            Color = col.WithAlpha(150), IsStroke = true, StrokeWidth = 30, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round,
            StrokeCap = SKStrokeCap.Round, PathEffect = SKPathEffect.CreateDash([len * reveal + 0.1f, len + 1], 0),
        })
            c.DrawPath(path, stroke);

        // Arrowhead at the end of the last segment.
        if (reveal >= 0.999f)
        {
            var a = pts[^2];
            var b = pts[^1];
            float ang = MathF.Atan2(b.Y - a.Y, b.X - a.X);
            var tip = new SKPoint(b.X + MathF.Cos(ang) * 70, b.Y + MathF.Sin(ang) * 70);
            var hb = new SKPathBuilder();
            hb.MoveTo(tip);
            hb.LineTo(b.X + MathF.Cos(ang + 2.2f) * 80, b.Y + MathF.Sin(ang + 2.2f) * 80);
            hb.LineTo(b.X + MathF.Cos(ang - 2.2f) * 80, b.Y + MathF.Sin(ang - 2.2f) * 80);
            hb.Close();
            using var head = hb.Detach();
            using var hp = new SKPaint { Color = col.WithAlpha(200), IsAntialias = true };
            c.DrawPath(head, hp);

            // Pulse travelling along the line.
            float d = (t * 900) % (len * 1.4f);
            if (d < len && PointAt(pts, d) is var q)
            {
                using var dot = new SKPaint { Color = col, IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10) };
                c.DrawCircle(q, 26, dot);
                dot.MaskFilter = null;
                dot.Color = Text;
                c.DrawCircle(q, 10, dot);
            }
        }

        // The word, with a little pop on each flip.
        float pop = since < 0.5f ? 1 + 0.18f * MathF.Sin(since / 0.5f * MathF.PI) : 1;
        float cx = area.MidX, by = H + 560;
        c.Save();
        c.Scale(pop, pop, cx, by - 110);
        if (!up) Label(c, "NOT", cx, by - 270, 180, Down, SKTextAlign.Center, bold: true);
        Label(c, "STONKS", cx, by, 340, Text, SKTextAlign.Center, bold: true);
        c.Restore();

        // A caption that changes every few seconds, and the actual numbers behind the verdict.
        var lines = up ? UpLines : DownLines;
        string cap = lines[(int)(Math.Max(0, t) / 6) % lines.Length];
        Label(c, cap, cx, H + 690, 72, Gold, SKTextAlign.Center, bold: true);
        string why = float.IsNaN(move) ? "$CPU  --  OVER 15 S" : $"$CPU  {(move >= 0 ? "+" : "")}{move:0.0}%  OVER 15 S";
        Label(c, why, cx, H + 790, 52, Dim, SKTextAlign.Center);
    }

    private static SKPoint PointAt(SKPoint[] pts, float d)
    {
        for (int i = 1; i < pts.Length; i++)
        {
            float seg = SKPoint.Distance(pts[i - 1], pts[i]);
            if (d <= seg)
            {
                float k = seg > 0 ? d / seg : 0;
                return new SKPoint(pts[i - 1].X + (pts[i].X - pts[i - 1].X) * k, pts[i - 1].Y + (pts[i].Y - pts[i - 1].Y) * k);
            }
            d -= seg;
        }
        return pts[^1];
    }

    // ---------------------------------------------------------------- analysts and market cap

    private static void Analysts(SKCanvas c, Snapshot s, SKRect r)
    {
        Card(c, r, "ANALYST RATINGS");
        int threads = s.CoreLoads.Length > 0 ? s.CoreLoads.Length : 32;
        int napping = s.CoreLoads.Count(v => !float.IsNaN(v) && v < 10);

        var rows = new (string Rating, SKColor Color, string Why)[3];
        rows[0] = float.IsNaN(s.CpuLoad) ? ("NO RATING", Dim, "LOAD --")
            : s.CpuLoad >= 60 ? ("STRONG BUY", Up, $"{threads} THREADS GO BRRR")
            : s.CpuLoad >= 25 ? ("BUY", Up, $"{threads} THREADS, SOME WORKING")
            : ("HOLD", Gold, $"{napping} OF {threads} THREADS NAPPING");
        rows[1] = float.IsNaN(s.CpuTemp) ? ("NO RATING", Dim, "TEMP --")
            : s.CpuTemp >= 85 ? ("SELL", Down, $"{F0(s.CpuTemp)}°C, TOO HOT TO HOLD")
            : s.CpuTemp >= 70 ? ("OVERWEIGHT", Gold, $"{F0(s.CpuTemp)}°C, RUNNING WARM")
            : ("BUY", Up, $"{F0(s.CpuTemp)}°C, COOL HEAD");
        rows[2] = float.IsNaN(s.CpuClock) ? ("NO RATING", Dim, "CLOCK --")
            : s.CpuClock >= 5000 ? ("STRONG BUY", Up, $"{s.CpuClock / 1000:0.00} GHZ OF HUSTLE")
            : ("UNDERPERFORM", Down, $"{s.CpuClock / 1000:0.00} GHZ, NOT EVEN TRYING");

        for (int i = 0; i < rows.Length; i++)
        {
            float y = r.Top + 190 + i * 142;
            using var pip = new SKPaint { Color = rows[i].Color, IsAntialias = true };
            c.DrawCircle(r.Left + 52, y - 22, 12, pip);
            Label(c, rows[i].Rating, r.Left + 84, y, 64, rows[i].Color, bold: true);
            Label(c, rows[i].Why, r.Left + 84, y + 56, 44, Dim);
        }
    }

    private static void MarketCap(SKCanvas c, Snapshot s, float price, SKRect r)
    {
        Card(c, r);
        int cores = s.CoreLoads.Length > 0 ? (s.CoreLoads.Length + 1) / 2 : 16;
        float ghz = s.CpuClock / 1000f;
        Label(c, "MARKET CAP", r.Left + 40, r.Top + 70, 44, Dim);
        string cap = float.IsNaN(ghz) ? "--" : $"${cores * ghz:0.0}B";
        Label(c, cap, r.Right - 40, r.Top + 76, 72, Gold, SKTextAlign.Right, bold: true);
        Label(c, $"{cores} CORES × {(float.IsNaN(ghz) ? "--" : ghz.ToString("0.00"))} GHZ × VIBES", r.Left + 40, r.Top + 134, 44, Text);
        // P/E: price over temperature. It means nothing; that's the point.
        string pe = float.IsNaN(price) || float.IsNaN(s.CpuTemp) || s.CpuTemp < 1 ? "--" : (price / s.CpuTemp).ToString("0.00");
        Label(c, $"P/E {pe}  (PRICE / °C)", r.Left + 40, r.Top + 190, 44, Dim);
    }

    // ---------------------------------------------------------------- ticker tape

    private static void Tape(SKCanvas c, Market m, float[] tape, float top)
    {
        var band = new SKRect(0, top, W, top + 100);
        using (var bg = new SKPaint { Color = CardFill, IsAntialias = true })
            c.DrawRect(band, bg);
        using (var edge = new SKPaint { Color = GoldDim, StrokeWidth = 4 })
        {
            c.DrawLine(0, band.Top, W, band.Top, edge);
            c.DrawLine(0, band.Bottom, W, band.Bottom, edge);
        }

        var (netV, netU) = Rate(tape[2]);
        string[] names = ["$CPU", "$RAM", "$NET", "$HEAT", "$WATT"];
        string[] vals =
        [
            float.IsNaN(tape[0]) ? "--" : tape[0].ToString("0.00"),
            F1(tape[1]) + " GB",
            netV + " " + netU,
            F0(tape[3]) + "°C",
            F0(tape[4]) + " W",
        ];

        m.TapeScroll += m.Clock.Dt * 160;
        if (m.TapeWidth > 0) m.TapeScroll %= m.TapeWidth;
        float baseY = band.MidY + 18;
        float x = -m.TapeScroll, start = x;
        c.Save();
        c.ClipRect(band);
        for (int pass = 0; pass < 8 && x < W; pass++)
        {
            for (int i = 0; i < names.Length; i++)
            {
                float d = i < m.Ref.Length ? tape[i] - m.Ref[i] : float.NaN;
                bool up = !(d < 0);
                var col = float.IsNaN(d) ? Dim : up ? Up : Down;
                x += Label(c, names[i], x, baseY, 52, Gold, bold: true) + 18;
                x += Label(c, vals[i], x, baseY, 52, Text) + 30;
                Triangle(c, x, baseY - 18, 16, up, col);
                x += 90;
            }
            if (pass == 0) m.TapeWidth = x - start;
        }
        c.Restore();
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>A small filled up or down triangle centred at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private static void Triangle(SKCanvas c, float x, float y, float size, bool up, SKColor color)
    {
        var b = new SKPathBuilder();
        float d = up ? -1 : 1;
        b.MoveTo(x, y + d * size);
        b.LineTo(x + size, y - d * size * 0.7f);
        b.LineTo(x - size, y - d * size * 0.7f);
        b.Close();
        using var path = b.Detach();
        using var p = new SKPaint { Color = color, IsAntialias = true };
        c.DrawPath(path, p);
    }
}
