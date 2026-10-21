using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rog20Control;

/// <summary>This app's own preferences (the engine never reads them): %AppData%\Rog20Monitor\control.json.</summary>
public sealed class UiPrefs
{
    /// <summary>Rog20Monitor.exe, as last reported by a running engine.</summary>
    public string? EnginePath { get; set; }

    /// <summary>How long "show now" holds a scene before the playlist resumes; 0 = until resumed.</summary>
    public int HoldSeconds { get; set; } = 600;

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rog20Monitor", "control.json");

    public static UiPrefs Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), UiPrefsJson.Default.UiPrefs) ?? new()
                : new();
        }
        catch (Exception e) when (e is JsonException or IOException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, UiPrefsJson.Default.UiPrefs));
        }
        catch (IOException) { }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(UiPrefs))]
internal sealed partial class UiPrefsJson : JsonSerializerContext;
