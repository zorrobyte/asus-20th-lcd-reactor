using System.Management;
using System.Runtime.InteropServices;

namespace Rog20Monitor;

/// <summary>
/// Stable names for drives. LibreHardwareMonitor names a drive by its Windows disk number (<c>/nvme/3/...</c>), and
/// that number shifts when a drive is added or removed, so a fan curve on it silently moves to another drive or
/// to nothing. These aliases stay put:
///   <c>/nvme/slot:LOCATION/...</c>  whatever drive sits in that slot (LOCATION = the NVMe controller's PCI location
///                                  path, as Device Manager shows it), right for a fan that blows over a slot;
///   <c>/nvme/sn:SERIAL/...</c>      that drive wherever it goes (serial as Windows reports it; '_', '.', '-' and
///                                  spaces don't matter).
/// Any storage kind works in place of "nvme" (hdd, ssd...). <see cref="Resolve"/> maps an alias to LHM's own
/// identifier, checking that the drive model Windows has at that number is the model LHM has there, so the two
/// numberings never get mixed up after a hot-plug.
/// </summary>
public sealed class DriveIds
{
    public sealed record Drive(int Index, string Model, string Serial, string? Slot);

    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(30);
    private List<Drive>? _drives;
    private DateTime _builtAt;
    private readonly Func<string, string?> _lhmModel;

    /// <param name="lhmModel">LHM's hardware name for an identifier like "/nvme/3", or null if LHM has no such drive.</param>
    public DriveIds(Func<string, string?> lhmModel) => _lhmModel = lhmModel;

    public IReadOnlyList<Drive> Drives => _drives ??= Build();

    public static bool IsAlias(string id) => Split(id) is not null;

    /// <summary>
    /// LHM's identifier for <paramref name="id"/>: itself when it's no alias, null when the alias matches no drive
    /// (it's looked up again at most every 30 s, for a drive that shows up late).
    /// </summary>
    public string? Resolve(string id)
    {
        if (Split(id) is not { } alias) return id;
        var (kind, key, value, rest) = alias;
        var hit = Find(key, value);
        if (hit == null && DateTime.UtcNow - _builtAt > RetryEvery)
        {
            _drives = Build();
            hit = Find(key, value);
        }
        if (hit == null) return null;
        string hw = $"/{kind}/{hit.Index}";
        return Same(_lhmModel(hw), hit.Model) ? hw + rest : null;
    }

    /// <summary>The aliases of LHM's drive <paramref name="hardwareId"/> ("/nvme/3"), for --list-sensors.</summary>
    public IEnumerable<string> AliasesOf(string hardwareId)
    {
        var parts = hardwareId.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !int.TryParse(parts[1], out int index)) yield break;
        var d = Drives.FirstOrDefault(x => x.Index == index);
        if (d == null) yield break;
        if (d.Slot != null) yield return $"/{parts[0]}/slot:{d.Slot}";
        if (d.Serial.Length > 0) yield return $"/{parts[0]}/sn:{d.Serial}";
    }

    private Drive? Find(string key, string value)
    {
        var drives = Drives;
        return key == "sn"
            ? drives.FirstOrDefault(d => NormSerial(d.Serial) == NormSerial(value))
            : drives.FirstOrDefault(d => d.Slot != null && string.Equals(d.Slot, value.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>(kind, "sn"|"slot", value, the rest from the next '/') for an alias, else null.</summary>
    private static (string Kind, string Key, string Value, string Tail)? Split(string id)
    {
        id = id.Trim();
        if (!id.StartsWith('/')) return null;
        int a = id.IndexOf('/', 1);
        if (a < 0) return null;
        string kind = id[1..a];
        int b = id.IndexOf('/', a + 1);
        string seg = b < 0 ? id[(a + 1)..] : id[(a + 1)..b];
        string rest = b < 0 ? "" : id[b..];
        foreach (var key in new[] { "sn", "slot" })
            if (seg.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase) && seg.Length > key.Length + 1)
                return (kind, key, seg[(key.Length + 1)..], rest);
        return null;
    }

    public static string NormSerial(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static bool Same(string? lhm, string wmi) => lhm != null && string.Equals(lhm.Trim(), wmi.Trim(), StringComparison.OrdinalIgnoreCase);

    private List<Drive> Build()
    {
        _builtAt = DateTime.UtcNow;
        var list = new List<Drive>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Index, Model, SerialNumber, PNPDeviceID FROM Win32_DiskDrive");
            foreach (ManagementObject d in searcher.Get())
                using (d)
                {
                    if (d["Index"] is not { } idx) continue;
                    string serial = (d["SerialNumber"] as string ?? "").Trim().TrimEnd('.');
                    list.Add(new Drive(Convert.ToInt32(idx), (d["Model"] as string ?? "").Trim(), serial, SlotOf(d["PNPDeviceID"] as string)));
                }
        }
        catch (Exception e) { Console.WriteLine($"drives: reading the disk list failed: {e.Message}"); }
        return list;
    }

    // ---------------------------------------------------------------- the slot: the controller's PCI location path

    /// <summary>The first location path of the disk's parent (its NVMe/SATA controller), or null (USB drives have none).</summary>
    private static string? SlotOf(string? pnpId)
    {
        if (string.IsNullOrEmpty(pnpId)) return null;
        try
        {
            if (CM_Locate_DevNodeW(out uint dev, pnpId, 0) != 0 || CM_Get_Parent(out uint parent, dev, 0) != 0) return null;
            var key = new DevPropKey { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 37 }; // DEVPKEY_Device_LocationPaths
            uint size = 0;
            CM_Get_DevNode_PropertyW(parent, ref key, out _, null, ref size, 0);
            if (size == 0) return null;
            var buf = new byte[size];
            if (CM_Get_DevNode_PropertyW(parent, ref key, out _, buf, ref size, 0) != 0) return null;
            string first = System.Text.Encoding.Unicode.GetString(buf, 0, (int)size).Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            return first.StartsWith("PCIROOT", StringComparison.OrdinalIgnoreCase) ? first : null;
        }
        catch (Exception) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DevPropKey key, out uint type, byte[]? buffer, ref uint size, uint flags);
}
