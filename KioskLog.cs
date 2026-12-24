using System.Text;

namespace MatrixKiosk;

/// <summary>
/// Small append-only diagnostic log under %LOCALAPPDATA%\MatrixKiosk\logs\kiosk.log.
/// Logging must never throw or block the kiosk flow.
/// </summary>
internal static class KioskLog
{
    private static readonly object Sync = new();
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MatrixKiosk",
        "logs");
    private static readonly string LogPath = Path.Combine(LogDirectory, "kiosk.log");

    public static string FilePath => LogPath;

    public static void Write(string message)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(LogDirectory);
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 1_500_000)
                {
                    var oldPath = LogPath + ".old";
                    if (File.Exists(oldPath))
                    {
                        File.Delete(oldPath);
                    }
                    File.Move(LogPath, oldPath);
                }

                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}";
                File.AppendAllText(LogPath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Diagnostics must never break startup or game launch.
        }
    }
}
