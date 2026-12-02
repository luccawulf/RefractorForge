using System.Text.Json;
using System.Text.RegularExpressions;

namespace RefractorForge.Viewer.Updater;

/// <summary>
/// <c>latest.json</c> on the update server: which release is current and the exact zip that carries it. The editor
/// only reads one whose signature (<c>latest.json.sig</c>) verifies; the zip is then trusted through the size and
/// SHA-256 named here. Anything incomplete, or a zip name that is a path rather than a file name, is refused.
/// </summary>
public sealed record UpdateManifest(string Version, string Zip, long Size, string Sha256, string Notes)
{
    private static readonly Regex Hex64 = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    private static readonly Regex ZipName = new(@"^[A-Za-z0-9][A-Za-z0-9._-]*\.zip$", RegexOptions.CultureInvariant);

    public static UpdateManifest? Parse(byte[] json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            var r = d.RootElement;
            string? S(string n) => r.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            string? version = S("version"), zip = S("zip"), sha = S("sha256")?.ToLowerInvariant();
            long size = r.TryGetProperty("size", out var se) && se.ValueKind == JsonValueKind.Number && se.TryGetInt64(out var sz) ? sz : 0;
            if (version is null || !UpdateVersion.TryParse(version, out _)) return null;
            if (zip is null || !ZipName.IsMatch(zip)) return null;
            if (sha is null || !Hex64.IsMatch(sha)) return null;
            if (size <= 0) return null;
            return new UpdateManifest(version, zip, size, sha, S("notes") ?? "");
        }
        catch { return null; }
    }

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(
        new { version = Version, zip = Zip, size = Size, sha256 = Sha256, notes = Notes },
        new JsonSerializerOptions { WriteIndented = true });
}
