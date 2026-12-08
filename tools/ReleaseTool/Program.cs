using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// ReleaseTool keygen <keyDir>
// ReleaseTool sign <keyFile> <exe> <version> <downloadUrl> <outManifest.json> [notes]
// ReleaseTool verify <manifest.json> <publicKeyBase64>
if (args.Length == 0) { Console.WriteLine("keygen | sign | verify"); return 1; }
switch (args[0])
{
    case "keygen":
    {
        Directory.CreateDirectory(args[1]);
        var priv = Path.Combine(args[1], "release-signing-key.pem");
        if (File.Exists(priv)) { Console.WriteLine("Clé déjà existante : " + priv); return 1; }
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(priv, ec.ExportPkcs8PrivateKeyPem());
        var pub = Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo());
        File.WriteAllText(Path.Combine(args[1], "release-signing-key.pub.txt"), pub);
        Console.WriteLine(pub);
        return 0;
    }
    case "sign":
    {
        var (keyFile, exe, version, url, outFile) = (args[1], args[2], args[3], args[4], args[5]);
        var notes = args.Length > 6 ? args[6] : "";
        using var ec = ECDsa.Create();
        ec.ImportFromPem(File.ReadAllText(keyFile));
        var bytes = File.ReadAllBytes(exe);
        var sha = Convert.ToHexString(SHA256.HashData(bytes));
        var payload = $"OOTRemakeTrainer|{version}|{sha}|{bytes.LongLength}|{url}";
        var sig = Convert.ToBase64String(ec.SignData(Encoding.UTF8.GetBytes(payload), HashAlgorithmName.SHA256));
        var manifest = new { version, url, sha256 = sha, size = bytes.LongLength, notes, signature = sig };
        File.WriteAllText(outFile, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Manifeste signé : {outFile} ({version}, {bytes.LongLength} octets, {sha[..16]}…)");
        return 0;
    }
    case "verify":
    {
        var doc = JsonDocument.Parse(File.ReadAllText(args[1])).RootElement;
        string S(string n) => doc.GetProperty(n).ToString();
        var payload = $"OOTRemakeTrainer|{S("version")}|{S("sha256").ToUpperInvariant()}|{S("size")}|{S("url")}";
        using var ec = ECDsa.Create();
        ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(args[2]), out _);
        bool ok = ec.VerifyData(Encoding.UTF8.GetBytes(payload), Convert.FromBase64String(S("signature")), HashAlgorithmName.SHA256);
        Console.WriteLine(ok ? "Signature valide" : "SIGNATURE INVALIDE");
        return ok ? 0 : 2;
    }
}
return 1;
