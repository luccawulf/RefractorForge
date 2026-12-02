using System.IO.Compression;
using System.Security.Cryptography;

namespace RefractorForge.Viewer.Updater;

/// <summary>An update step that failed, with a message fit to show the user as it is.</summary>
public sealed class UpdateException(string message) : Exception(message);

/// <summary>What a check found: a newer-or-not release the user's key vouches for, or why there is none.</summary>
public sealed record UpdateCheck(UpdateManifest? Manifest, string? Error);

/// <summary>
/// Talks to the update feed: fetches <c>latest.json</c> + its signature and trusts it only if the release key signed
/// it, then downloads the zip it names and keeps it only if its size and SHA-256 are the signed ones, then unpacks it
/// to a staging folder (refusing any entry that would land outside it). Nothing here runs or installs anything.
/// </summary>
public sealed class UpdateClient
{
    /// <summary>The user's server (nginx, HTTPS on the IP with a Let's Encrypt certificate).</summary>
    public const string DefaultFeed = "https://188.245.154.232/refractorforge/updates/";

    private readonly string _feed;
    private readonly string _publicPem;
    private readonly HttpClient _http;

    public UpdateClient(string feedUrl, string publicPem, HttpClient? http = null)
    {
        _feed = feedUrl.EndsWith('/') ? feedUrl : feedUrl + "/";
        _publicPem = publicPem;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    }

    /// <summary>Never throws: a server that is down, slow or lying is an answer with an <see cref="UpdateCheck.Error"/>.</summary>
    public async Task<UpdateCheck> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            byte[] json = await GetSmall("latest.json", 64 * 1024, ct);
            string sig = System.Text.Encoding.ASCII.GetString(await GetSmall("latest.json.sig", 4 * 1024, ct));
            if (!UpdateSigning.Verify(json, sig, _publicPem))
                return new UpdateCheck(null, "The update server's release is not signed with the RefractorForge release key - ignored.");
            return UpdateManifest.Parse(json) is { } m ? new UpdateCheck(m, null)
                                                     : new UpdateCheck(null, "The update server's release description is incomplete - ignored.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UpdateException)
        {
            return new UpdateCheck(null, "Could not reach the update server: " + e.Message);
        }
    }

    /// <summary>Download, verify and unpack <paramref name="m"/> under <paramref name="workDir"/>; returns the staging
    /// folder. On any failure everything downloaded is removed and an <see cref="UpdateException"/> says why.</summary>
    public async Task<string> DownloadAsync(UpdateManifest m, string workDir, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        string dir = Path.Combine(workDir, m.Version);
        string zipPath = Path.Combine(dir, m.Zip);
        string staging = Path.Combine(dir, "staging");
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            using (var resp = await _http.GetAsync(_feed + Uri.EscapeDataString(m.Zip), HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (!resp.IsSuccessStatusCode) throw new UpdateException($"The update server has no {m.Zip} ({(int)resp.StatusCode}).");
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(zipPath);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buf = new byte[1 << 16];
                long got = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    got += n;
                    if (got > m.Size) throw new UpdateException("The download is larger than the signed release - refused.");
                    sha.AppendData(buf, 0, n);
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    progress?.Report((double)got / m.Size);
                }
                if (got != m.Size) throw new UpdateException("The download is shorter than the signed release - refused.");
                if (Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() != m.Sha256)
                    throw new UpdateException("The download does not match the signed release (SHA-256) - refused.");
            }
            Directory.CreateDirectory(staging);
            string root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
            using (var z = ZipFile.OpenRead(zipPath))
                foreach (var e in z.Entries)
                {
                    string to = Path.GetFullPath(Path.Combine(staging, e.FullName));
                    if (!to.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new UpdateException("The release zip names a file outside its own folder - refused.");
                    if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(to); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    e.ExtractToFile(to, overwrite: true);
                }
            File.Delete(zipPath);   // the staging folder is what gets installed; the zip has done its job
            return staging;
        }
        catch (Exception e)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            if (e is UpdateException) throw;
            throw new UpdateException("The download failed: " + e.Message);
        }
    }

    private async Task<byte[]> GetSmall(string name, int max, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(_feed + name, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode) throw new UpdateException($"{name}: HTTP {(int)resp.StatusCode}");
        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            if (ms.Length + n > max) throw new UpdateException($"{name} is larger than any release description.");
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }
}
