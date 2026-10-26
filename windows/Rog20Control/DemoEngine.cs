using System.IO;
using System.IO.Pipes;
using System.Text;
using Rog20Monitor;

namespace Rog20Control;

/// <summary>
/// --screenshot DIR --fake-engine: a stand-in engine on the ROG20_PIPE pipe that sends a status with sample fan
/// and RGB readings, so the FANS and RGB pages can be reviewed with live data without touching the real engine.
/// Refuses the real pipe name.
/// </summary>
public static class DemoEngine
{
    public static bool Start(string pipeName)
    {
        if (pipeName == ControlProtocol.PipeName) return false;
        new Thread(() => Serve(pipeName)) { IsBackground = true, Name = "demo-engine" }.Start();
        return true;
    }

    private static void Serve(string pipeName)
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                pipe.WaitForConnection();
                // Drain what the app sends (reload, ...): a full pipe would block its writes, and with them the UI thread.
                var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
                _ = Task.Run(async () => { try { while (await reader.ReadLineAsync() != null) { } } catch (Exception) { } });
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine(ControlProtocol.Encode(new ControlMessage { Type = "hello", Status = Status(0) }));
                for (int t = 1; pipe.IsConnected; t++)
                {
                    Thread.Sleep(1000);
                    writer.WriteLine(ControlProtocol.Encode(new ControlMessage { Type = "status", Status = Status(t) }));
                }
            }
            catch (IOException) { }
        }
    }

    /// <summary>A plausible rig under a light load, drifting a little each second.</summary>
    public static EngineStatus Status(int t)
    {
        var fans = App.Model?.Settings.Fans ?? FanSettings.Rig();
        var temps = new Dictionary<string, float>
        {
            ["/amdcpu/0/temperature/2"] = 67.4f + MathF.Sin(t / 3f) * 1.5f,
            ["/gpu-nvidia/0/temperature/0"] = 61.8f + MathF.Sin(t / 5f),
            ["/nvme/1/temperature/0"] = 48.5f, ["/nvme/4/temperature/0"] = 63.1f, ["/nvme/5/temperature/0"] = 51.0f,
        };
        var curves = fans.Curves.Select(c =>
        {
            float temp = temps.GetValueOrDefault(c.Sensor, 45f);
            return new FanCurveStatus { Name = c.Name, Sensor = c.Sensor, Temp = temp, Used = temp - 0.6f, Output = (float)FanMath.Interp(c.Points, temp - 0.6f) };
        }).ToList();
        var channels = fans.Channels.Select((ch, i) =>
        {
            float target = Math.Max((float)ch.MinPercent, curves.Where(c => ch.Curves.Contains(c.Name)).Select(c => c.Output).DefaultIfEmpty(0).Max());
            if (target < ch.StopPercent) target = 0;
            float duty = Math.Max(0, target - (i % 2) * 2);
            return new FanChannelStatus
            {
                Name = ch.Name, Control = ch.Control, Target = target, Duty = duty, Reported = MathF.Round(duty),
                Rpm = ch.Name == "Pump" ? 2380 : duty <= 0 ? 0 : 420 + duty * 18,
            };
        }).ToList();

        static RgbDeviceStatus Device(string name, string type, (string Zone, int Leds)[] zones, string[] modes, Func<int, string> color, Func<int, string>? led = null)
        {
            int n = zones.Sum(z => z.Leds);
            return new RgbDeviceStatus
            {
                Name = name, Type = type, Leds = n, Zones = zones.Select(z => z.Zone).ToArray(), ZoneSizes = zones.Select(z => z.Leds).ToArray(),
                Modes = modes, LedNames = Enumerable.Range(0, n).Select(i => led?.Invoke(i) ?? $"LED {i + 1}").ToArray(),
                Sample = Enumerable.Range(0, Math.Min(n, 12)).Select(i => color(i * Math.Max(1, n / 12))).ToArray(),
            };
        }
        string Wave(int i) => ColorPicker.Hex(ColorPicker.FromHsv((i * 9 + t * 20) % 360, 1, 1));
        string[] aura = ["Direct", "Static", "Breathing", "Spectrum Cycle", "Rainbow"], razer = ["Direct", "Static", "Breathing", "Spectrum Cycle", "Wave", "Reactive"];
        string[] keys = ["Esc", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0"];
        return new EngineStatus
        {
            Version = "demo", ProcessId = Environment.ProcessId, StartedUtc = DateTime.UtcNow.AddMinutes(-42), Demo = true, Renderer = "demo",
            Screens = ["gpu", "aio-top", "aio-bottom"],
            Fans = new FanStatus { Active = fans.Enabled, Channels = channels, Curves = curves },
            Rgb = new RgbStatus
            {
                Connected = true, Effect = App.Model?.Settings.Rgb.Effect ?? "static", Profiles = ["rig-green", "rig-gold", "night"],
                Devices =
                [
                    Device("ASUS ROG CROSSHAIR X870E HERO", "Motherboard", [("Case strip", 80), ("Radiator fans", 24), ("Logo", 1)], aura, Wave),
                    Device("ENE DRAM", "DRAM", [("DIMM A1", 12), ("DIMM A2", 12), ("DIMM B1", 12), ("DIMM B2", 12)], aura, Wave),
                    Device("ASUS ROG Astral RTX 5090", "GPU", [("Light bar", 20)], aura, Wave),
                    Device("ASUS ROG THOR 1200W", "PSU", [("Side panel", 18)], aura, Wave),
                    Device("Razer BlackWidow V4 Pro", "Keyboard", [("Keys", 130)], razer, Wave, i => i < keys.Length ? $"Key: {keys[i]}" : $"Key {i + 1}"),
                    Device("Razer Basilisk V3 Pro", "Mouse", [("Logo", 1), ("Scroll wheel", 1), ("Underglow", 11)], razer, _ => "#00FF00"),
                    Device("Razer Mouse Dock Pro", "Mousemat", [("Base", 1)], razer, _ => "#00FF00"),
                ],
            },
        };
    }
}
