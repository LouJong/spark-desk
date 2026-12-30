using System.IO;
using System.Text;

namespace SparkDesk.Services;

/// <summary>Metadata-only diagnostics. Never pass nicknames, message text or auth material here.</summary>
public sealed class AppLog
{
    private readonly string _path;
    private readonly object _gate = new();

    public AppLog(string path)
    {
        _path = path;
    }

    public void Info(string message)
    {
        try
        {
            lock (_gate)
            {
                var directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.AppendAllText(_path, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}", new UTF8Encoding(false));
            }
        }
        catch
        {
            // Diagnostics must never interrupt the app.
        }
    }
}
