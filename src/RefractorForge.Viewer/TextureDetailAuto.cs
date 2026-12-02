using System.Runtime.InteropServices;

namespace RefractorForge.Viewer;

/// <summary>
/// The object texture ceiling a PC gets when <c>Object texture detail</c> is on Auto, from the RAM fitted in it.
/// Object textures are the largest thing the editor uploads, and on a PC with little memory - above all one whose
/// GPU shares it - a texture-heavy map at full resolution does not draw. The user's tiers: 8 GB or less -> 512,
/// up to 16 GB -> 1024, anything more -> the map's own art (0).
/// </summary>
public static class TextureDetailAuto
{
    private const long GiB = 1L << 30;

    /// <summary>The cap for <paramref name="installedBytes"/> of RAM; 0 means Full. Unknown RAM (0) keeps Full:
    /// a guess that lowers the art on a PC that never needed it is the worse mistake.</summary>
    public static int CapForRam(long installedBytes)
    {
        if (installedBytes <= 0) return 0;
        if (installedBytes <= 8 * GiB) return 512;
        if (installedBytes <= 16 * GiB) return 1024;
        return 0;
    }

    /// <summary>RAM fitted in the PC, in whole GiB. Asked of the firmware first because that is the number on the
    /// box: a "16 GB" PC reads exactly 16, where Windows' usable figure is ~15.8 (some is kept for the GPU and the
    /// firmware) and would drop it a tier on a technicality.</summary>
    public static long InstalledRamBytes()
    {
        if (_installed > 0) return _installed;   // asked every frame the Environment panel is open
        long b = 0;
        try
        {
            if (OperatingSystem.IsWindows() && GetPhysicallyInstalledSystemMemory(out long kb) && kb > 0) b = kb * 1024;
        }
        catch { /* fall through to the runtime's figure */ }
        if (b <= 0) b = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return _installed = RoundUpToGiB(b);
    }
    private static long _installed;

    /// <summary>The Auto entry in the texture-detail list, its CHOICE first ("Auto: 1024 (16 GB)"): a closed combo
    /// shows only the start of its entry, and with the RAM first the choice itself was what got cut off.</summary>
    public static string AutoLabel(long installedBytes, string autoWord, string fullWord)
    {
        int cap = CapForRam(installedBytes);
        return $"{autoWord}: {(cap <= 0 ? fullWord : cap.ToString())} ({installedBytes >> 30} GB)";
    }

    /// <summary>"Full" for 0, else the pixel size.</summary>
    public static string Label(int cap) => cap <= 0 ? "Full" : cap.ToString();

    private static long RoundUpToGiB(long bytes) => bytes <= 0 ? GiB : (bytes + GiB - 1) / GiB * GiB;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out long totalMemoryInKilobytes);
}
