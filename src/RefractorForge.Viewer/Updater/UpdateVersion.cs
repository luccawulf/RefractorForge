using System.Reflection;
using System.Text.RegularExpressions;

namespace RefractorForge.Viewer.Updater;

/// <summary>
/// Which release this editor is, and whether another one is newer. A release build is stamped by
/// <c>tools/pack-beta.ps1</c> (<c>-p:InformationalVersion=v0.36.0-beta</c>); the SDK may append "+commit". A build
/// without a stamp - a developer's - is "dev" and never offers to replace itself.
/// </summary>
public static class UpdateVersion
{
    private static readonly Regex Tag = new(@"^v(\d+)\.(\d+)\.(\d+)(?:-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant);

    public static string Current { get; } =
        Normalize(Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>The release tag in an informational version ("v0.35.0-beta+abc" -> "v0.35.0-beta"), else "dev".</summary>
    public static string Normalize(string? informational)
    {
        if (string.IsNullOrWhiteSpace(informational)) return "dev";
        string v = informational.Split('+')[0].Trim();
        return Tag.IsMatch(v) ? v : "dev";
    }

    public static bool TryParse(string version, out (int Major, int Minor, int Patch) v)
    {
        v = default;
        var m = Tag.Match(version ?? "");
        if (!m.Success) return false;
        v = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        return true;
    }

    /// <summary>True when <paramref name="candidate"/> is a later release than <paramref name="current"/>. A "dev"
    /// build is never offered anything; the same numbers are not newer whatever the suffix.</summary>
    public static bool IsNewer(string candidate, string current) =>
        TryParse(candidate, out var c) && TryParse(current, out var r) && c.CompareTo(r) > 0;
}
