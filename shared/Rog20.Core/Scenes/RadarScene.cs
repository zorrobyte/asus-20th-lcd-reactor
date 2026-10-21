using System.Diagnostics;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// A tactical radar: every component is a contact on its own bearing, and its distance from the centre is how
/// far it is from its comfortable range (centre = calm, rim = at its limit). A sweep beam lights the contacts as
/// it passes; a contacts list gives the actual values, and the status word answers "how stressed is my PC".
/// </summary>
public sealed class RadarScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    // Stress bands: below Warm is calm, Warm..Hot is busy, above Hot is near the limit.
    private const float Warm = 0.4f, HotZone = 0.7f, Core = 0.2f;

    public string Id => "radar";
    public string Name => "Radar";
    public string Description => "A sweeping radar where every component is a contact: the further from the centre, the closer it is to its limit. Values listed beside it.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 49;

    private struct Contact
    {
        public string Tag, Value, Unit, Sub;
        public float Stress; // 0..1, NaN = no reading
    }

    /// <summary>Animation state, one per target (the GPU panel and the AIO pair draw on different threads).</summary>
    private sealed class Sweep
    {
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private double _last;
        public float Beam = -MathF.PI / 2; // radians, 0 = east, clockwise on screen
        public float Time;
        public readonly List<Contact> Contacts = new(16);

        public void Tick(float peak)
        {
            double now = _sw.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(now - _last, 2.0);
            _last = now;
            Time = (float)now;
            // One turn every 4.5 s when calm, quicker as things heat up.
            Beam = (Beam + dt * MathF.Tau / 4.5f * (1 + 0.7f * peak)) % MathF.Tau;
        }
    }

    private readonly Sweep _gpu = new(), _aio = new();

    // ------------------------------------------------------------------ GPU panel
    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var sw = _gpu;
        Gather(st.Now, sw.Contacts);
        float peak = Peak(sw.Contacts, out int peakIdx, out int warm, out int hot);
        float shown = st.Ease("radarG.peak", peak);
        sw.Tick(shown);

        Background(c, W, H);
        Scope(c, st, sw, new SKPoint(580, 556), 410, "radarG", 1170);

        // Status header, right of the scope.
        const float L = 1200, R = 2180;
        var (word, col) = State(shown);
        Label(c, "SYSTEM STATUS", L, 112, 50, Gold, bold: true);
        Label(c, SceneClock.Now.ToString("HH:mm"), R, 112, 64, Text, SKTextAlign.Right, bold: true);
        Label(c, word, L - 6, 300, word.Length > 6 ? 166 : 190, col, bold: true);
        Label(c, Summary(warm, hot), L, 370, 46, Dim, bold: true);
        if (peakIdx >= 0)
        {
            var p = sw.Contacts[peakIdx];
            Label(c, "PEAK  " + p.Tag, R, 200, 48, Dim, SKTextAlign.Right, bold: true);
            Value(c, p.Value, p.Unit, R, 300, 110, StressColor(p.Stress), SKTextAlign.Right);
        }
        using (var rule = new SKPaint { Color = GoldDim, StrokeWidth = 4, IsAntialias = true })
            c.DrawLine(L, 412, R, 412, rule);

        ListGrid(c, st, sw.Contacts, new SKRect(L, 432, R, 1050), 2, "radarG");
    }

    // ------------------------------------------------------------------ AIO pair
    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var sw = _aio;
        Gather(st.Now, sw.Contacts);
        float peak = Peak(sw.Contacts, out int peakIdx, out int warm, out int hot);
        float shown = st.Ease("radarA.peak", peak);
        sw.Tick(shown);

        Background(c, W, H * 2);

        // Top screen: status on the left, the scope on the right.
        Scope(c, st, sw, new SKPoint(1580, 540), 432, "radarA", W - 24);
        var (word, col) = State(shown);
        const float L = 90;
        using (var accent = new SKPaint { Color = Gold, IsAntialias = true })
            c.DrawRoundRect(new SKRect(L, 92, L + 10, 146), 4, 4, accent);
        Label(c, "SYSTEM STATUS", L + 32, 142, 58, Gold, bold: true);
        Label(c, word, L - 8, 420, 250, col, bold: true);
        Label(c, Summary(warm, hot), L, 510, 54, Dim, bold: true);
        using (var rule = new SKPaint { Color = GoldDim, StrokeWidth = 4, IsAntialias = true })
            c.DrawLine(L, 590, 960, 590, rule);
        if (peakIdx >= 0)
        {
            var p = sw.Contacts[peakIdx];
            Label(c, "PEAK CONTACT", L, 690, 50, Dim, bold: true);
            Label(c, p.Tag, L, 880, 160, Text, bold: true);
            Value(c, p.Value, p.Unit, 960, 880, 160, StressColor(p.Stress), SKTextAlign.Right);
            Bar(c, new SKRect(L, 930, 960, 954), st.Ease("radarA.peakbar", p.Stress), StressColor(p.Stress));
        }

        // Bottom screen: every contact with its value.
        Label(c, "CONTACTS", L, H + 110, 54, Gold, bold: true);
        Label(c, SceneClock.Now.ToString("HH:mm"), W - L, H + 110, 64, Text, SKTextAlign.Right, bold: true);
        CardGrid(c, st, sw.Contacts, new SKRect(48, H + 150, W - 48, H * 2 - 40), "radarA");

    }

    // ------------------------------------------------------------------ the scope
    private static void Scope(SKCanvas c, DashboardState st, Sweep sw, SKPoint o, float r, string key, float maxRight)
    {
        var contacts = sw.Contacts;
        float Rad(float s) => r * (Core + (1 - Core) * s);

        using var p = new SKPaint { IsAntialias = true };
        using var line = new SKPaint { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round };

        // Disc and the three zones: a cool core, a gold busy band and a red band near the limit.
        p.Color = SKColors.Black.WithAlpha(150);
        c.DrawCircle(o, r, p);
        line.StrokeWidth = r - Rad(HotZone);
        line.Color = Hot.WithAlpha(15);
        c.DrawCircle(o, (r + Rad(HotZone)) / 2, line);
        line.StrokeWidth = Rad(HotZone) - Rad(Warm);
        line.Color = Gold.WithAlpha(10);
        c.DrawCircle(o, (Rad(HotZone) + Rad(Warm)) / 2, line);
        p.Color = Cool.WithAlpha(16);
        c.DrawCircle(o, Rad(Warm), p);

        // Sweep trail: a conic fade behind the beam.
        float beamDeg = sw.Beam * 180 / MathF.PI;
        const float trail = 100f / 360f;
        using (var shader = SKShader.CreateSweepGradient(o,
                   [SKColors.Transparent, SKColors.Transparent, Gold.WithAlpha(18), Gold.WithAlpha(105)],
                   [0, 1 - trail, 1 - trail * 0.35f, 1], SKMatrix.CreateRotationDegrees(beamDeg, o.X, o.Y)))
        {
            p.Shader = shader;
            c.DrawCircle(o, r, p);
            p.Shader = null;
        }

        // Range rings (dashed inside, solid rim), crosshair and bearing ticks.
        using (var dash = SKPathEffect.CreateDash([18, 16], 0))
        {
            line.PathEffect = dash;
            line.StrokeWidth = 4;
            line.Color = GoldDim;
            c.DrawCircle(o, Rad(Warm), line);
            c.DrawCircle(o, Rad(HotZone), line);
            line.PathEffect = null;
        }
        line.Color = Gold.WithAlpha(30);
        c.DrawLine(o.X - r, o.Y, o.X + r, o.Y, line);
        c.DrawLine(o.X, o.Y - r, o.X, o.Y + r, line);
        line.Color = GoldDim;
        c.DrawCircle(o, Rad(0), line);
        for (int i = 0; i < 36; i++)
        {
            float a = i * MathF.Tau / 36, len = i % 3 == 0 ? 30 : 14;
            line.Color = i % 3 == 0 ? Gold.WithAlpha(170) : GoldDim;
            float cx = MathF.Cos(a), cy = MathF.Sin(a);
            c.DrawLine(o.X + cx * (r - len), o.Y + cy * (r - len), o.X + cx * r, o.Y + cy * r, line);
        }
        line.StrokeWidth = 6;
        line.Color = Gold.WithAlpha(190);
        c.DrawCircle(o, r, line);

        // Lanes: each contact's bearing, brighter from the core out to the contact.
        int n = contacts.Count;
        Span<float> rho = stackalloc float[n];
        for (int i = 0; i < n; i++)
        {
            float a = Bearing(i, n);
            float cx = MathF.Cos(a), cy = MathF.Sin(a);
            line.StrokeWidth = 4;
            line.Color = Gold.WithAlpha(26);
            c.DrawLine(o.X + cx * Rad(0), o.Y + cy * Rad(0), o.X + cx * r, o.Y + cy * r, line);
            var k = contacts[i];
            if (float.IsNaN(k.Stress)) { rho[i] = float.NaN; continue; }
            float s = st.Ease($"{key}.c{i}", k.Stress);
            rho[i] = Rad(s);
            line.StrokeWidth = 8;
            line.Color = StressColor(s).WithAlpha(90);
            c.DrawLine(o.X + cx * Rad(0), o.Y + cy * Rad(0), o.X + cx * rho[i], o.Y + cy * rho[i], line);
        }

        // Beam: a soft wide stroke under a bright line.
        {
            float cx = MathF.Cos(sw.Beam), cy = MathF.Sin(sw.Beam);
            var tip = new SKPoint(o.X + cx * r, o.Y + cy * r);
            line.StrokeWidth = 22;
            line.Color = Gold.WithAlpha(50);
            c.DrawLine(o, tip, line);
            line.StrokeWidth = 6;
            line.Color = Lerp(Gold, SKColors.White, 0.35f);
            c.DrawLine(o, tip, line);
        }

        // Contacts: they flare as the beam passes and settle to a steady glow; contacts in the red band pulse.
        for (int i = 0; i < n; i++)
        {
            var k = contacts[i];
            float a = Bearing(i, n);
            var u = new SKPoint(MathF.Cos(a), MathF.Sin(a));
            if (float.IsNaN(rho[i]))
            {
                Tag(c, k.Tag, o, u, Rad(0) + 40, Dim.WithAlpha(150), maxRight);
                continue;
            }
            float since = ((sw.Beam - a) % MathF.Tau + MathF.Tau) % MathF.Tau; // radians since the beam passed
            float flash = MathF.Exp(-since * 1.4f);
            float s = Math.Clamp((rho[i] / r - Core) / (1 - Core), 0, 1);
            var col = StressColor(s);
            var pos = new SKPoint(o.X + u.X * rho[i], o.Y + u.Y * rho[i]);

            if (since < 0.9f)
            {
                float t = since / 0.9f;
                line.StrokeWidth = 4;
                line.Color = col.WithAlpha((byte)(200 * (1 - t)));
                c.DrawCircle(pos, 22 + 60 * t, line);
            }
            if (s >= HotZone)
            {
                float t = (sw.Time * 0.9f + i * 0.13f) % 1;
                line.StrokeWidth = 5;
                line.Color = Hot.WithAlpha((byte)(170 * (1 - t)));
                c.DrawCircle(pos, 26 + 50 * t, line);
            }
            p.Color = col.WithAlpha((byte)(40 + 80 * flash));
            c.DrawCircle(pos, 30 + 10 * flash, p);
            p.Color = Lerp(col, SKColors.White, 0.45f * flash);
            c.DrawCircle(pos, 15 + 4 * flash, p);

            var tagCol = s >= HotZone ? col : Lerp(Lerp(Dim, Text, 0.5f), Text, flash);
            Tag(c, k.Tag, o, u, rho[i] + 44, tagCol, maxRight);
        }

        // Hub
        p.Color = Gold;
        c.DrawCircle(o, 9, p);
    }

    /// <summary>A contact's name just beyond it on its bearing, aligned away from the centre.</summary>
    private static void Tag(SKCanvas c, string text, SKPoint o, SKPoint u, float dist, SKColor col, float maxRight)
    {
        float x = o.X + u.X * dist, y = o.Y + u.Y * dist;
        const float size = 46;
        var align = u.X > 0.45f ? SKTextAlign.Left : u.X < -0.45f ? SKTextAlign.Right : SKTextAlign.Center;
        float baseline = align != SKTextAlign.Center ? y + 16 : u.Y < 0 ? y : y + 34;
        // A dark backing keeps the name legible where it crosses rings, lanes or the rim.
        float w = Label(c, text, -9999, -9999, size, SKColors.Transparent, bold: true);
        float left = align switch { SKTextAlign.Left => x, SKTextAlign.Right => x - w, _ => x - w / 2 };
        left = Math.Clamp(left, 24, Math.Max(24, maxRight - w));
        using (var back = new SKPaint { Color = Bg.WithAlpha(190), IsAntialias = true })
            c.DrawRoundRect(new SKRect(left - 8, baseline - 40, left + w + 8, baseline + 8), 10, 10, back);
        Label(c, text, left, baseline, size, col, SKTextAlign.Left, bold: true);
    }

    /// <summary>Evenly spread bearings, starting half a step clockwise of north so no contact sits on the axis.</summary>
    private static float Bearing(int i, int n) => -MathF.PI / 2 + (i + 0.5f) * MathF.Tau / Math.Max(n, 1);

    // ------------------------------------------------------------------ contacts list
    private static void ListGrid(SKCanvas c, DashboardState st, List<Contact> contacts, SKRect area, int cols,
        string key)
    {
        int n = contacts.Count, rows = Math.Max(1, (n + cols - 1) / cols);
        const float gap = 28;
        float cw = (area.Width - gap * (cols - 1)) / cols;
        float ch = area.Height / rows;
        using var dot = new SKPaint { IsAntialias = true };
        for (int i = 0; i < n; i++)
        {
            var k = contacts[i];
            // Column-major, so the list reads down.
            int col = i / rows, row = i % rows;
            float x = area.Left + col * (cw + gap), y = area.Top + row * ch;
            bool ok = !float.IsNaN(k.Stress);
            float s = ok ? st.Ease($"{key}.l{i}", k.Stress) : 0;
            var sc = ok ? StressColor(s) : Dim;
            {
                float mid = y + ch * 0.5f;
                dot.Color = sc;
                c.DrawCircle(x + 14, mid - 14, 12, dot);
                Label(c, k.Tag, x + 42, mid + 4, 50, ok ? Text : Dim, bold: true);
                Value(c, k.Value, k.Unit, x + cw, mid + 6, 76, ok && s >= HotZone ? sc : Text, SKTextAlign.Right);
                Bar(c, new SKRect(x, mid + 26, x + cw, mid + 38), s, sc);
            }
        }
    }

    /// <summary>
    /// Contact cards in full rows: two rows for up to ten contacts, three beyond that. The contacts are spread
    /// as evenly as possible and each row's cards widen to fill it, so the grid never has holes.
    /// </summary>
    private static void CardGrid(SKCanvas c, DashboardState st, List<Contact> contacts, SKRect area, string key)
    {
        int n = contacts.Count;
        if (n == 0) return;
        int rows = n <= 10 ? 2 : 3;
        const float gap = 28;
        float ch = (area.Height - gap * (rows - 1)) / rows;
        bool tall = ch > 360; // tall cards stack the secondary reading under the name
        using var dot = new SKPaint { IsAntialias = true };
        int i = 0;
        for (int row = 0; row < rows; row++)
        {
            int inRow = n / rows + (row < n % rows ? 1 : 0);
            float cw = (area.Width - gap * (inRow - 1)) / inRow;
            float y = area.Top + row * (ch + gap);
            for (int j = 0; j < inRow; j++, i++)
            {
                var k = contacts[i];
                bool ok = !float.IsNaN(k.Stress);
                float s = ok ? st.Ease($"{key}.l{i}", k.Stress) : 0;
                var sc = ok ? StressColor(s) : Dim;
                float x = area.Left + j * (cw + gap);
                var r = new SKRect(x, y, x + cw, y + ch);
                Card(c, r);
                dot.Color = sc;
                c.DrawRoundRect(new SKRect(r.Left + 36, r.Top + 40, r.Left + 46, r.Top + 94), 4, 4, dot);
                Label(c, k.Tag, r.Left + 64, r.Top + 90, 60, ok ? Text : Dim, bold: true);
                if (k.Sub.Length > 0)
                {
                    if (tall) Label(c, k.Sub, r.Left + 38, r.Top + 160, 48, Dim, bold: true);
                    else Label(c, k.Sub, r.Right - 36, r.Top + 90, 46, Dim, SKTextAlign.Right, bold: true);
                }
                // The value takes the room it has, shrinking only if a long reading would overflow the card.
                float size = tall ? 150 : 120, avail = cw - 72;
                float w = Value(c, k.Value, k.Unit, -9999, -9999, size, SKColors.Transparent);
                if (w > avail) size *= avail / w;
                Value(c, k.Value, k.Unit, r.Left + 36, r.Bottom - (tall ? 84 : 74), size, ok && s >= HotZone ? sc : Text);
                Bar(c, new SKRect(r.Left + 36, r.Bottom - 50, r.Right - 36, r.Bottom - 32), s, sc);
            }
        }
    }

    // ------------------------------------------------------------------ data
    /// <summary>One contact per component; stress 0 = comfortably calm, 1 = at its limit.</summary>
    private static void Gather(Snapshot s, List<Contact> list)
    {
        list.Clear();
        // Being busy can at most fill the warm band; only heat (or a failure) reaches the red band.
        const float busy = 0.65f;

        list.Add(new Contact
        {
            Tag = "CPU", Value = F0(s.CpuTemp), Unit = "°C", Sub = "LOAD " + F0(s.CpuLoad) + "%",
            Stress = Max(N(s.CpuTemp, 45, 95), N(s.CpuLoad, 0, 100) * busy),
        });
        list.Add(new Contact
        {
            Tag = "GPU", Value = F0(s.GpuTemp), Unit = "°C", Sub = F0(s.GpuPower) + " W",
            Stress = Max(Max(N(s.GpuTemp, 40, 90), N(s.GpuLoad, 0, 100) * busy), N(s.GpuPower, 0, 600) * busy),
        });
        list.Add(new Contact
        {
            Tag = "GPU MEM", Value = F0(s.GpuMemJunction), Unit = "°C", Sub = "VRAM " + F1(s.VramUsedMb / 1024f) + " GB",
            Stress = Max(N(s.GpuMemJunction, 50, 105), N(s.VramUsedMb / s.VramTotalMb, 0, 1) * busy),
        });
        list.Add(new Contact
        {
            Tag = "RAM", Value = F0(s.DimmMax), Unit = "°C", Sub = "USED " + F1(s.RamUsedGb) + " GB",
            Stress = Max(N(s.DimmMax, 35, 75), N(s.RamUsedGb / s.RamTotalGb, 0, 1) * busy),
        });
        for (int i = 0; i < s.Drives.Count && i < 4; i++)
        {
            var d = s.Drives[i];
            list.Add(new Contact
            {
                Tag = s.Drives.Count > 1 ? $"SSD{i + 1}" : "SSD", Value = F0(d.Temp), Unit = "°C", Sub = Model(d.Name),
                Stress = N(d.Temp, 35, 80),
            });
        }
        list.Add(new Contact
        {
            Tag = "PUMP", Value = F0(s.PumpRpm), Unit = "RPM", Sub = "",
            // A stopped pump is the one reading worth an alarm.
            Stress = float.IsNaN(s.PumpRpm) ? float.NaN : s.PumpRpm < 300 ? 1 : N(s.PumpRpm, 2000, 4800) * busy,
        });
        float fan = s.RadiatorFans.Length > 0 ? s.RadiatorFans.Max() : float.NaN;
        float gpuFan = s.GpuFans.Length > 0 ? s.GpuFans.Max() : float.NaN;
        list.Add(new Contact
        {
            Tag = "FANS", Value = F0(fan), Unit = "RPM", Sub = float.IsNaN(gpuFan) ? "" : "GPU " + F0(gpuFan),
            Stress = Max(N(fan, 300, 2400), N(gpuFan, 0, 3200)) * busy,
        });
        var (dv, du) = Rate(s.NetDown);
        var (uv, uu) = Rate(s.NetUp);
        float net = (float.IsNaN(s.NetDown) ? 0 : s.NetDown) + (float.IsNaN(s.NetUp) ? 0 : s.NetUp);
        list.Add(new Contact
        {
            Tag = "NET", Value = dv, Unit = du, Sub = "UP " + uv + " " + uu,
            Stress = float.IsNaN(s.NetDown) && float.IsNaN(s.NetUp) ? float.NaN : MathF.Sqrt(Math.Clamp(net / 2.5e8f, 0, 1)) * busy,
        });
    }

    private static float Peak(List<Contact> list, out int idx, out int warm, out int hot)
    {
        float peak = 0;
        idx = -1; warm = 0; hot = 0;
        for (int i = 0; i < list.Count; i++)
        {
            float s = list[i].Stress;
            if (float.IsNaN(s)) continue;
            if (s >= HotZone) hot++;
            else if (s >= Warm) warm++;
            if (idx < 0 || s > peak) { peak = s; idx = i; }
        }
        return peak;
    }

    private static (string, SKColor) State(float peak) => peak switch
    {
        < Warm => ("CALM", Cool),
        < HotZone => ("ACTIVE", Gold),
        < 0.9f => ("HOT", Lerp(Gold, Hot, 0.55f)),
        _ => ("CRITICAL", Hot),
    };

    private static string Summary(int warm, int hot) =>
        warm == 0 && hot == 0 ? "ALL CONTACTS NOMINAL"
        : hot == 0 ? $"{warm} BUSY  ·  NONE HOT"
        : $"{hot} HOT  ·  {warm} BUSY";

    private static SKColor StressColor(float s) => Heat(s, 0.1f, 0.45f, 0.85f);

    private static float N(float v, float lo, float hi) =>
        float.IsNaN(v) || float.IsInfinity(v) ? float.NaN : Math.Clamp((v - lo) / (hi - lo), 0, 1);

    private static float Max(float a, float b) => float.IsNaN(a) ? b : float.IsNaN(b) ? a : Math.Max(a, b);

    /// <summary>"Samsung SSD 990 PRO 2TB" -> "990 PRO".</summary>
    private static string Model(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        words.RemoveAll(w => w.EndsWith("TB", StringComparison.OrdinalIgnoreCase) || w.EndsWith("GB", StringComparison.OrdinalIgnoreCase)
                             || w.Equals("SSD", StringComparison.OrdinalIgnoreCase));
        string[] vendors = ["Samsung", "WD_BLACK", "WDC", "WD", "Crucial", "Kingston", "Sabrent", "Corsair", "Seagate", "SK", "hynix"];
        words.RemoveAll(w => vendors.Contains(w, StringComparer.OrdinalIgnoreCase));
        var t = string.Join(' ', words).ToUpperInvariant();
        return t.Length > 12 ? t[..12] : t;
    }
}
