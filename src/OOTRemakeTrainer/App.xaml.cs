using System.Diagnostics;
using System.IO;
using System.Windows;

namespace OOTRemakeTrainer;

public partial class App : Application
{
    public static string? HealthEvent { get; private set; }
    public static bool PostUpdate { get; private set; }
    public static bool ApplyUpdateNow { get; private set; }
    public static bool RollbackNow { get; private set; }
    public static bool UpdateFailed { get; private set; }
    static Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        int parentPid = 0; string? installTarget = null, ackName = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--post-update") PostUpdate = true;
            else if (args[i] == "--apply-update") ApplyUpdateNow = true;
            else if (args[i] == "--rollback") RollbackNow = true;
            else if (args[i] == "--health" && i + 1 < args.Length) HealthEvent = args[++i];
            else if (args[i] == "--parent" && i + 1 < args.Length) int.TryParse(args[++i], out parentPid);
            else if (args[i] == "--install-target" && i + 1 < args.Length) installTarget = args[++i];
            else if (args[i] == "--ack" && i + 1 < args.Length) ackName = args[++i];
            else if (args[i] == "--update-failed") UpdateFailed = true;
        }
        Directory.CreateDirectory(Services.AppSettings.Folder);
        if (installTarget != null)
        {
            // Installer mode: no window, no game access.
            int code = Services.Updater.RunInstaller(installTarget, parentPid, ackName, Services.TrainerLog.Write);
            Shutdown(code);
            return;
        }
        // Test hook for the rollback path (never set in normal use).
        if (PostUpdate && Environment.GetEnvironmentVariable("OOTREMAKETRAINER_TEST_FAIL_POSTUPDATE") == "1") { Shutdown(3); return; }

        DispatcherUnhandledException += (_, ex) =>
        {
            File.AppendAllText(Path.Combine(Services.AppSettings.Folder, "crash.log"), $"[{DateTime.Now}] {ex.Exception}\n");
            MessageBox.Show(ex.Exception.Message, "OOTRemakeTrainer — erreur", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        Directory.CreateDirectory(Services.AppSettings.Folder);

        _mutex = new Mutex(false, "OOTRemakeTrainer.SingleInstance");
        bool owned;
        try { owned = _mutex.WaitOne(PostUpdate || UpdateFailed ? 10_000 : 0); } catch (AbandonedMutexException) { owned = true; }
        if (!owned)
        {
            MessageBox.Show("Le trainer est déjà ouvert.", "OOTRemakeTrainer", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // Clean leftovers of a previous update cycle.
        foreach (var leftover in new[] { ".failed", ".staging", ".rolledback", ".old" })
            try { var f = Environment.ProcessPath + leftover; if (!PostUpdate && File.Exists(f)) File.Delete(f); } catch { }

        new MainWindow().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
