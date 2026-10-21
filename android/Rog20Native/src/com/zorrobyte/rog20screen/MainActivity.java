package com.zorrobyte.rog20screen;

import android.app.Activity;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Typeface;
import android.os.Bundle;
import android.os.SystemClock;
import android.util.Log;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;

/**
 * Stage 1 of the plain-Android screen app: a stability test. It draws a clock and frame statistics every
 * vsync through Android's normal hardware-accelerated view drawing (no OpenGL of its own, no PC link) and
 * logs the frame rate under the Rog20 tag every 5 s. The text drifts slowly so it doesn't mark the OLED.
 */
public class MainActivity extends Activity {
    static final String TAG = "Rog20";

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        setContentView(new TestView(this));
        Log.i(TAG, "native test app started");
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (!hasFocus) return;
        WindowInsetsController c = getWindow().getInsetsController();
        if (c != null) {
            c.hide(WindowInsets.Type.systemBars());
            c.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
        }
    }

    static final class TestView extends View {
        private final Paint big = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint small = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final SimpleDateFormat clock = new SimpleDateFormat("HH:mm:ss", Locale.US);
        private final long started = SystemClock.elapsedRealtime();
        private long windowStart = SystemClock.uptimeMillis(), lastFrame;
        private int frames;
        private float fps, maxGapMs, windowMaxGap;

        TestView(Context context) {
            super(context);
            big.setColor(Color.rgb(0xE5, 0xB5, 0x44));
            big.setTextSize(260);
            big.setTypeface(Typeface.create(Typeface.DEFAULT, Typeface.BOLD));
            big.setTextAlign(Paint.Align.CENTER);
            small.setColor(Color.rgb(0xB0, 0xB0, 0xB8));
            small.setTextSize(48);
            small.setTextAlign(Paint.Align.CENTER);
        }

        @Override
        protected void onDraw(Canvas canvas) {
            long now = SystemClock.uptimeMillis();
            if (lastFrame != 0) windowMaxGap = Math.max(windowMaxGap, now - lastFrame);
            lastFrame = now;
            frames++;
            if (now - windowStart >= 5000) {
                fps = frames * 1000f / (now - windowStart);
                maxGapMs = windowMaxGap;
                Log.i(TAG, String.format(Locale.US, "FRAMESTATS native-test %dx%d fps=%.1f maxGap=%.0fms up=%ds",
                        getWidth(), getHeight(), fps, maxGapMs, (SystemClock.elapsedRealtime() - started) / 1000));
                windowStart = now; frames = 0; windowMaxGap = 0;
            }

            canvas.drawColor(Color.rgb(6, 6, 9));
            double t = now / 1000.0;
            float dx = (float) (40 * Math.sin(t * 2 * Math.PI / 397)), dy = (float) (25 * Math.sin(t * 2 * Math.PI / 331 + 1.3));
            float cx = getWidth() / 2f + dx, cy = getHeight() / 2f + dy;
            canvas.drawText(clock.format(new Date()), cx, cy + 60, big);
            canvas.drawText(String.format(Locale.US, "NATIVE TEST  ·  %.1f FPS  ·  MAX GAP %.0f MS  ·  UP %d S",
                    fps, maxGapMs, (SystemClock.elapsedRealtime() - started) / 1000), cx, cy + 200, small);
            postInvalidateOnAnimation();
        }
    }
}
