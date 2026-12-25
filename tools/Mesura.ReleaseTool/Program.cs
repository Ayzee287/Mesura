using System.Globalization;
using System.Security.Cryptography;
using Mesura.Core.Update;

namespace Mesura.ReleaseTool;

/// <summary>
/// <c>mesura-release keygen --dir &lt;folder&gt;</c> makes the update signing key pair (once; the folder must be outside the repository).
/// <c>mesura-release manifest ...</c> writes <c>update-&lt;channel&gt;.json</c> and its <c>.sig</c> for a release's installer.
/// <c>mesura-release verify ...</c> checks a manifest and signature against a public key, as the app would.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                return Usage();
            }

            var options = Options(args.Skip(1));
            return args[0] switch
            {
                "keygen" => KeyGen(options),
                "manifest" => Manifest(options),
                "verify" => Verify(options),
                "keycheck" => KeyCheck(options),
                "check" => CheckRules(options),
                _ => Usage(),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or FormatException or InvalidOperationException)
        {
            Console.Error.WriteLine("mesura-release: " + e.Message);
            return 1;
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("""
            mesura-release keygen   --dir <folder outside the repository> [--kind test]   (test: the TEST pair of the update end-to-end runs, D-105)
            mesura-release manifest --channel stable|preview --version <x.y.z[-rcN]> --msi <file> --url <https url of the msi>
                                    [--msi-ru <file> --url-ru <https url of the Russian msi>]
                                    --notes-en <file> [--notes-ru <file>] --key <update-signing.pk8> --out <folder>
                                    [--days 180] [--arch x64]
            mesura-release keycheck --key <update-signing.pk8>      (does this private key belong to a public key the app trusts? prints no secret)
            mesura-release verify   --manifest <file> --sig <file> [--pub <base64 public key or file>]
                                    (without --pub: against the production keys only; a manifest signed with the TEST key is named and refused)
            mesura-release check    --stable <update-stable.json> --preview <update-preview.json> [--candidate <new manifest>]
                                    (the publication rules R1-R6 of docs/updates.md: both manifests present, preview names the newest release,
                                    one version one package, 90 days to expiry, sequences only rise; and each manifest's signature, read from
                                    <manifest>.sig beside it, made by a production key and not the TEST key (D-105); exit 4 when a rule is broken)
            """);
        return 2;
    }

    private static Dictionary<string, string> Options(IEnumerable<string> args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var list = args.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            if (!list[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= list.Count)
            {
                throw new ArgumentException($"Unexpected argument '{list[i]}'.");
            }

            map[list[i][2..]] = list[++i];
        }

        return map;
    }

    private static string Need(Dictionary<string, string> o, string name) =>
        o.TryGetValue(name, out var value) && value.Length > 0 ? value : throw new ArgumentException($"--{name} is required.");

    private static int KeyGen(Dictionary<string, string> o)
    {
        var dir = Path.GetFullPath(Need(o, "dir"));
        var repo = AppContext.BaseDirectory;
        if (Directory.Exists(Path.Combine(dir, ".git")) || IsInsideGit(dir))
        {
            throw new ArgumentException("The signing key must be kept outside any git repository.");
        }

        // D-105: --kind test makes the TEST pair for update end-to-end runs (update-signing-test.*), trusted only by a build made with -p:MesuraTestUpdateKey=true.
        var kind = o.TryGetValue("kind", out var k) ? k.ToLowerInvariant() : "production";
        if (kind is not ("production" or "test"))
        {
            throw new ArgumentException("--kind is production or test.");
        }

        var baseName = kind == "test" ? "update-signing-test" : "update-signing";
        Directory.CreateDirectory(dir);
        var privatePath = Path.Combine(dir, baseName + ".pk8");
        if (File.Exists(privatePath))
        {
            throw new InvalidOperationException($"{privatePath} already exists: a signing key is made once. Delete it by hand if you mean to replace it (every installed app then needs the new public key).");
        }

        var (priv, pub) = UpdateSignature.NewKeyPair();
        File.WriteAllBytes(privatePath, priv);
        File.WriteAllText(Path.Combine(dir, baseName + ".pub"), Convert.ToBase64String(pub));
        Console.WriteLine("Private key written to " + privatePath + (kind == "test" ? " (the TEST key: for local end-to-end runs only; it is never printed)." : " (keep it secret and backed up; it is never printed)."));
        Console.WriteLine(kind == "test"
            ? "Public key (put it in UpdateKeys.Test in Mesura.Core/Update/UpdateKeys.cs; only a build made with -p:MesuraTestUpdateKey=true trusts it):"
            : "Public key (put it in UpdateKeys.Production in Mesura.Core/Update/UpdateKeys.cs):");
        Console.WriteLine(Convert.ToBase64String(pub));
        _ = repo;
        return 0;
    }

    private static bool IsInsideGit(string dir)
    {
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
        {
            if (Directory.Exists(Path.Combine(d.FullName, ".git")))
            {
                return true;
            }
        }

        return false;
    }

    private static int Manifest(Dictionary<string, string> o)
    {
        var channel = Need(o, "channel").ToLowerInvariant();
        if (channel is not ("stable" or "preview"))
        {
            throw new ArgumentException("--channel is stable or preview.");
        }

        var version = Need(o, "version");
        var parsed = AppVersion.TryParse(version) ?? throw new ArgumentException($"'{version}' is not a version.");
        if (channel == "stable" && parsed.IsPrerelease)
        {
            throw new ArgumentException("A pre-release version is published on the preview channel only.");
        }

        var msi = Path.GetFullPath(Need(o, "msi"));
        var url = Need(o, "url");
        if (!url.StartsWith("https://", StringComparison.Ordinal) && !url.StartsWith("http://127.0.0.1", StringComparison.Ordinal) && !url.StartsWith("http://localhost", StringComparison.Ordinal))
        {
            throw new ArgumentException("--url must be https (or loopback http for a local test).");
        }

        var notes = new Dictionary<string, string> { ["en"] = File.ReadAllText(Need(o, "notes-en")).Trim() };
        if (o.TryGetValue("notes-ru", out var ru))
        {
            notes["ru"] = File.ReadAllText(ru).Trim();
        }

        var days = o.TryGetValue("days", out var d) ? int.Parse(d, CultureInfo.InvariantCulture) : 180;
        var arch = o.TryGetValue("arch", out var a) ? a : "x64";
        using var stream = File.OpenRead(msi);
        var size = stream.Length;
        var sha = Convert.ToHexStringLower(SHA256.HashData(stream));
        var now = DateTimeOffset.UtcNow;
        var packages = new List<UpdatePackage> { new("msi", arch, url, sha, size, "en") }; // English first: an older app takes the first package and keeps working
        if (o.TryGetValue("msi-ru", out var msiRu))
        {
            var urlRu = Need(o, "url-ru");
            if (!urlRu.StartsWith("https://", StringComparison.Ordinal) && !urlRu.StartsWith("http://127.0.0.1", StringComparison.Ordinal) && !urlRu.StartsWith("http://localhost", StringComparison.Ordinal))
            {
                throw new ArgumentException("--url-ru must be https (or loopback http for a local test).");
            }

            using var streamRu = File.OpenRead(Path.GetFullPath(msiRu));
            packages.Add(new UpdatePackage("msi", arch, urlRu, Convert.ToHexStringLower(SHA256.HashData(streamRu)), streamRu.Length, "ru"));
        }

        var manifest = new UpdateManifest(UpdateManifest.CurrentSchema, channel, version, now.ToUnixTimeSeconds(), now, now.AddDays(days), notes, packages);
        var bytes = manifest.ToJson();
        var signature = UpdateSignature.Sign(bytes, File.ReadAllBytes(Need(o, "key")));
        if (UpdateSignature.Verify(bytes, signature, [UpdateKeys.Test]))
        {
            Console.WriteLine("Signed with the TEST key (D-105): for a local end-to-end run only; only a test-key build accepts it, and mesura-release check refuses it.");
        }

        var outDir = Directory.CreateDirectory(Need(o, "out")).FullName;
        File.WriteAllBytes(Path.Combine(outDir, $"update-{channel}.json"), bytes);
        File.WriteAllText(Path.Combine(outDir, $"update-{channel}.json.sig"), signature);
        Console.WriteLine($"update-{channel}.json for {version} ({packages.Count} package(s); English {size} bytes, sha256 {sha}) signed; valid for {days} days; sequence {manifest.Sequence}.");
        return 0;
    }

    /// <summary>Used after a restore from backup or before a release: proves the key file is intact and is the one the app trusts, without printing any of it.</summary>
    private static int KeyCheck(Dictionary<string, string> o)
    {
        var path = Path.GetFullPath(Need(o, "key"));
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(File.ReadAllBytes(path), out _);
        var publicKey = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(publicKey)))[..16];
        var probe = System.Text.Encoding.UTF8.GetBytes("mesura-keycheck");
        var signed = UpdateSignature.Verify(probe, UpdateSignature.Sign(probe, File.ReadAllBytes(path)), [publicKey]);
        Console.WriteLine($"The key file is a valid P-256 private key (public fingerprint sha256:{fingerprint}); a test signature {(signed ? "verifies" : "does NOT verify")}.");
        var production = Mesura.Core.Update.UpdateKeys.Production.ToList().IndexOf(publicKey);
        if (publicKey == Mesura.Core.Update.UpdateKeys.Test)
        {
            Console.WriteLine("It is the TEST key of the update end-to-end runs (UpdateKeys.Test, D-105): only a build made with -p:MesuraTestUpdateKey=true trusts it; never publish what it signs.");
            return 3;
        }

        Console.WriteLine(production >= 0 ? $"It belongs to the production key number {production + 1} listed in UpdateKeys.cs." : "It is NOT among the production keys (UpdateKeys.cs): updates signed with it would be refused.");
        return signed && production >= 0 ? 0 : 3;
    }

    /// <summary>
    /// The publication rules (product quality, Phase 3, MQ-21): on the published pair, and on a new manifest against it before it is published. Copies on
    /// Preview from 0.4 to 1.0.0 read only update-preview.json, so a release that leaves it missing or older than Stable strands them.
    /// </summary>
    private static int CheckRules(Dictionary<string, string> o)
    {
        static UpdateManifest? Read(Dictionary<string, string> o, string name) =>
            o.TryGetValue(name, out var path) && File.Exists(path)
                ? UpdateManifest.TryParse(File.ReadAllBytes(path)) ?? throw new FormatException($"--{name} {path} is not an update manifest.")
                : null;

        var stable = Read(o, "stable");
        var preview = Read(o, "preview");
        var now = DateTimeOffset.UtcNow;
        var problems = Read(o, "candidate") is { } candidate
            ? ReleaseRules.CheckCandidate(candidate, stable, preview, now)
            : ReleaseRules.CheckPair(stable, preview, now);
        // D-105: each manifest's signature, when its .sig is beside it, must come from a production key, never the TEST key of the end-to-end runs.
        var all = problems.ToList();
        foreach (var name in new[] { "stable", "preview", "candidate" })
        {
            if (!o.TryGetValue(name, out var path) || !File.Exists(path))
            {
                continue;
            }

            var sig = path + ".sig";
            if (File.Exists(sig))
            {
                all.AddRange(ReleaseRules.CheckSignature(Path.GetFileName(path), File.ReadAllBytes(path), File.ReadAllText(sig).Trim()));
            }
            else
            {
                Console.WriteLine($"NOTE   {Path.GetFileName(path)}: no {Path.GetFileName(sig)} beside it, so its signature was not checked.");
            }
        }

        problems = all;
        foreach (var problem in problems)
        {
            Console.WriteLine("BROKEN " + problem);
        }

        Console.WriteLine(problems.Count == 0 ? "The publication rules hold." : $"{problems.Count} publication rule(s) broken: nothing should be published like this.");
        return problems.Count == 0 ? 0 : 4;
    }

    private static int Verify(Dictionary<string, string> o)
    {
        var bytes = File.ReadAllBytes(Need(o, "manifest"));
        var signature = File.ReadAllText(Need(o, "sig")).Trim();
        if (!o.TryGetValue("pub", out var pub))
        {
            // D-105: the production keys alone, whatever this build of the tool trusts.
            var problems = ReleaseRules.CheckSignature(Path.GetFileName(Need(o, "manifest")), bytes, signature);
            Console.WriteLine(problems.Count == 0 ? "The signature is valid (a production key)." : "The signature is NOT valid for publication: " + problems[0]);
            return problems.Count == 0 ? 0 : 3;
        }

        if (File.Exists(pub))
        {
            pub = File.ReadAllText(pub).Trim();
        }

        var ok = UpdateSignature.Verify(bytes, signature, [pub]);
        Console.WriteLine(ok ? "The signature is valid." : "The signature is NOT valid.");
        return ok ? 0 : 3;
    }
}
