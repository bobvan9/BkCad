// One running BkCad per profile and login session: a second launch hands its
// command line to the running instance (which shows its window or opens the
// file it was started with) and exits.

using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BkCad.App.Chrome;

namespace BkCad.App;

internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;

    private SingleInstance(Mutex mutex, string pipeName)
    {
        _mutex = mutex;
        _pipeName = pipeName;
    }

    // Keyed by the data directory (one profile) and the login session, so two
    // Windows users each keep their own instance.
    internal static string ProfileSessionId()
    {
        var dir = Path.GetFullPath(AppStore.Dir).TrimEnd(Path.DirectorySeparatorChar).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dir)), 0, 8);
        return $"{hash}.{Process.GetCurrentProcess().SessionId}";
    }

    private static string InstanceKey() => $"BkCad.App.{ProfileSessionId()}";

    /// <summary>Takes the instance role, or null when another instance already holds it.</summary>
    public static SingleInstance? Acquire()
    {
        var key = InstanceKey();
        var mutex = new Mutex(initiallyOwned: true, @"Local\" + key, out var createdNew);
        if (createdNew) return new SingleInstance(mutex, key);
        mutex.Dispose();
        return null;
    }

    /// <summary>Starts the background listener for command lines forwarded by later launches.</summary>
    public void Listen(Action<string[]> received)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    server.WaitForConnection();
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var line = reader.ReadLine();
                    if (string.IsNullOrEmpty(line)) continue;
                    if (JsonSerializer.Deserialize<string[]>(line) is { } args) received(args);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Second-launch message could not be read; continuing to listen.", ex);
                    Thread.Sleep(100);
                }
            }
        })
        {
            IsBackground = true,
            Name = "BkCad second-launch listener",
        };
        thread.Start();
    }

    /// <summary>Hands this launch's command line to the running instance; false when unreachable.</summary>
    public static bool Forward(string[] args)
    {
        // Let the running instance pull its window to the front on our behalf.
        AllowSetForegroundWindow(AsfwAny);
        var payload = JsonSerializer.Serialize(args);
        var deadline = Environment.TickCount64 + 3000;
        while (true)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", InstanceKey(), PipeDirection.Out,
                    PipeOptions.CurrentUserOnly);
                client.Connect(250);
                using var writer = new StreamWriter(client, new UTF8Encoding(false));
                writer.WriteLine(payload);
                writer.Flush();
                return true;
            }
            catch (TimeoutException)
            {
                // The running instance is still starting up: retry until the deadline.
            }
            catch (IOException)
            {
                // The listener closed between launches: retry.
            }
            catch (UnauthorizedAccessException ex)
            {
                AppLog.Warn("Second launch: argument pipe is not accessible.", ex);
                return false;
            }
            if (Environment.TickCount64 >= deadline) return false;
            Thread.Sleep(100);
        }
    }

    public void Dispose()
    {
        try { _mutex.ReleaseMutex(); }
        catch (ApplicationException)
        {
            // Not owned on this thread.
        }
        _mutex.Dispose();
    }

    private const int AsfwAny = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);
}
