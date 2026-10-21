package com.zorrobyte.rog20screen;

import android.os.SystemClock;
import android.util.Log;
import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;

/**
 * Receives the PC's ScreenUpdate lines. The PC reaches this socket through "adb forward tcp:N tcp:47020";
 * it listens on loopback only, and one PC connection at a time is served.
 */
final class DataLink extends Thread {
    static final int PORT = 47020;

    private volatile com.zorrobyte.rog20screen.State.Update latest;
    private volatile boolean connected, running = true;
    private ServerSocket server;

    /**
     * Touched (at most every 2 s) while updates arrive. The screen's watchdog (android/Rog20Native/watchdog)
     * reboots the screen if it goes stale while USB is up, which means ADB died; the PC deletes it when its
     * engine stops on purpose.
     */
    private final java.io.File heartbeat;
    private long lastBeat;

    DataLink(java.io.File heartbeat) { super("rog20-link"); setDaemon(true); this.heartbeat = heartbeat; }

    private void beat() {
        long now = SystemClock.uptimeMillis();
        if (now - lastBeat < 2000) return;
        lastBeat = now;
        try {
            if (!heartbeat.exists()) heartbeat.createNewFile();
            heartbeat.setLastModified(System.currentTimeMillis());
        } catch (Exception e) {
            Log.w(MainActivity.TAG, "heartbeat: " + e);
        }
    }

    com.zorrobyte.rog20screen.State.Update latest() { return latest; }
    boolean connected() { return connected; }

    /** Seconds since the last update, or infinity before the first. */
    double age() {
        com.zorrobyte.rog20screen.State.Update u = latest;
        return u == null ? Double.POSITIVE_INFINITY : (SystemClock.uptimeMillis() - u.receivedAt) / 1000.0;
    }

    @Override
    public void run() {
        try {
            server = new ServerSocket(PORT, 1, InetAddress.getLoopbackAddress());
            Log.i(MainActivity.TAG, "listening on 127.0.0.1:" + PORT);
            while (running) {
                try (Socket s = server.accept();
                     BufferedReader in = new BufferedReader(new InputStreamReader(s.getInputStream(), StandardCharsets.UTF_8))) {
                    connected = true;
                    Log.i(MainActivity.TAG, "PC connected");
                    String line;
                    while (running && (line = in.readLine()) != null) {
                        com.zorrobyte.rog20screen.State.Update u = com.zorrobyte.rog20screen.State.Update.parse(line);
                        if (u != null) { latest = u; beat(); }
                    }
                } catch (Exception e) {
                    if (running) Log.i(MainActivity.TAG, "PC link: " + e.getMessage());
                } finally {
                    if (connected) Log.i(MainActivity.TAG, "PC disconnected");
                    connected = false;
                }
            }
        } catch (Exception e) {
            Log.w(MainActivity.TAG, "data link stopped: " + e);
        }
    }

    void close() {
        running = false;
        try { if (server != null) server.close(); } catch (Exception ignored) {}
    }
}
