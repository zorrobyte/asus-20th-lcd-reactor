using System.Text.RegularExpressions;

namespace Rog20Monitor;

/// <summary>
/// Display names for games. Steam games get their store name from the appmanifest_*.acf files of the library
/// they're installed in (each pairs "name" with the "installdir" under steamapps\common), tidied up:
/// "HELLDIVERS™ 2" -> "Helldivers 2". Anything else falls back to the exe name split into words.
/// </summary>
public static class GameNames
{
    private static readonly TimeSpan Refresh = TimeSpan.FromMinutes(5); // picks up newly installed games
    private static readonly object Lock = new();
    // steamapps folder -> (when read, installdir -> name)
    private static readonly Dictionary<string, (DateTime Read, Dictionary<string, string> Names)> Libraries =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Minor = new(StringComparer.OrdinalIgnoreCase)
        { "a", "an", "and", "as", "at", "by", "for", "in", "of", "on", "or", "the", "to", "vs" };

    public static string For(string? exePath, string processName) =>
        (exePath != null ? Steam(exePath) : null) ?? SplitWords(Path.GetFileNameWithoutExtension(processName));

    /// <summary>"CrimsonDesert" -> "Crimson Desert", "eldenring_x64" -> "eldenring x64".</summary>
    public static string SplitWords(string exe) =>
        Regex.Replace(exe.Replace('_', ' ').Replace('-', ' '), "(?<=[a-z])(?=[A-Z])", " ");

    private static string? Steam(string exePath)
    {
        const string common = @"\steamapps\common\";
        int i = exePath.IndexOf(common, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        string steamapps = exePath[..(i + @"\steamapps".Length)];
        string rest = exePath[(i + common.Length)..];
        int slash = rest.IndexOf('\\');
        if (slash <= 0) return null;
        string installDir = rest[..slash];

        lock (Lock)
        {
            if (!Libraries.TryGetValue(steamapps, out var lib) || DateTime.UtcNow - lib.Read > Refresh)
                Libraries[steamapps] = lib = (DateTime.UtcNow, ReadLibrary(steamapps));
            return lib.Names.GetValueOrDefault(installDir);
        }
    }

    private static Dictionary<string, string> ReadLibrary(string steamapps)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var acf in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
            {
                try
                {
                    string text = File.ReadAllText(acf);
                    string? name = Field(text, "name"), dir = Field(text, "installdir");
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(dir)) names[dir] = Tidy(name);
                }
                catch (IOException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return names;
    }

    /// <summary>A top-level "key" "value" pair of a Valve KeyValues file (values escape \" and \\).</summary>
    private static string? Field(string text, string key)
    {
        var m = Regex.Match(text, $"\"{key}\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\") : null;
    }

    /// <summary>
    /// Drops ™/®/© and title-cases shouting: every all-caps word of 4+ letters ("METAL GEAR" -> "Metal Gear"),
    /// and when the whole name is in capitals, short words too ("ON THE BEACH" -> "On the Beach"). Short caps
    /// words in an otherwise normal name are kept as acronyms ("ARC Raiders"), and so are Roman numerals.
    /// </summary>
    public static string Tidy(string name)
    {
        name = Regex.Replace(name.Replace("™", "").Replace("®", "").Replace("©", ""), @"\s+", " ").Trim();
        bool shouting = !name.Any(char.IsLower);
        var words = name.Split(' ');
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i];
            var letters = new string(w.Where(char.IsLetter).ToArray());
            if (letters.Length < 2 || letters.Any(char.IsLower) || Regex.IsMatch(letters, "^[IVXLC]+$")) continue;
            bool startsPhrase = i == 0 || words[i - 1].EndsWith(':') || words[i - 1] is "-" or "–" or "—";
            if (shouting && Minor.Contains(letters) && !startsPhrase) words[i] = w.ToLowerInvariant();
            else if (shouting || letters.Length >= 4) words[i] = Capitalize(w);
        }
        return string.Join(' ', words);
    }

    /// <summary>"CLANCY'S" -> "Clancy's": the first letter stays upper case, the rest goes lower.</summary>
    private static string Capitalize(string w)
    {
        int first = w.IndexOf(w.First(char.IsLetter));
        return w[..(first + 1)] + w[(first + 1)..].ToLowerInvariant();
    }
}
