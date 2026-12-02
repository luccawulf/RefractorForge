using System.Net;
using System.Security.Cryptography;
using System.Text;
using RefractorForge.Viewer.Updater;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// The in-editor updater. The one property that matters above all: nothing reaches the PC unless the user's own
/// signing key vouched for it - a hacked server, a tampered download or a wrong key must all be refused.
/// </summary>
public class UpdaterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rf_updater_" + Guid.NewGuid().ToString("N"));
    public UpdaterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    // ---- versions --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("v0.36.0-beta", "v0.35.0-beta", true)]
    [InlineData("v0.35.1-beta", "v0.35.0-beta", true)]
    [InlineData("v1.0.0", "v0.99.9-beta", true)]
    [InlineData("v0.35.0-beta", "v0.35.0-beta", false)]
    [InlineData("v0.34.0-beta", "v0.35.0-beta", false)]
    [InlineData("v0.36.0-beta", "dev", false)]          // a developer build never updates itself
    [InlineData("garbage", "v0.35.0-beta", false)]
    public void A_newer_version_is_offered_and_nothing_else(string candidate, string current, bool newer) =>
        Assert.Equal(newer, UpdateVersion.IsNewer(candidate, current));

    [Theory]
    [InlineData("v0.35.0-beta", "v0.35.0-beta")]
    [InlineData("v0.35.0-beta+fc81ce41f0cd", "v0.35.0-beta")]   // the SDK appends the commit
    [InlineData("1.0.0+abc123", "dev")]                         // an unstamped build
    [InlineData(null, "dev")]
    [InlineData("", "dev")]
    public void The_running_version_comes_from_the_stamp(string? informational, string version) =>
        Assert.Equal(version, UpdateVersion.Normalize(informational));

    // ---- signing ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_signature_from_the_key_verifies()
    {
        var (priv, pub) = UpdateSigning.NewKeyPair();
        var data = Encoding.UTF8.GetBytes("{\"version\":\"v0.36.0-beta\"}");
        Assert.True(UpdateSigning.Verify(data, UpdateSigning.Sign(data, priv), pub));
    }

    [Fact]
    public void A_changed_byte_a_wrong_key_or_a_garbage_signature_is_refused()
    {
        var (priv, pub) = UpdateSigning.NewKeyPair();
        var (_, otherPub) = UpdateSigning.NewKeyPair();
        var data = Encoding.UTF8.GetBytes("{\"version\":\"v0.36.0-beta\"}");
        string sig = UpdateSigning.Sign(data, priv);
        var tampered = (byte[])data.Clone(); tampered[5] ^= 1;
        Assert.False(UpdateSigning.Verify(tampered, sig, pub));
        Assert.False(UpdateSigning.Verify(data, sig, otherPub));
        Assert.False(UpdateSigning.Verify(data, "not base64 !!", pub));
        Assert.False(UpdateSigning.Verify(data, Convert.ToBase64String(new byte[64]), pub));
        Assert.False(UpdateSigning.Verify(data, sig, "not a key"));
    }

    [Fact]
    public void The_built_in_key_is_a_real_p256_public_key()
    {
        using var k = ECDsa.Create();
        k.ImportFromPem(UpdateSigning.PublicKeyPem);
        Assert.Equal(256, k.KeySize);
    }

    // ---- manifest --------------------------------------------------------------------------------------------

    private static byte[] Json(string s) => Encoding.UTF8.GetBytes(s);
    private const string Sha = "a3f5c1b2d4e6f7089a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f6071";

    [Fact]
    public void A_complete_manifest_parses()
    {
        var m = UpdateManifest.Parse(Json($"{{\"version\":\"v0.36.0-beta\",\"zip\":\"RefractorForge-v0.36.0-beta-win-x64.zip\",\"size\":1234,\"sha256\":\"{Sha}\",\"notes\":\"Flybys.\"}}"));
        Assert.NotNull(m);
        Assert.Equal("v0.36.0-beta", m!.Version);
        Assert.Equal(1234, m.Size);
        Assert.Equal(Sha, m.Sha256);
    }

    [Theory]
    [InlineData("{\"zip\":\"a.zip\",\"size\":1,\"sha256\":\"" + Sha + "\"}")]                           // no version
    [InlineData("{\"version\":\"v1.0.0\",\"zip\":\"a.zip\",\"size\":1,\"sha256\":\"xyz\"}")]               // not a sha
    [InlineData("{\"version\":\"v1.0.0\",\"zip\":\"../evil.zip\",\"size\":1,\"sha256\":\"" + Sha + "\"}")] // a path
    [InlineData("{\"version\":\"v1.0.0\",\"zip\":\"a.exe\",\"size\":1,\"sha256\":\"" + Sha + "\"}")]      // not a zip
    [InlineData("{\"version\":\"v1.0.0\",\"zip\":\"a.zip\",\"size\":0,\"sha256\":\"" + Sha + "\"}")]       // no size
    [InlineData("not json")]
    public void A_manifest_missing_anything_or_naming_a_path_is_refused(string json) =>
        Assert.Null(UpdateManifest.Parse(Json(json)));

    // ---- client: check + verified download, against a local feed ---------------------------------------------

    /// <summary>A tiny HTTP feed on localhost: path -> bytes.</summary>
    private sealed class Feed : IDisposable
    {
        private readonly HttpListener _l = new();
        public readonly Dictionary<string, byte[]> Files = new();
        public string Url { get; }
        public Feed()
        {
            for (int tries = 0; ; tries++)
            {
                int port = Random.Shared.Next(20000, 60000);
                Url = $"http://localhost:{port}/rf/updates/";
                try { _l.Prefixes.Clear(); _l.Prefixes.Add(Url); _l.Start(); break; }
                catch (HttpListenerException) when (tries < 20) { }
            }
            _ = Task.Run(async () =>
            {
                while (_l.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _l.GetContextAsync(); } catch { return; }
                    string name = c.Request.Url!.AbsolutePath.Split('/').Last();
                    if (Files.TryGetValue(name, out var b)) { c.Response.ContentLength64 = b.Length; c.Response.OutputStream.Write(b); }
                    else c.Response.StatusCode = 404;
                    c.Response.Close();
                }
            });
        }
        public void Dispose() { try { _l.Stop(); _l.Close(); } catch { } }
    }

    private static byte[] ZipWith(params (string Name, string Text)[] files)
    {
        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            foreach (var (n, t) in files) { using var s = z.CreateEntry(n).Open(); s.Write(Encoding.UTF8.GetBytes(t)); }
        return ms.ToArray();
    }

    private static (Feed Feed, UpdateManifest M, string Pub) Publish(byte[] zip, Action<Feed, byte[], string>? tamper = null)
    {
        var (priv, pub) = UpdateSigning.NewKeyPair();
        var m = new UpdateManifest("v0.36.0-beta", "RefractorForge-v0.36.0-beta-win-x64.zip", zip.Length,
                                   Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant(), "test");
        var json = m.ToJson();
        var f = new Feed();
        f.Files["latest.json"] = json;
        f.Files["latest.json.sig"] = Encoding.ASCII.GetBytes(UpdateSigning.Sign(json, priv));
        f.Files[m.Zip] = zip;
        tamper?.Invoke(f, json, priv);
        return (f, m, pub);
    }

    [Fact]
    public async Task A_signed_release_is_found_downloaded_checked_and_unpacked()
    {
        var (feed, m, pub) = Publish(ZipWith(("RefractorForge.exe", "new exe"), ("lang/ja.json", "{}")));
        using (feed)
        {
            var client = new UpdateClient(feed.Url, pub);
            var check = await client.CheckAsync();
            Assert.Null(check.Error);
            Assert.Equal("v0.36.0-beta", check.Manifest!.Version);
            string staging = await client.DownloadAsync(check.Manifest, _dir);
            Assert.Equal("new exe", File.ReadAllText(Path.Combine(staging, "RefractorForge.exe")));
            Assert.True(File.Exists(Path.Combine(staging, "lang", "ja.json")));
        }
    }

    [Fact]
    public async Task A_manifest_not_signed_by_the_key_is_refused()
    {
        var (feed, _, _) = Publish(ZipWith(("a.txt", "x")));
        var (_, otherPub) = UpdateSigning.NewKeyPair();
        using (feed)
        {
            var check = await new UpdateClient(feed.Url, otherPub).CheckAsync();
            Assert.Null(check.Manifest);
            Assert.NotNull(check.Error);
        }
    }

    [Fact]
    public async Task A_zip_that_differs_from_the_signed_one_is_refused_and_removed()
    {
        var zip = ZipWith(("RefractorForge.exe", "new exe"));
        var (feed, m, pub) = Publish(zip, (f, _, _) => { var bad = (byte[])zip.Clone(); bad[^5] ^= 0x40; f.Files["RefractorForge-v0.36.0-beta-win-x64.zip"] = bad; });
        using (feed)
        {
            var client = new UpdateClient(feed.Url, pub);
            var check = await client.CheckAsync();
            await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(check.Manifest!, _dir));
            Assert.Empty(Directory.GetFiles(_dir, "*.zip", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(_dir, "RefractorForge.exe", SearchOption.AllDirectories));
        }
    }

    [Fact]
    public async Task A_zip_entry_that_climbs_out_of_the_staging_folder_is_refused()
    {
        var (feed, _, pub) = Publish(ZipWith(("../../escaped.txt", "x")));
        using (feed)
        {
            var client = new UpdateClient(feed.Url, pub);
            var check = await client.CheckAsync();
            await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(check.Manifest!, _dir));
            Assert.False(File.Exists(Path.Combine(_dir, "..", "escaped.txt")));
        }
    }

    // ---- applier: swap the files in, keep the old ones, undo on failure ---------------------------------------

    private string Put(string root, string rel, string text)
    {
        string p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    private (string Staging, string Install) Installed()
    {
        string install = Path.Combine(_dir, "install"), staging = Path.Combine(_dir, "staging");
        Put(install, "RefractorForge.exe", "old exe"); Put(install, "lang/ja.json", "old ja");
        Put(install, "TerrainTextures/Grass/mine.bmp", "the mapper's own");   // not shipped by the update
        Put(install, "refractorforge.json", "the mapper's settings");
        Put(staging, "RefractorForge.exe", "new exe"); Put(staging, "lang/ja.json", "new ja"); Put(staging, "NEW.md", "new file");
        return (staging, install);
    }

    [Fact]
    public void Applying_replaces_shipped_files_keeps_the_mappers_own_and_saves_the_old_ones()
    {
        var (staging, install) = Installed();
        UpdateApplier.Apply(staging, install);
        Assert.Equal("new exe", File.ReadAllText(Path.Combine(install, "RefractorForge.exe")));
        Assert.Equal("new ja", File.ReadAllText(Path.Combine(install, "lang", "ja.json")));
        Assert.Equal("new file", File.ReadAllText(Path.Combine(install, "NEW.md")));
        Assert.Equal("the mapper's own", File.ReadAllText(Path.Combine(install, "TerrainTextures", "Grass", "mine.bmp")));
        Assert.Equal("the mapper's settings", File.ReadAllText(Path.Combine(install, "refractorforge.json")));
        Assert.Equal("old exe", File.ReadAllText(Path.Combine(install, "_previous", "RefractorForge.exe")));
        Assert.Equal("old ja", File.ReadAllText(Path.Combine(install, "_previous", "lang", "ja.json")));
    }

    [Fact]
    public void Only_the_most_recent_previous_version_is_kept()
    {
        var (staging, install) = Installed();
        Put(install, "_previous/RefractorForge.exe", "an even older exe");
        Put(install, "_previous/gone.dll", "from two versions ago");
        UpdateApplier.Apply(staging, install);
        Assert.Equal("old exe", File.ReadAllText(Path.Combine(install, "_previous", "RefractorForge.exe")));
        Assert.False(File.Exists(Path.Combine(install, "_previous", "gone.dll")));
    }

    [Fact]
    public void A_file_that_cannot_be_replaced_rolls_everything_back()
    {
        var (staging, install) = Installed();
        // "lang/ja.json" sorts after "RefractorForge.exe"? No - order is ordinal on the relative path: "NEW.md",
        // "RefractorForge.exe", "lang/ja.json". Lock the LAST one so the first two have already been swapped.
        using (new FileStream(Path.Combine(install, "lang", "ja.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<Exception>(() => UpdateApplier.Apply(staging, install));
        Assert.Equal("old exe", File.ReadAllText(Path.Combine(install, "RefractorForge.exe")));
        Assert.Equal("old ja", File.ReadAllText(Path.Combine(install, "lang", "ja.json")));
        Assert.False(File.Exists(Path.Combine(install, "NEW.md")));
        Assert.Equal("the mapper's own", File.ReadAllText(Path.Combine(install, "TerrainTextures", "Grass", "mine.bmp")));
    }

    [Fact]
    public void After_an_install_the_downloads_are_cleared_but_a_note_is_kept()
    {
        // A staged release is the size of the whole editor; leaving one per update behind is the disk creep the
        // backups had. The result note beside them is the next start's to read, so it stays.
        string work = Path.Combine(_dir, "updates");
        Put(work, "v0.36.0-beta/staging/RefractorForge.exe", "x");
        Put(work, "v0.35.0-beta/staging/RefractorForge.exe", "x");
        Put(work, "last-result.txt", "ok v0.36.0-beta");
        UpdateApplier.CleanDownloads(work);
        Assert.Empty(Directory.GetDirectories(work));
        Assert.True(File.Exists(Path.Combine(work, "last-result.txt")));
        UpdateApplier.CleanDownloads(Path.Combine(_dir, "nope"));   // a folder that is not there is fine
    }

    [Fact]
    public async Task An_unreachable_server_is_an_answer_not_an_exception()
    {
        var check = await new UpdateClient("http://localhost:1/rf/updates/", UpdateSigning.PublicKeyPem).CheckAsync();
        Assert.Null(check.Manifest);
        Assert.NotNull(check.Error);
    }
}
