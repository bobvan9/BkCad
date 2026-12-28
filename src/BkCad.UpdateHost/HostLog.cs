using System.Security;
using System.Text;
using BkCad.Core;

namespace BkCad.UpdateHost;

internal sealed class HostLog
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly object _lock = new();
    private readonly string? _dir;
    private readonly string? _stem;
    private DateTime _day;
    private string _file = "";

    private HostLog(string? dir, string? stem)
    {
        _dir = dir;
        _stem = stem;
    }

    public static HostLog ConsoleOnly => new(null, null);

    public static HostLog ForDailyFile(string directory, string stem)
    {
        Directory.CreateDirectory(directory);
        return new HostLog(directory, stem);
    }

    public void Write(string message)
    {
        string line = $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} {message}";
        lock (_lock)
        {
            if (_dir != null && _stem != null)
            {
                try
                {
                    DateTime now = DateTime.Now;
                    if (now.Date != _day)
                    {
                        _day = now.Date;
                        _file = BkCadLogPaths.DailyFile(_dir, _stem, now);
                        BkCadLogPaths.PruneOldLogs(_dir, _day);
                    }
                    File.AppendAllText(_file, line + "\n", Utf8);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                {
                }
            }
            if (_dir == null)
            {
                try { Console.WriteLine(line); } catch (IOException) { }
            }
        }
    }
}
