// Self-provisioning of this PC's WireGuard device through the ERP account.
// When an ERP user signs in on this PC (or the remembered session starts with
// the app), the machine id (Windows MachineGuid), computer name and local
// WireGuard tunnel names are sent to the ERP API. The server registers the PC
// if unknown, reuses or adopts its existing device entry, and returns the
// client configuration, which is saved as wireguard\<device>.conf under the
// app data folder. Running again is idempotent: the file is only rewritten
// when its content differs.

using System.Security;
using System.Text;
using BkCad.App.Chrome;
using BkCad.Editor;
using Microsoft.Win32;

namespace BkCad.App.Erp;

internal sealed record WireGuardMachineInfo(string MachineId, string ComputerName, IReadOnlyList<string> TunnelNames);

internal enum WireGuardProvisionStatus
{
    NotSignedIn,
    Created,
    Adopted,
    Updated,
    Unchanged,
    ManagedExternally,
    Failed,
}

internal sealed record WireGuardProvisionResult(
    WireGuardProvisionStatus Status, string Message, int PeerId, string Name, string AllowedIp, string FilePath)
{
    /// <summary>Automatic runs only surface a toast for results that changed something.</summary>
    public bool AutoNotify => Status is WireGuardProvisionStatus.Created or WireGuardProvisionStatus.Adopted
        or WireGuardProvisionStatus.Updated;
}

internal static class WireGuardMachine
{
    private const string MachineGuidKey = @"SOFTWARE\Microsoft\Cryptography";
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";
    private const string TunnelPrefix = "WireGuardTunnel$";

    public static WireGuardMachineInfo Current() => new(
        MachineId(),
        Clean(Environment.MachineName, 64),
        TunnelNames());

    internal static string MachineId()
    {
        string fromRegistry = ReadMachineGuid();
        if (IsValidId(fromRegistry)) return fromRegistry;
        return FallbackId();
    }

    private static string ReadMachineGuid()
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(MachineGuidKey);
            return (key?.GetValue("MachineGuid") as string ?? "").Trim().ToLowerInvariant();
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Warn("WireGuard: could not read MachineGuid from the registry.", ex);
            return "";
        }
    }

    // Stable id when MachineGuid is unavailable: a random guid kept in the app data folder.
    private static string FallbackId()
    {
        try
        {
            string path = Path.Combine(AppStore.Dir, "machine-id.txt");
            if (File.Exists(path))
            {
                string existing = File.ReadAllText(path).Trim().ToLowerInvariant();
                if (IsValidId(existing)) return existing;
            }
            string created = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, created + "\n", new UTF8Encoding(false));
            return created;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            AppLog.Warn("WireGuard: could not create the fallback machine id.", ex);
            return "";
        }
    }

    internal static bool IsValidId(string? text)
    {
        string value = text ?? "";
        if (value.Length is < 8 or > 64) return false;
        foreach (char ch in value)
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '-' && ch != '_') return false;
        return true;
    }

    /// <summary>Names of the WireGuard tunnel services installed on this PC (without the service prefix).</summary>
    internal static IReadOnlyList<string> TunnelNames()
    {
        var names = new List<string>();
        try
        {
            using var services = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(ServicesKey);
            if (services != null)
            {
                foreach (string sub in services.GetSubKeyNames())
                {
                    if (!sub.StartsWith(TunnelPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string name = sub[TunnelPrefix.Length..].Trim();
                    if (name.Length is 0 or > 128 || name.Any(char.IsControl)) continue;
                    if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Warn("WireGuard: could not read the tunnel services from the registry.", ex);
        }
        return names;
    }

    private static string Clean(string text, int maxLength)
    {
        var chars = (text ?? "").Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray();
        string cleaned = new string(chars).Trim();
        return cleaned.Length > maxLength ? cleaned[..maxLength].Trim() : cleaned;
    }
}

internal sealed class WireGuardProvisioner
{
    public static WireGuardProvisioner Shared { get; } = new();
    public const string FolderName = "wireguard";

    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly HashSet<string> ReservedNames = BuildReservedNames();

    private readonly ErpWireGuardClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal WireGuardProvisioner() : this(ErpWireGuardClient.Shared)
    {
    }

    internal WireGuardProvisioner(ErpWireGuardClient client)
    {
        _client = client;
    }

    /// <summary>
    /// Fetches this PC's WireGuard configuration for the signed-in ERP account.
    /// Automatic runs return null when another run is already in flight; manual runs wait for it.
    /// </summary>
    public async Task<WireGuardProvisionResult?> TryRunAsync(bool manual, CancellationToken ct = default)
    {
        if (!_gate.Wait(0))
        {
            if (!manual) return null;
            await _gate.WaitAsync(ct).ConfigureAwait(false);
        }
        try
        {
            return await ProvisionAsync(WireGuardMachine.Current(), AppStore.Dir, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task<WireGuardProvisionResult> ProvisionAsync(
        WireGuardMachineInfo machine, string dataDir, CancellationToken ct = default)
    {
        WireGuardClientReply reply;
        try
        {
            reply = await _client.ProvisionAsync(machine.MachineId, machine.ComputerName, machine.TunnelNames, ct)
                .ConfigureAwait(false);
        }
        catch (WireGuardApiException ex) when (ex.Code is "not_signed_in" or "unauthorized")
        {
            return new(WireGuardProvisionStatus.NotSignedIn,
                Loc.T("Sign in to ERP with \"Remember me\" to receive this PC's WireGuard configuration."), 0, "", "", "");
        }
        catch (WireGuardApiException ex)
        {
            AppLog.Warn("WireGuard: the ERP server rejected provisioning: " + ex.Message);
            return Failed(ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            AppLog.Warn("WireGuard: the ERP server could not be reached.", ex);
            return Failed(Loc.T(
                "Could not reach the ERP server to get the WireGuard configuration. Check the network and try again."));
        }

        if (reply.Config.Length > 0)
        {
            string path = Path.Combine(dataDir, FolderName, SafeFileName(reply.Name, reply.PeerId) + ".conf");
            bool written;
            try
            {
                written = WriteConfig(path, reply.Config);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("WireGuard: could not save the configuration file.", ex);
                return new(WireGuardProvisionStatus.Failed,
                    Loc.F("Could not save the WireGuard configuration file to {0}.", path),
                    reply.PeerId, reply.Name, reply.AllowedIp, "");
            }

            if (reply.Created)
            {
                return new(WireGuardProvisionStatus.Created,
                    Loc.F("This PC is registered in ERP as WireGuard device {0} ({1}); the configuration was saved to {2}.",
                        reply.Name, reply.AllowedIp, path),
                    reply.PeerId, reply.Name, reply.AllowedIp, path);
            }
            if (written)
            {
                return new(WireGuardProvisionStatus.Updated,
                    Loc.F("WireGuard configuration for {0} ({1}) was saved to {2}.", reply.Name, reply.AllowedIp, path),
                    reply.PeerId, reply.Name, reply.AllowedIp, path);
            }
            return new(WireGuardProvisionStatus.Unchanged,
                Loc.F("WireGuard configuration for {0} ({1}) is up to date: {2}", reply.Name, reply.AllowedIp, path),
                reply.PeerId, reply.Name, reply.AllowedIp, path);
        }

        if (reply.Adopted)
        {
            return new(WireGuardProvisionStatus.Adopted,
                Loc.F("This PC was linked to the existing ERP WireGuard device {0} ({1}); no new configuration is needed.",
                    reply.Name, reply.AllowedIp),
                reply.PeerId, reply.Name, reply.AllowedIp, "");
        }

        return new(WireGuardProvisionStatus.ManagedExternally,
            Loc.F("This PC is linked to the ERP WireGuard device {0} ({1}), which keeps its own keys; no configuration file was generated.",
                reply.Name, reply.AllowedIp),
            reply.PeerId, reply.Name, reply.AllowedIp, "");
    }

    private static WireGuardProvisionResult Failed(string message) =>
        new(WireGuardProvisionStatus.Failed, message, 0, "", "", "");

    // Returns false when the file already holds the same text (line endings normalized to LF).
    private static bool WriteConfig(string path, string config)
    {
        string text = config.Replace("\r\n", "\n");
        if (File.Exists(path)
            && string.Equals(File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n"), text, StringComparison.Ordinal))
        {
            return false;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, text, Utf8NoBom);
        File.Move(temp, path, overwrite: true);
        return true;
    }

    internal static string SafeFileName(string name, int peerId)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        char[] chars = (name ?? "").Trim().Select(ch => invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch).ToArray();
        string text = new string(chars).Trim().TrimEnd('.');
        if (text.Length > 80) text = text[..80].Trim();
        if (text.Length == 0 || ReservedNames.Contains(text)) text = "peer-" + peerId;
        return text;
    }

    private static HashSet<string> BuildReservedNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL" };
        for (int i = 1; i <= 9; i++)
        {
            names.Add("COM" + i);
            names.Add("LPT" + i);
        }
        return names;
    }
}
