using System.Text;

namespace TranslatorAgent;

public static class Log
{
    private static readonly object Lock = new();
    private const long MaxBytes = 1 << 20;

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERROR", msg);

    private static void Write(string level, string msg)
    {
        try
        {
            lock (Lock)
            {
                var path = Paths.LogFile;
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxBytes)
                    File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {msg}\n", Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never take the service down.
        }
    }
}
