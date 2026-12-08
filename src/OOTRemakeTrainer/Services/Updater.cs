using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OOTRemakeTrainer.Services;

public sealed class UpdateManifest
{
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public string Notes { get; set; } = "";
    public string Signature { get; set; } = "";

    public string SignedPayload() => $"OOTRemakeTrainer|{Version}|{Sha256.ToUpperInvariant()}|{Size}|{Url}";
}

/// <summary>
/// Signed self-update with automatic rollback.
/// 1. Download manifest; verify its ECDSA P-256 signature with the public key embedded in this build.
/// 2. Download the new EXE; verify size + SHA-256 (both covered by the signature).
/// 3. Swap: current EXE → OOTRemakeTrainer.previous.exe, new EXE → current path; start it with --post-update.
/// 4. The new instance must report healthy (named event) within 30 s, otherwise the swap is reverted automatically.
/// </summary>
public static class Updater
{
    /// <summary>Public half of the release signing key (SubjectPublicKeyInfo, base64). The private key never ships.</summary>
    public const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEEEmpLKlSEJPqT/4oQ4aDBSwUnf4ReXMvMbPo5hFPB8KOwJZBwW7Ui+s8tubqAVNgvWRzTOCErn+n4tQRIqIR0g==";

    public static Version CurrentVersion => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
    public static string CurrentExe => Environment.ProcessPath!;
    public static string PreviousExe => Path.Combine(Path.GetDirectoryName(CurrentExe)!, "OOTRemakeTrainer.previous.exe");
    public static bool HasPrevious => File.Exists(PreviousExe);
    public const string HealthEventPrefix = "OOTRemakeTrainer.Health.";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    static async Task<byte[]> FetchAsync(string url, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var uri = new Uri(url);
        if (uri.IsFile) return await File.ReadAllBytesAsync(uri.LocalPath, ct);
        if (uri.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Seules les URL HTTPS (ou fichiers locaux) sont acceptées.");
        using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long? total = resp.Content.Headers.ContentLength;
        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        var ms = new MemoryStream();
        var buf = new byte[81920]; int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            ms.Write(buf, 0, n);
            if (total > 0) progress?.Report((double)ms.Length / total.Value);
        }
        return ms.ToArray();
    }

    public static bool VerifySignature(UpdateManifest m)
    {
        if (PublicKey.StartsWith("__")) return false;
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
        try { return ecdsa.VerifyData(Encoding.UTF8.GetBytes(m.SignedPayload()), Convert.FromBase64String(m.Signature), HashAlgorithmName.SHA256); }
        catch (FormatException) { return false; }
    }

    /// <summary>Returns the manifest if a newer, correctly signed version exists; null if up to date.</summary>
    public static async Task<UpdateManifest?> CheckAsync(string manifestUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(manifestUrl)) throw new InvalidOperationException("Aucun canal de mise à jour configuré.");
        var json = await FetchAsync(manifestUrl, null, ct);
        var m = JsonSerializer.Deserialize<UpdateManifest>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("Manifeste illisible.");
        if (!VerifySignature(m)) throw new InvalidDataException("Signature du manifeste invalide : mise à jour refusée.");
        if (!System.Version.TryParse(m.Version, out var v)) throw new InvalidDataException("Version du manifeste invalide.");
        return v > CurrentVersion ? m : null;
    }

    /// <summary>Downloads and verifies the update. Returns the path of the verified file.</summary>
    public static async Task<string> DownloadAsync(UpdateManifest m, IProgress<double>? progress, CancellationToken ct = default)
    {
        var data = await FetchAsync(m.Url, progress, ct);
        if (data.LongLength != m.Size) throw new InvalidDataException($"Taille inattendue ({data.LongLength} ≠ {m.Size}).");
        var sha = Convert.ToHexString(SHA256.HashData(data));
        if (!sha.Equals(m.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Empreinte SHA-256 incorrecte : fichier corrompu ou altéré.");
        if (data.Length < 2 || data[0] != 'M' || data[1] != 'Z') throw new InvalidDataException("Le fichier téléchargé n'est pas un exécutable.");
        var dir = Path.Combine(Path.GetTempPath(), "OOTRemakeTrainer", "update");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"OOTRemakeTrainer-{m.Version}.exe");
        await File.WriteAllBytesAsync(path, data, ct);
        return path;
    }

    public const string AckEventPrefix = "OOTRemakeTrainer.Ack.";

    /// <summary>
    /// Step 1 (running trainer): start the staged EXE as installer from a temporary copy. The running EXE is never renamed or
    /// overwritten while it runs (single-file .NET apps keep reading their own file). Returns true once the installer has
    /// acknowledged it is alive: the caller must then exit so the installer can swap the files. False = nothing was changed.
    /// </summary>
    public static bool StartInstaller(string stagedExe, Action<string> log)
    {
        var dir = Path.Combine(Path.GetTempPath(), "OOTRemakeTrainer", "installer-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var installer = Path.Combine(dir, "OOTRemakeTrainer.exe");
        File.Copy(stagedExe, installer, true);
        var ackName = AckEventPrefix + Guid.NewGuid().ToString("N");
        using var ack = new EventWaitHandle(false, EventResetMode.ManualReset, ackName);
        var psi = new ProcessStartInfo(installer) { UseShellExecute = false };
        foreach (var a in new[] { "--install-target", CurrentExe, "--parent", Environment.ProcessId.ToString(), "--ack", ackName }) psi.ArgumentList.Add(a);
        Process? p;
        try { p = Process.Start(psi); }
        catch (Exception ex) { log("Impossible de lancer l'installateur : " + ex.Message); return false; }
        if (p == null) return false;
        int idx = WaitHandle.WaitAny(new WaitHandle[] { ack, new ProcessWaitHandle(p) }, TimeSpan.FromSeconds(30));
        if (idx == 0) { log("Installateur démarré : fermeture de cette version pour l'échange des fichiers."); return true; }
        try { if (!p.HasExited) p.Kill(); } catch { }
        log("L'installateur n'a pas démarré correctement : mise à jour annulée, aucune modification effectuée.");
        return false;
    }

    /// <summary>
    /// Step 2 (installer instance, no UI): wait for the old trainer to exit, swap target ↔ previous, start the new target and
    /// wait for its health signal. On failure the old executable is put back and restarted. Returns the process exit code.
    /// </summary>
    public static int RunInstaller(string target, int parentPid, string? ackName, Action<string> log)
    {
        SignalHealthy(ackName); // same mechanism: tell the old instance we are alive
        try { if (parentPid != 0) Process.GetProcessById(parentPid).WaitForExit(60_000); } catch { /* already gone */ }
        var self = Environment.ProcessPath!;
        var prev = Path.Combine(Path.GetDirectoryName(target)!, "OOTRemakeTrainer.previous.exe");
        var parked = target + ".old";
        try
        {
            for (int i = 0; ; i++)   // the old process may hold the file a little after exiting
            {
                try { if (File.Exists(parked)) File.Delete(parked); File.Move(target, parked); break; }
                catch (IOException) when (i < 40) { Thread.Sleep(250); }
            }
            File.Copy(self, target, false);
        }
        catch (Exception ex)
        {
            log("Échec de l'échange des fichiers : " + ex.Message);
            try { if (!File.Exists(target) && File.Exists(parked)) File.Move(parked, target); } catch { }
            TryStart(target, log);
            return 2;
        }
        log("Nouvelle version copiée, vérification de son démarrage…");
        var evName = HealthEventPrefix + Guid.NewGuid().ToString("N");
        using var ev = new EventWaitHandle(false, EventResetMode.ManualReset, evName);
        Process? child = null;
        try
        {
            var psi = new ProcessStartInfo(target) { UseShellExecute = false };
            foreach (var a in new[] { "--post-update", "--health", evName }) psi.ArgumentList.Add(a);
            child = Process.Start(psi);
            int idx = child == null ? 1 : WaitHandle.WaitAny(new WaitHandle[] { ev, new ProcessWaitHandle(child) }, TimeSpan.FromSeconds(45));
            if (idx == 0)
            {
                try { if (File.Exists(prev)) File.Delete(prev); File.Move(parked, prev); } catch { }
                log("Mise à jour terminée : nouvelle version opérationnelle, version précédente conservée.");
                return 0;
            }
            log("La nouvelle version n'a pas démarré correctement : restauration automatique.");
        }
        catch (Exception ex) { log("Échec du démarrage de la nouvelle version : " + ex.Message); }
        try { if (child is { HasExited: false }) child.Kill(); child?.WaitForExit(5000); } catch { }
        try
        {
            File.Delete(target);
            File.Move(parked, target);
            log("Version d'origine restaurée.");
        }
        catch (Exception ex) { log("Restauration impossible : " + ex.Message + $" (copie de secours : {parked})"); }
        TryStart(target, log);
        return 1;
    }

    static void TryStart(string exe, Action<string> log)
    {
        try { var psi = new ProcessStartInfo(exe) { UseShellExecute = false }; psi.ArgumentList.Add("--update-failed"); Process.Start(psi); }
        catch (Exception ex) { log("Relance impossible : " + ex.Message); }
    }

    sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(Process p) => SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(p.Handle, false);
    }

    /// <summary>Called by a freshly started instance once its UI and engine are up.</summary>
    public static void SignalHealthy(string? evName)
    {
        if (string.IsNullOrEmpty(evName)) return;
        try { using var ev = EventWaitHandle.OpenExisting(evName); ev.Set(); } catch { }
    }
}
