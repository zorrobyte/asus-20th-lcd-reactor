package com.zorrobyte.rog20screen;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.graphics.Canvas;
import android.os.Bundle;
import android.os.SystemClock;
import android.util.Log;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import java.time.LocalDateTime;
import java.util.Locale;

/**
 * Fullscreen renderer for one ROG Edition 20 screen, drawn with Android's own hardware-accelerated view
 * drawing (no OpenGL of our own). The PC sends readings and picks the scene; this draws it at the panel's
 * 2240x1080 and display rate. Intent extra "role": gpu | aio-top | aio-bottom.
 */
public class MainActivity extends Activity {
    static final String TAG = "Rog20";

    /** Without an update for this long the PC is gone; show a dim idle screen instead of stale numbers. */
    private static final double STALE_SECONDS = 5;
    /** After this long without updates (or this long after launch with none) the app closes and HomeUI shows. */
    private static final double STEP_ASIDE_SECONDS = 8, FIRST_UPDATE_SECONDS = 20;

    private DataLink link;
    private final State state = new State();
    private final long started = SystemClock.uptimeMillis();
    private volatile String role = "gpu";
    private State.Update shown;
    private boolean steppingAside;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        Gfx.loadFonts(getAssets());
        applyIntent(getIntent());
        link = new DataLink(new java.io.File(getFilesDir(), "heartbeat"));
        link.start();
        setContentView(new ScreenView(this));
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        applyIntent(intent);
    }

    private void applyIntent(Intent intent) {
        String r = intent == null ? null : intent.getStringExtra("role");
        if (r != null) role = r;
        Log.i(TAG, "role=" + role);
    }

    @Override
    protected void onDestroy() {
        link.close();
        super.onDestroy();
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

    private final class ScreenView extends View {
        private long windowStart = SystemClock.uptimeMillis(), lastFrame;
        private int frames;
        private float maxGap;
        private double drawMs;

        ScreenView(Context context) { super(context); }

        @Override
        protected void onDraw(Canvas canvas) {
            long t0 = SystemClock.uptimeMillis();
            canvas.save();
            canvas.scale(getWidth() / (float) Monitor.W, getHeight() / (float) Monitor.H);

            State.Update u = link.latest();
            if (u != null && u != shown) { state.push(u.now); shown = u; }
            double age = link.age();

            if (u != null && age < STALE_SECONDS) {
                // The PC owns the clock; the screens' own clocks are unreliable.
                LocalDateTime now = u.localTime != null ? u.localTime.plusNanos((long) (age * 1e9)) : LocalDateTime.now();
                canvas.translate(u.shiftX, u.shiftY);
                drawScene(canvas, u.scene, now);
            } else {
                // Dim and drifting, so even a long wait doesn't mark the OLED.
                canvas.drawColor(Gfx.BG);
                double s = SystemClock.uptimeMillis() / 1000.0 * 4;
                float dx = (float) (14 * Math.sin(s * 2 * Math.PI / 397)) * 20, dy = (float) (14 * Math.sin(s * 2 * Math.PI / 331 + 1.3)) * 10;
                Gfx.label(canvas, link.connected() ? "ROG EDITION 20  ·  NO DATA" : "ROG EDITION 20  ·  WAITING FOR PC",
                        Monitor.W / 2f + dx, Monitor.H / 2f + dy, 48, Gfx.GOLD_DIM, Gfx.Align.CENTER, true);
            }
            canvas.restore();
            trackFrame(t0);

            boolean gone = u == null ? (SystemClock.uptimeMillis() - started) / 1000.0 > FIRST_UPDATE_SECONDS : age > STEP_ASIDE_SECONDS;
            if (gone && !steppingAside) {
                steppingAside = true;
                Log.i(TAG, "no data from the PC; closing so HomeUI shows");
                finish();
                return;
            }
            postInvalidateOnAnimation();
        }

        private void drawScene(Canvas c, String scene, LocalDateTime now) {
            if ("black".equals(scene)) { c.drawColor(0xFF000000); return; }
            // Only the monitor scene is ported so far; everything else shows it too.
            switch (role) {
                case "aio-top":
                    Gfx.background(c, Monitor.W, Monitor.H * 2);
                    Monitor.cpuHalf(c, state);
                    break;
                case "aio-bottom":
                    // The bottom screen shows the lower half of the 2240x2160 AIO canvas.
                    c.translate(0, -Monitor.H);
                    Gfx.background(c, Monitor.W, Monitor.H * 2);
                    c.translate(0, Monitor.H);
                    Monitor.systemHalf(c, state, now);
                    break;
                default:
                    Monitor.gpu(c, state, now);
            }
        }

        private void trackFrame(long t0) {
            long now = SystemClock.uptimeMillis();
            if (lastFrame != 0) maxGap = Math.max(maxGap, now - lastFrame);
            lastFrame = now;
            frames++;
            drawMs += now - t0;
            if (now - windowStart < 5000) return;
            State.Update u = link.latest();
            Log.i(TAG, String.format(Locale.US, "FRAMESTATS role=%s scene=%s fps=%.1f draw=%.1fms maxGap=%.0fms age=%.2fs",
                    role, u == null ? "-" : u.scene, frames * 1000f / (now - windowStart), drawMs / frames, maxGap, link.age()));
            windowStart = now; frames = 0; maxGap = 0; drawMs = 0;
        }
    }
}
