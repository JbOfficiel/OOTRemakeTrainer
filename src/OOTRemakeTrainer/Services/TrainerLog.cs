using System.IO;

namespace OOTRemakeTrainer.Services;

public static class TrainerLog
{
    static readonly object Lock = new();
    public static string FilePath => Path.Combine(AppSettings.Folder, "trainer.log");
    public static void Write(string msg)
    {
        var line = msg.StartsWith('[') ? msg : $"[{DateTime.Now:HH:mm:ss}] {msg}";
        lock (Lock) try { File.AppendAllText(FilePath, line + Environment.NewLine); } catch { }
    }
}
