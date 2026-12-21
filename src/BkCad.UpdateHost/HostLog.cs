using System.Security;
using System.Text;

namespace BkCad.UpdateHost;

internal sealed class HostLog
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private readonly object _lock = new();
    private readonly string? _file;

    private HostLog(string? file)
    {
        _file = file;
    }

    public static HostLog ConsoleOnly => new(null);

    public static HostLog ForFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new HostLog(path);
    }

    public void Write(string message)
    {
        string line = $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} {message}";
        lock (_lock)
        {
            if (_file != null)
            {
                try
                {
                    var info = new FileInfo(_file);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        string old = _file + ".old";
                        try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                        File.Move(_file, old, overwrite: true);
                    }
                    File.AppendAllText(_file, line + "\n", new UTF8Encoding(false));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                {
                }
            }
            if (_file == null)
            {
                try { Console.WriteLine(line); } catch (IOException) { }
            }
        }
    }
}
