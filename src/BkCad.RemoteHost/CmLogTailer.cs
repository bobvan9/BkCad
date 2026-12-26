using System.Text;

namespace BkCad.RemoteHost;

internal sealed class CmLogTailer
{
    public const string CurrentLogName = "BkRemote_rCURRENT.log";

    private readonly string _path;
    private readonly CmApprovalLogState _state;
    private DateTime _creationTime = DateTime.MinValue;
    private long _offset;
    private string _carry = "";
    private bool _initialized;

    public CmLogTailer(string logDir, CmApprovalLogState state)
    {
        _path = Path.Combine(logDir, CurrentLogName);
        _state = state;
    }

    public void Poll(DateTime now)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(_path);
            if (!info.Exists)
            {
                if (!_initialized)
                {
                    _initialized = true;
                    _creationTime = DateTime.MinValue;
                    _offset = 0;
                }
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return;
        }

        if (!_initialized)
        {
            _initialized = true;
            _creationTime = info.CreationTimeUtc;
            _offset = info.Length;
            _state.Reset();
            return;
        }

        if (info.CreationTimeUtc != _creationTime)
        {
            _creationTime = info.CreationTimeUtc;
            ResetPosition();
        }
        else if (info.Length < _offset)
        {
            ResetPosition();
        }
        if (info.Length == _offset) return;

        byte[] buffer;
        try
        {
            using var stream = new FileStream(
                _path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            if (length < _offset)
            {
                ResetPosition();
            }
            if (length == _offset) return;
            long available = length - _offset;
            if (available > int.MaxValue) available = int.MaxValue;
            buffer = new byte[(int)available];
            stream.Seek(_offset, SeekOrigin.Begin);
            int read = 0;
            while (read < buffer.Length)
            {
                int n = stream.Read(buffer, read, buffer.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < buffer.Length) Array.Resize(ref buffer, read);
            _offset += read;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (buffer.Length == 0) return;
        string text = Encoding.UTF8.GetString(buffer);
        string combined = _carry + text;
        int start = 0;
        while (true)
        {
            int newline = combined.IndexOf('\n', start);
            if (newline < 0) break;
            string line = combined[start..newline].TrimEnd('\r');
            _state.ProcessLine(line, now);
            start = newline + 1;
        }
        _carry = start < combined.Length ? combined[start..] : "";
    }

    private void ResetPosition()
    {
        _offset = 0;
        _carry = "";
        _state.Reset();
    }
}
