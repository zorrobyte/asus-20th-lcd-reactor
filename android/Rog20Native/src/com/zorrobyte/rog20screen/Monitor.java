package com.zorrobyte.rog20screen;

import static com.zorrobyte.rog20screen.Gfx.*;

import android.graphics.Canvas;
import java.time.LocalDateTime;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.regex.Pattern;

/**
 * The system monitor scene, a port of shared/Rog20.Core/Panels.cs (Gpu, CpuHalf, SystemHalf) with the same
 * layout coordinates. Every panel is 2240x1080; the AIO pair is one 2240x2160 canvas, top half on the top screen.
 */
final class Monitor {
    static final int W = 2240, H = 1080;
    private static final float GPU_POWER_MAX = 600, CPU_POWER_MAX = 230;
    private static final DateTimeFormatter HHMM = DateTimeFormatter.ofPattern("HH:mm", Locale.US);
    private static final DateTimeFormatter DAY = DateTimeFormatter.ofPattern("EEE d MMM", Locale.US);

    // ---------------------------------------------------------------- Astral RTX 5090 panel: GPU only
    static void gpu(Canvas c, State st, LocalDateTime now) {
        State.Snapshot s = st.now;
        background(c, W, H);
        label(c, "GEFORCE RTX 5090", 60, 100, 68, GOLD, Align.LEFT, true);
        label(c, "ROG ASTRAL  ·  EDITION 20", 640, 100, 46, DIM, Align.LEFT, false);
        label(c, now.format(HHMM), W - 60, 100, 68, TEXT, Align.RIGHT, true);

        card(c, 48, 140, 788, 800, "TEMPERATURE");
        int tColor = heat(s.gpuTemp, 35, 65, 85);
        gauge(c, 418, 500, 225, 42, st.ease("gpuT", s.gpuTemp / 95f), tColor);
        value(c, f0(s.gpuTemp), "°C", 418, 560, 190, TEXT, Align.CENTER);
        label(c, "MEMORY", 120, 770, 50, DIM, Align.LEFT, false);
        value(c, f0(s.gpuMemJunction), "°C", 720, 770, 76, heat(s.gpuMemJunction, 40, 80, 100), Align.RIGHT);

        card(c, 820, 140, 1420, 800, "POWER");
        value(c, f0(s.gpuPower), "W", 880, 410, 170, TEXT, Align.LEFT);
        bar(c, 880, 445, 1360, 481, st.ease("gpuP", s.gpuPower / GPU_POWER_MAX), heat(s.gpuPower, 50, 350, 575));
        label(c, "LOAD", 880, 590, 54, GOLD, Align.LEFT, false);
        value(c, f0(s.gpuLoad), "%", 880, 725, 140, TEXT, Align.LEFT);
        bar(c, 880, 752, 1360, 786, st.ease("gpuL", s.gpuLoad / 100f), GOLD);

        card(c, 1452, 140, 2192, 800, "CLOCKS & MEMORY");
        row(c, 1510, 2140, 335, "CORE", f0(s.gpuCoreClock), "MHz");
        row(c, 1510, 2140, 445, "MEMORY", f0(s.gpuMemClock), "MHz");
        float used = s.vramUsedMb / 1024f, total = s.vramTotalMb / 1024f;
        row(c, 1510, 2140, 565, "VRAM", f1(used) + " / " + f0(total), "GB");
        bar(c, 1510, 592, 2140, 628, st.ease("vram", used / total), COOL);
        float fan = Float.NaN;
        for (float f : s.gpuFans) fan = Float.isNaN(fan) ? f : Math.max(fan, f);
        if (fan == 0) {
            label(c, "FANS", 1510, 745, 50, DIM, Align.LEFT, false);
            label(c, "0 dB  ·  STOPPED", 2140, 745, 64, COOL, Align.RIGHT, true);
        } else row(c, 1510, 2140, 745, "FANS", f0(fan), "RPM");

        card(c, 48, 832, 2192, 1048, null);
        label(c, "LAST 2 MIN", 90, 905, 46, DIM, Align.LEFT, false);
        legend(c, 90, 975, GOLD, "LOAD");
        legend(c, 90, 1030, tColor, "TEMP");
        spark(c, 420, 860, 2160, 1025, st.gpuLoad.toArray(), 100, GOLD);
        spark(c, 420, 860, 2160, 1025, st.gpuTemp.toArray(), 100, withAlpha(tColor, 220));
    }

    // ---------------------------------------------------------------- Ryujin AIO: top screen
    static void cpuHalf(Canvas c, State st) {
        State.Snapshot s = st.now;
        label(c, "RYZEN 9 9950X3D2", 60, 100, 68, GOLD, Align.LEFT, true);
        label(c, "ROG RYUJIN 360  ·  EDITION 20", W - 60, 100, 46, DIM, Align.RIGHT, false);

        card(c, 48, 140, 788, 1040, "CPU TEMP");
        int tColor = heat(s.cpuTemp, 35, 70, 90);
        gauge(c, 418, 560, 250, 44, st.ease("cpuT", s.cpuTemp / 95f), tColor);
        value(c, f0(s.cpuTemp), "°C", 418, 625, 200, TEXT, Align.CENTER);
        label(c, "CCD1", 110, 920, 50, DIM, Align.LEFT, false);
        value(c, f0(s.ccd1), "°", 230, 920, 76, heat(s.ccd1, 35, 70, 90), Align.LEFT);
        label(c, "CCD2", 430, 920, 50, DIM, Align.LEFT, false);
        value(c, f0(s.ccd2), "°", 550, 920, 76, heat(s.ccd2, 35, 70, 90), Align.LEFT);

        card(c, 820, 140, 2192, 520, null);
        stat(c, 880, "POWER", f0(s.cpuPower), "W", st.ease("cpuP", s.cpuPower / CPU_POWER_MAX), heat(s.cpuPower, 40, 150, 220));
        stat(c, 1330, "LOAD", f0(s.cpuLoad), "%", st.ease("cpuL", s.cpuLoad / 100f), GOLD);
        stat(c, 1780, "CLOCK", Float.isNaN(s.cpuClock) ? "--" : f2(s.cpuClock / 1000f), "GHz", st.ease("cpuC", s.cpuClock / 5800f), COOL);

        // "CPU Core #n" loads are per logical thread; Windows numbers CCD1's threads first.
        card(c, 820, 552, 2192, 1040, "THREADS");
        int n = s.coreLoads.length, half = (n + 1) / 2;
        final float left = 880, right = 2132, top = 640, bottom = 945, groupGap = 60;
        float slot = (right - left - groupGap) / Math.max(n, 1), bw = slot * 0.6f;
        for (int i = 0; i < n; i++) {
            float x = left + i * slot + (i >= half ? groupGap : 0) + (slot - bw) / 2;
            roundRect(c, x, top, x + bw, bottom, bw / 2, TRACK);
            float f = st.ease("core" + i, s.coreLoads[i] / 100f);
            if (f > 0.01f)
                roundRect(c, x, bottom - Math.max(bw, f * (bottom - top)), x + bw, bottom, bw / 2, heat(s.coreLoads[i], 0, 50, 100));
        }
        if (n > 0) {
            float groupW = half * slot;
            label(c, "CCD1", left + groupW / 2, 1010, 48, DIM, Align.CENTER, false);
            label(c, "CCD2", left + groupW + groupGap + (n - half) * slot / 2, 1010, 48, DIM, Align.CENTER, false);
        }
    }

    // ---------------------------------------------------------------- Ryujin AIO: bottom screen
    static void systemHalf(Canvas c, State st, LocalDateTime now) {
        State.Snapshot s = st.now;

        card(c, 48, 40, 788, 560, "COOLING");
        label(c, "PUMP", 110, 220, 50, DIM, Align.LEFT, false);
        value(c, f0(s.pumpRpm), "RPM", 110, 380, 150, COOL, Align.LEFT);
        label(c, "RADIATOR FANS", 110, 470, 50, DIM, Align.LEFT, false);
        StringBuilder fans = new StringBuilder();
        for (float f : s.radiatorFans) fans.append(fans.length() == 0 ? "" : "  ·  ").append(f0(f));
        label(c, fans + "  RPM", 110, 530, 56, TEXT, Align.LEFT, false);

        card(c, 820, 40, 1500, 560, "MEMORY");
        value(c, f1(s.ramUsedGb), "/ " + f0(s.ramTotalGb) + " GB", 880, 300, 130, TEXT, Align.LEFT);
        bar(c, 880, 340, 1440, 380, st.ease("ram", s.ramUsedGb / s.ramTotalGb), GOLD);
        label(c, "DIMM MAX", 880, 500, 50, DIM, Align.LEFT, false);
        value(c, f0(s.dimmMax), "°C", 1440, 500, 80, heat(s.dimmMax, 45, 70, 85) /* DDR5 scale: gold 70, red at the 85 C JEDEC limit (Gfx.DimmHeat) */, Align.RIGHT);

        card(c, 1532, 40, 2192, 560, "NETWORK");
        String[] down = rate(s.netDown), up = rate(s.netUp);
        label(c, "DOWN", 1590, 230, 48, DIM, Align.LEFT, false);
        value(c, down[0], down[1], 2140, 230, 86, COOL, Align.RIGHT);
        label(c, "UP", 1590, 340, 48, DIM, Align.LEFT, false);
        value(c, up[0], up[1], 2140, 340, 86, GOLD, Align.RIGHT);
        spark(c, 1590, 390, 2140, 525, st.netDown.toArray(), Math.max(st.netDown.max(), 1e5f), COOL);

        card(c, 48, 592, 1500, 1040, "NVME TEMPS");
        List<String> names = shortNames(s.driveNames);
        for (int i = 0; i < names.size() && i < 6; i++) {
            float x = 110 + (i % 3) * 460, y = 735 + (i / 3) * 170;
            label(c, names.get(i), x, y, 46, DIM, Align.LEFT, false);
            value(c, f0(s.driveTemps[i]), "°C", x, y + 92, 90, heat(s.driveTemps[i], 30, 55, 75), Align.LEFT);
        }

        card(c, 1532, 592, 2192, 1040, null);
        label(c, now.format(HHMM), 1862, 850, 220, TEXT, Align.CENTER, true);
        label(c, now.format(DAY).toUpperCase(Locale.US), 1862, 960, 60, GOLD, Align.CENTER, false);
    }

    // ---------------------------------------------------------------- small building blocks
    private static void row(Canvas c, float left, float right, float y, String label, String value, String unit) {
        label(c, label, left, y, 50, DIM, Align.LEFT, false);
        value(c, value, unit, right, y, 90, TEXT, Align.RIGHT);
    }

    private static void stat(Canvas c, float x, String label, String value, String unit, float frac, int color) {
        label(c, label, x, 220, 50, DIM, Align.LEFT, false);
        value(c, value, unit, x, 380, 140, TEXT, Align.LEFT);
        bar(c, x, 425, x + 360, 460, frac, color);
    }

    private static void legend(Canvas c, float x, float y, int color, String text) {
        roundRect(c, x, y - 30, x + 44, y - 18, 6, color);
        label(c, text, x + 60, y, 44, TEXT, Align.LEFT, false);
    }

    private static final Pattern VENDOR = Pattern.compile("^(Samsung SSD|WD_BLACK|WDC|Crucial|Kingston|Sabrent|Corsair)\\s+", Pattern.CASE_INSENSITIVE);
    private static final Pattern CAPACITY = Pattern.compile("\\s*\\d+\\s*(TB|GB)\\b", Pattern.CASE_INSENSITIVE);

    /** "Samsung SSD 990 PRO 4TB" -> "990 PRO"; duplicates get a counter. */
    private static List<String> shortNames(String[] names) {
        List<String> out = new ArrayList<>();
        Map<String, Integer> seen = new HashMap<>();
        for (String n : names) {
            String t = CAPACITY.matcher(VENDOR.matcher(n).replaceAll("")).replaceAll("").trim();
            t = t.isEmpty() ? n : t.toUpperCase(Locale.US);
            int k = seen.getOrDefault(t, 0) + 1;
            seen.put(t, k);
            out.add(k > 1 ? t + " #" + k : t);
        }
        return out;
    }

    private Monitor() {}
}
