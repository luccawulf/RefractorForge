using System.Diagnostics;

namespace RefractorForge.Viewer.Updater;

/// <summary>
/// Installs a staged release over the running install. An exe cannot replace itself while it runs, so "Restart to
/// update" starts the NEW exe from the staging folder with <c>--apply-update &lt;install dir&gt; &lt;old pid&gt;</c>:
/// it waits for the old editor to exit, swaps the files, and launches the installed editor again.
/// <para>
/// Only files the release ships are touched - a mapper's own textures, brushes or settings stay - and each file it
/// replaces is moved to <c>_previous\</c> first (only the latest previous version is kept). If anything fails part
/// way, every file is put back as it was, so the old version still starts.
/// </para>
/// </summary>
public static class UpdateApplier
{
    public const string PreviousDir = "_previous";

    public static void Apply(string stagingDir, string installDir)
    {
        string previous = Path.Combine(installDir, PreviousDir);
        if (Directory.Exists(previous)) Directory.Delete(previous, true);
        Directory.CreateDirectory(previous);
        var files = Directory.EnumerateFiles(stagingDir, "*", SearchOption.AllDirectories)
                             .Select(f => Path.GetRelativePath(stagingDir, f))
                             .OrderBy(r => r, StringComparer.Ordinal).ToList();
        var moved = new List<string>();     // install files moved into _previous
        var added = new List<string>();     // files the update put in place
        try
        {
            foreach (var rel in files)
            {
                string target = Path.Combine(installDir, rel);
                if (File.Exists(target))
                {
                    string keep = Path.Combine(previous, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
                    File.Move(target, keep);
                    moved.Add(rel);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(stagingDir, rel), target, overwrite: false);
                added.Add(rel);
            }
        }
        catch
        {
            foreach (var rel in added) try { File.Delete(Path.Combine(installDir, rel)); } catch { }
            foreach (var rel in moved) try { File.Move(Path.Combine(previous, rel), Path.Combine(installDir, rel), overwrite: true); } catch { }
            throw;
        }
    }

    /// <summary>Remove every downloaded / staged release under <paramref name="workDir"/> (each is the size of the
    /// whole editor), keeping loose files such as the result note. Anything still in use is left for next time.</summary>
    public static void CleanDownloads(string workDir)
    {
        if (!Directory.Exists(workDir)) return;
        foreach (var d in Directory.EnumerateDirectories(workDir))
            try { Directory.Delete(d, recursive: true); } catch { /* the installer may still be exiting */ }
    }

    /// <summary>Where the outcome of the last install is left for the editor to report on its next start.</summary>
    public static string ResultFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                                    "RefractorForge", "updates", "last-result.txt");

    /// <summary><c>--apply-update &lt;install dir&gt; &lt;old pid&gt;</c>, run from the staging folder's exe. Returns the
    /// exit code; whatever happens, the installed editor is started again.</summary>
    public static int RunFromArgs(string[] args)
    {
        if (args.Length < 3) return 2;
        string install = args[1];
        string staging = AppContext.BaseDirectory;
        string result;
        try
        {
            if (int.TryParse(args[2], out int pid))
                try
                {
                    using var old = Process.GetProcessById(pid);
                    // Still running after a minute (a dialog, a long save): touch nothing and start nothing - a second
                    // editor beside the first, on a half-swapped install, is worse than no update.
                    if (!old.WaitForExit(60_000)) return 1;
                }
                catch (ArgumentException) { /* already gone */ }
            Apply(staging, install);
            result = "ok " + UpdateVersion.Current;
        }
        catch (Exception e) { result = "failed " + e.Message; }
        try { Directory.CreateDirectory(Path.GetDirectoryName(ResultFile)!); File.WriteAllText(ResultFile, result); } catch { }
        try { Process.Start(new ProcessStartInfo(Path.Combine(install, "RefractorForge.exe")) { UseShellExecute = true, WorkingDirectory = install }); }
        catch { }
        return result.StartsWith("ok") ? 0 : 1;
    }
}
