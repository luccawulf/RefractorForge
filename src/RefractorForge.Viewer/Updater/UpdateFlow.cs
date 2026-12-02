using System.Diagnostics;

namespace RefractorForge.Viewer.Updater;

/// <summary>
/// The editor's side of an update, run off the render thread: check -> (offer) -> download + verify -> (offer a
/// restart) -> start the installer. The UI reads <see cref="Now"/> each frame and calls the Start methods on clicks.
/// An automatic check at start-up stays silent unless it finds something; one asked for from the Help menu also says
/// "up to date" or what went wrong.
/// </summary>
public sealed class UpdateFlow
{
    public enum State { Idle, Checking, UpToDate, Available, Downloading, Ready, Failed }

    private readonly UpdateClient _client;
    private readonly string _workDir;
    private volatile State _now = State.Idle;

    public UpdateFlow(string feedUrl, string? workDir = null)
    {
        _client = new UpdateClient(feedUrl, UpdateSigning.PublicKeyPem);
        _workDir = workDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RefractorForge", "updates");
    }

    public State Now => _now;
    public UpdateManifest? Offer { get; private set; }
    public string? Message { get; private set; }
    public double Progress { get; private set; }
    public string? Staging { get; private set; }
    /// <summary>The last check was asked for (Help menu), so "up to date" and errors are shown.</summary>
    public bool Manual { get; private set; }
    /// <summary>The user closed the notice; it stays closed until the next check.</summary>
    public bool Dismissed { get; set; }

    public bool Busy => _now is State.Checking or State.Downloading;

    public void StartCheck(bool manual)
    {
        if (Busy) return;
        Manual = manual; Dismissed = false; Message = null; Offer = null;
        if (UpdateVersion.Current == "dev")
        {
            Message = "This is a developer build: updates are offered to release builds only.";
            _now = State.UpToDate;
            return;
        }
        _now = State.Checking;
        _ = Task.Run(async () =>
        {
            var r = await _client.CheckAsync();
            if (r.Manifest is { } m && UpdateVersion.IsNewer(m.Version, UpdateVersion.Current)) { Offer = m; _now = State.Available; }
            else if (r.Error is not null) { Message = r.Error; _now = State.Failed; Console.WriteLine("Update check: " + r.Error); }
            else { _now = State.UpToDate; }
        });
    }

    public void StartDownload()
    {
        if (Busy || Offer is null) return;
        Progress = 0; Message = null;
        _now = State.Downloading;
        var offer = Offer;
        _ = Task.Run(async () =>
        {
            try
            {
                Staging = await _client.DownloadAsync(offer, _workDir, new Progress<double>(p => Progress = p));
                if (!File.Exists(Path.Combine(Staging, "RefractorForge.exe")))
                    throw new UpdateException("The release has no RefractorForge.exe - refused.");
                _now = State.Ready;
            }
            catch (Exception e) { Message = e.Message; Manual = true; _now = State.Failed; Console.WriteLine("Update download: " + e.Message); }
        });
    }

    /// <summary>Start the new version's installer; the caller then closes the editor. The installer waits for this
    /// process to exit before it touches a file.</summary>
    public void LaunchInstaller(string installDir)
    {
        if (_now != State.Ready || Staging is null) return;
        string inst = installDir.TrimEnd('\\', '/');
        Process.Start(new ProcessStartInfo(Path.Combine(Staging, "RefractorForge.exe"))
        {
            Arguments = $"--apply-update \"{inst}\" {Environment.ProcessId}",
            UseShellExecute = false,
            WorkingDirectory = Staging,
        });
    }
}
