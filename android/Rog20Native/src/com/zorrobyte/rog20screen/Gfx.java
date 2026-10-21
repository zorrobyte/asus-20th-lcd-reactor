package com.zorrobyte.rog20screen;

import android.content.res.AssetManager;
import android.graphics.BlurMaskFilter;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RadialGradient;
import android.graphics.RectF;
import android.graphics.Shader;
import android.graphics.Typeface;
import java.util.Locale;

/** Edition 20 palette and drawing helpers; a port of shared/Rog20.Core/Gfx.cs to Android's Canvas. */
final class Gfx {
    static final int BG = Color.rgb(0x06, 0x06, 0x09);
    static final int CARD_FILL = Color.argb(225, 0x10, 0x10, 0x16);
    static final int CARD_EDGE = Color.rgb(0x26, 0x24, 0x2E);
    static final int GOLD = Color.rgb(0xE5, 0xB5, 0x44);
    static final int GOLD_DIM = Color.rgb(0x6B, 0x55, 0x22);
    static final int TEXT = Color.rgb(0xF4, 0xF2, 0xEE);
    static final int DIM = Color.rgb(0x8C, 0x8A, 0x96);
    static final int TRACK = Color.rgb(0x22, 0x21, 0x2A);
    static final int COOL = Color.rgb(0x3F, 0xC1, 0xFF);
    static final int HOT = Color.rgb(0xFF, 0x3B, 0x30);

    enum Align { LEFT, CENTER, RIGHT }

    private static Typeface bold = Typeface.DEFAULT_BOLD, semi = Typeface.DEFAULT;
    private static final Paint text = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);
    private static final Paint fill = new Paint(Paint.ANTI_ALIAS_FLAG);
    private static final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
    private static final RectF rect = new RectF();

    /** The same Barlow Semi Condensed the PC renderer bundles, so both draw identical text. */
    static void loadFonts(AssetManager assets) {
        bold = Typeface.createFromAsset(assets, "BarlowSemiCondensed-Bold.ttf");
        semi = Typeface.createFromAsset(assets, "BarlowSemiCondensed-SemiBold.ttf");
    }

    static int withAlpha(int color, int alpha) { return (color & 0x00FFFFFF) | (alpha << 24); }

    static int lerp(int a, int b, float t) {
        return Color.rgb((int) (Color.red(a) + (Color.red(b) - Color.red(a)) * t),
                (int) (Color.green(a) + (Color.green(b) - Color.green(a)) * t),
                (int) (Color.blue(a) + (Color.blue(b) - Color.blue(a)) * t));
    }

    static float clamp(float v, float lo, float hi) { return Math.max(lo, Math.min(hi, v)); }

    /** Cool below lo, gold around mid, red at hi. */
    static int heat(float v, float lo, float mid, float hi) {
        if (Float.isNaN(v)) return DIM;
        if (v <= mid) return lerp(COOL, GOLD, clamp((v - lo) / (mid - lo), 0, 1));
        return lerp(GOLD, HOT, clamp((v - mid) / (hi - mid), 0, 1));
    }

    static void background(Canvas c, int w, int h) {
        c.drawColor(BG);
        fill.setShader(new RadialGradient(w * 0.15f, -h * 0.1f, w * 0.7f,
                withAlpha(GOLD, 38), Color.TRANSPARENT, Shader.TileMode.CLAMP));
        c.drawRect(0, 0, w, h, fill);
        fill.setShader(null);
        // Faint diagonal streaks, a nod to the Edition 20 artwork.
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setColor(withAlpha(GOLD, 10));
        stroke.setStrokeWidth(3);
        stroke.setStrokeCap(Paint.Cap.BUTT);
        for (int x = -h; x < w; x += 90) c.drawLine(x, h, x + h, 0, stroke);
    }

    static void card(Canvas c, float l, float t, float r, float b, String title) {
        rect.set(l, t, r, b);
        fill.setColor(CARD_FILL);
        c.drawRoundRect(rect, 28, 28, fill);
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setColor(CARD_EDGE);
        stroke.setStrokeWidth(3);
        c.drawRoundRect(rect, 28, 28, stroke);
        if (title != null) {
            fill.setColor(GOLD);
            rect.set(l + 36, t + 40, l + 46, t + 92);
            c.drawRoundRect(rect, 4, 4, fill);
            label(c, title, l + 64, t + 88, 54, GOLD, Align.LEFT, false);
        }
    }

    /** Draws text with its baseline at y; returns its width. */
    static float label(Canvas c, String s, float x, float y, float size, int color, Align align, boolean isBold) {
        text.setTypeface(isBold ? bold : semi);
        text.setTextSize(size);
        text.setColor(color);
        float w = text.measureText(s);
        float left = align == Align.CENTER ? x - w / 2 : align == Align.RIGHT ? x - w : x;
        c.drawText(s, left, y, text);
        return w;
    }

    /** Big number with a smaller dim unit after it, e.g. "56" + "°C". Returns the total width. */
    static float value(Canvas c, String number, String unit, float x, float y, float size, int color, Align align) {
        text.setTypeface(bold);
        text.setTextSize(size);
        float wNum = text.measureText(number);
        text.setTypeface(semi);
        text.setTextSize(size * 0.38f);
        float wUnit = text.measureText(unit), gap = size * 0.06f, total = wNum + gap + wUnit;
        float left = align == Align.CENTER ? x - total / 2 : align == Align.RIGHT ? x - total : x;
        text.setTypeface(bold);
        text.setTextSize(size);
        text.setColor(color);
        c.drawText(number, left, y, text);
        text.setTypeface(semi);
        text.setTextSize(size * 0.38f);
        text.setColor(DIM);
        c.drawText(unit, left + wNum + gap, y, text);
        return total;
    }

    /** 270 degree gauge arc; frac in 0..1. */
    static void gauge(Canvas c, float cx, float cy, float radius, float width, float frac, int color) {
        rect.set(cx - radius, cy - radius, cx + radius, cy + radius);
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setStrokeCap(Paint.Cap.ROUND);
        stroke.setStrokeWidth(width);
        stroke.setColor(TRACK);
        c.drawArc(rect, 135, 270, false, stroke);
        if (frac <= 0.001f) { stroke.setStrokeCap(Paint.Cap.BUTT); return; }
        float sweep = 270 * clamp(frac, 0, 1);
        // Skia's blur takes a sigma (width * 0.6 on the PC); Android's takes a radius.
        float sigma = width * 0.6f;
        stroke.setMaskFilter(new BlurMaskFilter(Math.max(1, (sigma - 0.5f) / 0.57735f), BlurMaskFilter.Blur.NORMAL));
        stroke.setStrokeWidth(width * 1.8f);
        stroke.setColor(withAlpha(color, 90));
        c.drawArc(rect, 135, sweep, false, stroke);
        stroke.setMaskFilter(null);
        stroke.setStrokeWidth(width);
        stroke.setColor(color);
        c.drawArc(rect, 135, sweep, false, stroke);
        stroke.setStrokeCap(Paint.Cap.BUTT);
    }

    static void bar(Canvas c, float l, float t, float r, float b, float frac, int color) {
        float rad = (b - t) / 2;
        rect.set(l, t, r, b);
        fill.setColor(TRACK);
        c.drawRoundRect(rect, rad, rad, fill);
        frac = clamp(Float.isNaN(frac) ? 0 : frac, 0, 1);
        if (frac <= 0) return;
        rect.set(l, t, l + Math.max(b - t, (r - l) * frac), b);
        fill.setShader(new LinearGradient(l, 0, r, 0, withAlpha(color, 150), color, Shader.TileMode.CLAMP));
        c.drawRoundRect(rect, rad, rad, fill);
        fill.setShader(null);
    }

    /** Filled line graph of values scaled to 0..max; samples before the first valid one are skipped. */
    static void spark(Canvas c, float l, float t, float r, float b, float[] values, float max, int color) {
        int first = 0;
        while (first < values.length && Float.isNaN(values[first])) first++;
        if (values.length - first < 2) return;
        float dx = (r - l) / (values.length - 1), h = b - t;
        Path line = new Path(), area = new Path();
        area.moveTo(l + first * dx, b);
        for (int i = first; i < values.length; i++) {
            float v = Float.isNaN(values[i]) ? 0 : clamp(values[i] / max, 0, 1);
            float x = l + i * dx, y = b - v * h;
            if (i == first) line.moveTo(x, y); else line.lineTo(x, y);
            area.lineTo(x, y);
        }
        area.lineTo(r, b);
        area.close();
        fill.setShader(new LinearGradient(0, t, 0, b, withAlpha(color, 110), withAlpha(color, 0), Shader.TileMode.CLAMP));
        c.drawPath(area, fill);
        fill.setShader(null);
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setColor(color);
        stroke.setStrokeWidth(6);
        stroke.setStrokeJoin(Paint.Join.ROUND);
        c.drawPath(line, stroke);
    }

    static void roundRect(Canvas c, float l, float t, float r, float b, float rad, int color) {
        rect.set(l, t, r, b);
        fill.setColor(color);
        c.drawRoundRect(rect, rad, rad, fill);
    }

    static String f0(float v) { return Float.isNaN(v) ? "--" : String.valueOf(Math.round(v)); }
    static String f1(float v) { return Float.isNaN(v) ? "--" : String.format(Locale.US, "%.1f", v); }
    static String f2(float v) { return Float.isNaN(v) ? "--" : String.format(Locale.US, "%.2f", v); }

    /** Bytes/s as a short value and unit. */
    static String[] rate(float bps) {
        if (Float.isNaN(bps)) return new String[] {"--", "B/s"};
        if (bps >= 1e9f) return new String[] {String.format(Locale.US, "%.1f", bps / 1e9f), "GB/s"};
        if (bps >= 1e6f) return new String[] {String.format(Locale.US, bps >= 1e8f ? "%.0f" : "%.1f", bps / 1e6f), "MB/s"};
        if (bps >= 1e3f) return new String[] {String.format(Locale.US, "%.0f", bps / 1e3f), "KB/s"};
        return new String[] {String.format(Locale.US, "%.0f", bps), "B/s"};
    }

    private Gfx() {}
}
