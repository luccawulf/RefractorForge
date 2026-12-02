using System.Globalization;
using System.Text.RegularExpressions;

namespace RefractorForge.Formats;

/// <summary>
/// How many automatic backups of each map the editor keeps. Before every save the editor copies the whole level into
/// <c>%APPDATA%\RefractorForge\Backups</c> as <c>&lt;map&gt;_&lt;yyyyMMdd_HHmmss&gt;.rfa</c> (a folder level as a
/// <c>&lt;map&gt;_&lt;stamp&gt;</c> folder), and nothing ever removed them: one PC held 63 copies of al_vietnas, 34 GB.
/// <see cref="Prune"/> keeps the newest few of each map and deletes the rest.
/// </summary>
public static class BackupRetention
{
    /// <summary>The user's number: three copies of a map are enough to step back from a bad save.</summary>
    public const int Keep = 3;

    // <map>_<yyyyMMdd>_<HHmmss>[.ext] - the map name is everything before the stamp, so "al_vietnas" and
    // "al_vietnas_nights" are different maps.
    private static readonly Regex Stamped = new(@"^(?<map>.+)_(?<stamp>\d{8}_\d{6})(?<ext>\.[^.\\/]+)?$",
                                                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Delete all but the newest <paramref name="keep"/> backups of every map in <paramref name="root"/>
    /// (files and folders alike, grouped by map name and extension). Anything not named like a backup is left alone.
    /// Returns what was deleted. Deletion is permanent: freeing the space is the point.</summary>
    public static IReadOnlyList<string> Prune(string root, int keep = Keep) => Prune(root, keep, reserveFor: null);

    /// <summary>As <see cref="Prune(string,int)"/>, run BEFORE a new backup is written: the map named by
    /// <paramref name="reserveFor"/> (its level file name, e.g. "al_vietnas.rfa", or a folder level's name) keeps one
    /// fewer, so the new copy makes <paramref name="keep"/>. Pruning first is what lets a disk the old copies filled
    /// take the new one at all.</summary>
    public static IReadOnlyList<string> Prune(string root, int keep, string? reserveFor)
    {
        string? resMap = reserveFor is null ? null : Path.GetFileNameWithoutExtension(reserveFor);
        string resExt = reserveFor is null ? "" : Path.GetExtension(reserveFor);
        var deleted = new List<string>();
        if (!Directory.Exists(root)) return deleted;
        var groups = new Dictionary<string, List<(DateTime When, string Path, bool IsDir)>>(StringComparer.OrdinalIgnoreCase);
        void Consider(string path, bool isDir)
        {
            var m = Stamped.Match(Path.GetFileName(path));
            if (!m.Success) return;
            if (!DateTime.TryParseExact(m.Groups["stamp"].Value, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                                        DateTimeStyles.None, out var when)) return;
            string key = m.Groups["map"].Value + "|" + m.Groups["ext"].Value + (isDir ? "|dir" : "");
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new();
            list.Add((when, path, isDir));
        }
        foreach (var f in Directory.EnumerateFiles(root)) Consider(f, false);
        foreach (var d in Directory.EnumerateDirectories(root)) Consider(d, true);
        foreach (var (key, list) in groups)
        {
            var parts = key.Split('|');
            bool reserved = resMap is not null && string.Equals(parts[0], resMap, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(parts[1], resExt, StringComparison.OrdinalIgnoreCase);
            int k = Math.Max(0, reserved ? keep - 1 : keep);
            foreach (var (_, path, isDir) in list.OrderByDescending(e => e.When).Skip(k))
            {
                try
                {
                    if (isDir) Directory.Delete(path, recursive: true); else File.Delete(path);
                    deleted.Add(path);
                }
                catch { /* in use or read-only: leave it for the next save */ }
            }
        }
        return deleted;
    }
}
