package com.zorrobyte.rog20screen;

import android.os.SystemClock;
import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import org.json.JSONArray;
import org.json.JSONObject;

/**
 * The PC's ScreenUpdate (shared/Rog20.Core/Wire.cs, one JSON line per update) and the dashboard state built
 * from it: smoothed readings, two minutes of history and eased gauge values, as DashboardState does on the PC.
 */
final class State {
    /** One reading; NaN = not available. Field names match Snapshot in Model.cs. */
    static final class Snapshot {
        float gpuTemp = Float.NaN, gpuMemJunction = Float.NaN, gpuPower = Float.NaN, gpuLoad = Float.NaN;
        float gpuCoreClock = Float.NaN, gpuMemClock = Float.NaN, vramUsedMb = Float.NaN, vramTotalMb = Float.NaN;
        float[] gpuFans = new float[0];
        float cpuTemp = Float.NaN, ccd1 = Float.NaN, ccd2 = Float.NaN, cpuPower = Float.NaN, cpuLoad = Float.NaN, cpuClock = Float.NaN;
        float[] coreLoads = new float[0];
        float pumpRpm = Float.NaN;
        float[] radiatorFans = new float[0];
        float ramUsedGb = Float.NaN, ramTotalGb = Float.NaN, dimmMax = Float.NaN;
        String[] driveNames = new String[0];
        float[] driveTemps = new float[0];
        float netDown = Float.NaN, netUp = Float.NaN;

        static Snapshot parse(JSONObject o) {
            Snapshot s = new Snapshot();
            if (o == null) return s;
            s.gpuTemp = f(o, "GpuTemp"); s.gpuMemJunction = f(o, "GpuMemJunction"); s.gpuPower = f(o, "GpuPower");
            s.gpuLoad = f(o, "GpuLoad"); s.gpuCoreClock = f(o, "GpuCoreClock"); s.gpuMemClock = f(o, "GpuMemClock");
            s.vramUsedMb = f(o, "VramUsedMb"); s.vramTotalMb = f(o, "VramTotalMb"); s.gpuFans = fa(o, "GpuFans");
            s.cpuTemp = f(o, "CpuTemp"); s.ccd1 = f(o, "Ccd1"); s.ccd2 = f(o, "Ccd2"); s.cpuPower = f(o, "CpuPower");
            s.cpuLoad = f(o, "CpuLoad"); s.cpuClock = f(o, "CpuClock"); s.coreLoads = fa(o, "CoreLoads");
            s.pumpRpm = f(o, "PumpRpm"); s.radiatorFans = fa(o, "RadiatorFans");
            s.ramUsedGb = f(o, "RamUsedGb"); s.ramTotalGb = f(o, "RamTotalGb"); s.dimmMax = f(o, "DimmMax");
            s.netDown = f(o, "NetDown"); s.netUp = f(o, "NetUp");
            JSONArray drives = o.optJSONArray("Drives");
            if (drives != null) {
                s.driveNames = new String[drives.length()];
                s.driveTemps = new float[drives.length()];
                for (int i = 0; i < drives.length(); i++) {
                    JSONObject d = drives.optJSONObject(i);
                    s.driveNames[i] = d == null ? "" : d.optString("Name", "");
                    s.driveTemps[i] = d == null ? Float.NaN : f(d, "Temp");
                }
            }
            return s;
        }
    }

    /** One ScreenUpdate line. */
    static final class Update {
        String scene = "monitor";
        LocalDateTime localTime;
        Snapshot now;
        boolean hasGame;
        float shiftX, shiftY;
        long receivedAt; // SystemClock.uptimeMillis()

        static Update parse(String line) {
            try {
                JSONObject o = new JSONObject(line);
                Update u = new Update();
                u.scene = o.optString("Scene", "monitor");
                String t = o.optString("LocalTime", "");
                try { u.localTime = LocalDateTime.parse(t.length() > 26 ? t.substring(0, 26) : t); } catch (Exception e) { u.localTime = null; }
                u.now = Snapshot.parse(o.optJSONObject("Now"));
                u.hasGame = o.optJSONObject("Game") != null;
                u.shiftX = (float) o.optDouble("ShiftX", 0);
                u.shiftY = (float) o.optDouble("ShiftY", 0);
                u.receivedAt = SystemClock.uptimeMillis();
                return u;
            } catch (Exception e) {
                return null;
            }
        }
    }

    // JSON numbers; the PC writes NaN as the string "NaN", which optDouble parses.
    static float f(JSONObject o, String key) { return (float) o.optDouble(key, Double.NaN); }

    static float[] fa(JSONObject o, String key) {
        JSONArray a = o.optJSONArray(key);
        if (a == null) return new float[0];
        float[] r = new float[a.length()];
        for (int i = 0; i < r.length; i++) r[i] = (float) a.optDouble(i, Double.NaN);
        return r;
    }

    /** Fixed-length history, oldest first. */
    static final class Series {
        private final float[] buf;
        private int next;
        Series(int length) { buf = new float[length]; Arrays.fill(buf, Float.NaN); }
        void add(float v) { buf[next] = v; next = (next + 1) % buf.length; }
        float[] toArray() {
            float[] r = new float[buf.length];
            System.arraycopy(buf, next, r, 0, buf.length - next);
            System.arraycopy(buf, 0, r, buf.length - next, next);
            return r;
        }
        float max() { float m = 0; for (float v : buf) if (!Float.isNaN(v)) m = Math.max(m, v); return m; }
    }

    private static final float SMOOTHING = 0.45f;

    Snapshot now = new Snapshot();
    final Series gpuLoad = new Series(120), gpuTemp = new Series(120), netDown = new Series(120);
    private final Map<String, Float> eased = new HashMap<>();
    private long lastHistory;

    /** Stores a reading smoothed against the previous one; history takes one sample per second. */
    void push(Snapshot s) {
        s.gpuTemp = mix(now.gpuTemp, s.gpuTemp); s.gpuMemJunction = mix(now.gpuMemJunction, s.gpuMemJunction);
        s.gpuPower = mix(now.gpuPower, s.gpuPower); s.gpuLoad = mix(now.gpuLoad, s.gpuLoad);
        s.gpuCoreClock = mix(now.gpuCoreClock, s.gpuCoreClock); s.gpuMemClock = mix(now.gpuMemClock, s.gpuMemClock);
        s.vramUsedMb = mix(now.vramUsedMb, s.vramUsedMb); s.vramTotalMb = mix(now.vramTotalMb, s.vramTotalMb);
        s.cpuTemp = mix(now.cpuTemp, s.cpuTemp); s.ccd1 = mix(now.ccd1, s.ccd1); s.ccd2 = mix(now.ccd2, s.ccd2);
        s.cpuPower = mix(now.cpuPower, s.cpuPower); s.cpuLoad = mix(now.cpuLoad, s.cpuLoad); s.cpuClock = mix(now.cpuClock, s.cpuClock);
        s.pumpRpm = mix(now.pumpRpm, s.pumpRpm); s.ramUsedGb = mix(now.ramUsedGb, s.ramUsedGb);
        s.ramTotalGb = mix(now.ramTotalGb, s.ramTotalGb); s.dimmMax = mix(now.dimmMax, s.dimmMax);
        s.netDown = mix(now.netDown, s.netDown); s.netUp = mix(now.netUp, s.netUp);
        mixArray(now.gpuFans, s.gpuFans); mixArray(now.coreLoads, s.coreLoads); mixArray(now.radiatorFans, s.radiatorFans);
        if (now.driveTemps.length == s.driveTemps.length) mixArray(now.driveTemps, s.driveTemps);
        now = s;
        long t = SystemClock.uptimeMillis();
        if (t - lastHistory < 1000) return;
        lastHistory = t;
        gpuLoad.add(s.gpuLoad);
        gpuTemp.add(s.gpuTemp);
        netDown.add(s.netDown);
    }

    private static float mix(float old, float cur) {
        return Float.isNaN(old) || Float.isNaN(cur) ? cur : old + (cur - old) * SMOOTHING;
    }

    private static void mixArray(float[] prev, float[] next) {
        if (prev.length != next.length) return;
        for (int i = 0; i < next.length; i++) next[i] = mix(prev[i], next[i]);
    }

    /** Moves a displayed fraction toward its target a little each frame. */
    float ease(String key, float target) {
        if (Float.isNaN(target)) target = 0;
        Float v = eased.get(key);
        float cur = v == null ? target : v;
        cur += (target - cur) * 0.3f;
        eased.put(key, cur);
        return cur;
    }

    static List<String> list(String[] a) { return new ArrayList<>(Arrays.asList(a)); }
}
