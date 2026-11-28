using OpenHW.App.Settings;

namespace OpenHW.App.Widget;

/// <summary>
/// A short record of the desktop widget's life (created, shown, hidden, closed and why), in
/// %APPDATA%\openhw\widget.log or ~/.config/openhw/widget.log. Added in 1.1.2 because, after a reboot, the widget was
/// once missing with no trace of why. Kept to the last ~200 lines; failures to write are ignored.
/// </summary>
public static class WidgetLog
{
    private const int MaxBytes = 32 * 1024;
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(AppSettings.ConfigDir, "widget.log");

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.ConfigDir);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes)
                    File.WriteAllLines(FilePath, File.ReadAllLines(FilePath).TakeLast(100));
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
