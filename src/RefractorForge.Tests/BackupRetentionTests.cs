using RefractorForge.Formats;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// The editor copies the whole level into %APPDATA%\RefractorForge\Backups before every save, and nothing ever
/// removed them: one PC held 63 copies of al_vietnas (34 GB). Each map now keeps its newest three. These pin which
/// files count as "a backup of that map" - a near-namesake map, an unrelated file and a folder level's backups must
/// each be judged on their own.
/// </summary>
public class BackupRetentionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rf_backup_retention_" + Guid.NewGuid().ToString("N"));

    public BackupRetentionTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string File_(string name) { var p = Path.Combine(_dir, name); File.WriteAllText(p, name); return p; }
    private string Dir_(string name) { var p = Path.Combine(_dir, name); Directory.CreateDirectory(p); File.WriteAllText(Path.Combine(p, "Init.con"), "x"); return p; }
    private bool Has(string name) => File.Exists(Path.Combine(_dir, name)) || Directory.Exists(Path.Combine(_dir, name));

    [Fact]
    public void Each_map_keeps_its_three_newest_backups()
    {
        foreach (var s in new[] { "20261101_090000", "20261115_120000", "20261201_080000", "20261202_101500", "20261202_173000" })
            File_($"al_vietnas_{s}.rfa");
        var gone = BackupRetention.Prune(_dir, 3);
        Assert.Equal(2, gone.Count);
        Assert.False(Has("al_vietnas_20261101_090000.rfa"));
        Assert.False(Has("al_vietnas_20261115_120000.rfa"));
        Assert.True(Has("al_vietnas_20261201_080000.rfa") && Has("al_vietnas_20261202_101500.rfa") && Has("al_vietnas_20261202_173000.rfa"));
    }

    [Fact]
    public void A_map_whose_name_starts_like_another_is_counted_on_its_own()
    {
        foreach (var s in new[] { "20261101_090000", "20261102_090000", "20261103_090000" }) File_($"al_vietnas_{s}.rfa");
        foreach (var s in new[] { "20261104_090000", "20261105_090000" }) File_($"al_vietnas_nights_{s}.rfa");
        Assert.Empty(BackupRetention.Prune(_dir, 3));
        Assert.Equal(5, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public void Anything_that_is_not_a_timestamped_backup_is_left_alone()
    {
        File_("notes.txt"); File_("al_vietnas.rfa"); File_("al_vietnas_old.rfa"); File_("al_vietnas_2026_copy.rfa");
        for (int d = 1; d <= 5; d++) File_($"Hue_2026110{d}_120000.rfa");
        BackupRetention.Prune(_dir, 3);
        Assert.True(Has("notes.txt") && Has("al_vietnas.rfa") && Has("al_vietnas_old.rfa") && Has("al_vietnas_2026_copy.rfa"));
        Assert.Equal(3, Directory.GetFiles(_dir, "Hue_*").Length);
    }

    [Fact]
    public void A_folder_levels_backups_are_trimmed_the_same_way()
    {
        for (int d = 1; d <= 4; d++) Dir_($"Operation_Irving_2026110{d}_120000");
        var gone = BackupRetention.Prune(_dir, 3);
        Assert.Single(gone);
        Assert.False(Has("Operation_Irving_20261101_120000"));
        Assert.Equal(3, Directory.GetDirectories(_dir).Length);
    }

    [Fact]
    public void The_map_about_to_be_backed_up_keeps_room_for_its_new_copy()
    {
        // Pruned BEFORE the copy: on a disk the old copies have filled, copying first failed and the prune that
        // would have made room never ran. So the map being saved keeps two, and the new one makes three.
        foreach (var s in new[] { "20261101_090000", "20261102_090000", "20261103_090000" }) File_($"al_vietnas_{s}.rfa");
        foreach (var s in new[] { "20261101_090000", "20261102_090000", "20261103_090000" }) File_($"Hue_{s}.rfa");
        BackupRetention.Prune(_dir, 3, reserveFor: "al_vietnas.rfa");
        Assert.Equal(2, Directory.GetFiles(_dir, "al_vietnas_*").Length);
        Assert.False(Has("al_vietnas_20261101_090000.rfa"));
        Assert.Equal(3, Directory.GetFiles(_dir, "Hue_*").Length);
    }

    [Fact]
    public void A_missing_backup_folder_is_not_an_error() =>
        Assert.Empty(BackupRetention.Prune(Path.Combine(_dir, "nope"), 3));
}
