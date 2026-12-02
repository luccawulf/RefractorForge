using RefractorForge.Viewer;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// Object texture detail picks itself from the RAM fitted in the PC: 8 GB or less gets 512, up to 16 GB gets 1024,
/// anything more keeps the map's own art (0 = Full). The boundaries are the user's own numbers, so they are pinned.
/// </summary>
public class TextureDetailAutoTests
{
    private const long GiB = 1L << 30;

    [Theory]
    [InlineData(4 * GiB, 512)]
    [InlineData(8 * GiB, 512)]
    [InlineData(8 * GiB + 1, 1024)]
    [InlineData(12 * GiB, 1024)]
    [InlineData(16 * GiB, 1024)]
    [InlineData(16 * GiB + (1L << 20), 0)]
    [InlineData(32 * GiB, 0)]
    [InlineData(64 * GiB, 0)]
    public void Cap_follows_the_installed_ram_tiers(long ram, int cap) =>
        Assert.Equal(cap, TextureDetailAuto.CapForRam(ram));

    [Fact]
    public void Unknown_ram_keeps_the_full_art() => Assert.Equal(0, TextureDetailAuto.CapForRam(0));

    [Theory]
    [InlineData(16 * GiB, "Auto: 1024 (16 GB)")]
    [InlineData(32 * GiB, "Auto: Full (32 GB)")]
    [InlineData(8 * GiB, "Auto: 512 (8 GB)")]
    public void The_auto_entry_names_its_choice_first(long ram, string label) =>
        // A closed combo shows only the start of its entry; with the RAM first the choice itself was cut off at 1.3x.
        Assert.Equal(label, TextureDetailAuto.AutoLabel(ram, "Auto", "Full"));

    [Fact]
    public void The_installed_ram_is_read_as_a_whole_number_of_gigabytes()
    {
        long ram = TextureDetailAuto.InstalledRamBytes();
        Assert.True(ram >= GiB, $"read {ram} bytes");
        Assert.Equal(0, ram % GiB);
    }

    [Theory]
    [InlineData(null, null, true)]      // a fresh install: Auto
    [InlineData(null, 0, true)]         // an old prefs.json at the old default (Full): cannot be told from a choice -> Auto
    [InlineData(null, 1024, false)]     // an old prefs.json with a size picked by hand: kept
    [InlineData(null, 512, false)]
    [InlineData(false, 0, false)]       // Full picked by hand under the new build: kept
    [InlineData(true, 512, true)]
    public void Saved_prefs_migrate_to_auto_only_when_nothing_was_chosen(bool? savedAuto, int? savedCap, bool auto) =>
        Assert.Equal(auto, AppPrefs.AutoFromSaved(savedAuto, savedCap));
}
