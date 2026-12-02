using System.Security.Cryptography;

namespace RefractorForge.Viewer.Updater;

/// <summary>
/// The updater's command-line entry points, run before any window exists:
/// <list type="bullet">
/// <item><c>--apply-update &lt;install dir&gt; &lt;pid&gt;</c> - install a staged release (<see cref="UpdateApplier"/>).</item>
/// <item><c>--update-keygen &lt;key file&gt;</c> - make the release key pair once (never overwrites); prints the public key.</item>
/// <item><c>--update-sign &lt;zip&gt; &lt;version&gt; &lt;key file&gt; &lt;out dir&gt; [notes]</c> - write <c>latest.json</c> +
/// <c>latest.json.sig</c> for a release zip. Refuses a key that is not the one this editor trusts, so a release can
/// never be published that installed editors would reject.</item>
/// </list>
/// <c>tools/publish-update.ps1</c> drives the last two.
/// </summary>
public static class UpdateCli
{
    public static int Run(string[] args)
    {
        try
        {
            switch (args[0])
            {
                case "--apply-update":
                    return UpdateApplier.RunFromArgs(args);

                case "--update-keygen" when args.Length >= 2:
                {
                    if (File.Exists(args[1])) { Console.Error.WriteLine($"{args[1]} already exists - not replaced."); return 1; }
                    var (priv, pub) = UpdateSigning.NewKeyPair();
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
                    File.WriteAllText(args[1], priv);
                    Console.WriteLine("Private key written to " + args[1] + " - back it up; never share it.");
                    Console.WriteLine("Public key (put this in UpdateSigning.PublicKeyPem):\n" + pub);
                    return 0;
                }

                case "--update-sign" when args.Length >= 5:
                {
                    string zip = args[1], version = args[2], keyFile = args[3], outDir = args[4];
                    string notes = args.Length > 5 ? args[5] : "";
                    if (!UpdateVersion.TryParse(version, out _)) { Console.Error.WriteLine($"'{version}' is not a release tag like v0.36.0-beta."); return 1; }
                    byte[] bytes = File.ReadAllBytes(zip);
                    var m = new UpdateManifest(version, Path.GetFileName(zip), bytes.Length,
                                               Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), notes);
                    if (UpdateManifest.Parse(m.ToJson()) is null) { Console.Error.WriteLine($"'{m.Zip}' is not a usable release file name."); return 1; }
                    byte[] json = m.ToJson();
                    string sig = UpdateSigning.Sign(json, File.ReadAllText(keyFile));
                    if (!UpdateSigning.Verify(json, sig, UpdateSigning.PublicKeyPem))
                    { Console.Error.WriteLine("That key is not the release key this editor trusts - nothing written."); return 1; }
                    Directory.CreateDirectory(outDir);
                    File.WriteAllBytes(Path.Combine(outDir, "latest.json"), json);
                    File.WriteAllText(Path.Combine(outDir, "latest.json.sig"), sig);
                    Console.WriteLine($"Signed {m.Zip}: {version}, {m.Size:N0} bytes, sha256 {m.Sha256}");
                    return 0;
                }
            }
            Console.Error.WriteLine("usage: --apply-update <dir> <pid> | --update-keygen <key> | --update-sign <zip> <version> <key> <outdir> [notes]");
            return 2;
        }
        catch (Exception e) { Console.Error.WriteLine("error: " + e.Message); return 1; }
    }
}
