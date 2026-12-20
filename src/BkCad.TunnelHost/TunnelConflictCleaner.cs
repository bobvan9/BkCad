using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security;
using System.Text;
using BkCad.Tunnel;
using Microsoft.Win32;

namespace BkCad.TunnelHost;

internal sealed record ConflictCleanupResult(int Removed, int Failures);

internal static class TunnelConflictReason
{
    public const string SameName = "same tunnel name";
    public const string SameSubnet = "same IP subnet";
}

// An external WireGuard tunnel service that conflicts with BkCad's tunnels.
// Detail lists the overlapping foreign subnets when Reason is SameSubnet; UI
// front-ends (the installer prompt) use it to explain why a tunnel is removed.
internal sealed record TunnelConflict(string ServiceName, string TunnelName, string Reason, string Detail, bool Running);

// Stops and removes external WireGuard tunnel services (WireGuardTunnel$*) that
// conflict with BkCad's tunnels before the engine is installed: same tunnel name
// or same IPv4 subnet. Services and configs owned by BkCad are never touched, so
// upgrades keep the existing BkCad tunnels and %ProgramData%\BkCad\WireGuard
// configs. External tunnel configuration files are left on disk as well.
internal sealed class TunnelConflictCleaner
{
    private readonly IScm _scm;
    private readonly TunnelPaths _paths;
    private readonly TunnelConflictTargets _targets;
    private readonly Action<string> _log;
    private readonly Func<string, IReadOnlyList<Ipv4Subnet>> _adapterSubnets;
    private readonly Func<string, IReadOnlyList<Ipv4Subnet>> _plainConfigSubnets;
    private readonly TimeSpan _stopTimeout;

    public TunnelConflictCleaner(
        IScm scm,
        TunnelPaths paths,
        TunnelConflictTargets targets,
        Action<string> log,
        Func<string, IReadOnlyList<Ipv4Subnet>>? adapterSubnets = null,
        Func<string, IReadOnlyList<Ipv4Subnet>>? plainConfigSubnets = null,
        TimeSpan? stopTimeout = null)
    {
        _scm = scm;
        _paths = paths;
        _targets = targets;
        _log = log;
        _adapterSubnets = adapterSubnets ?? WireGuardAdapters.ReadSubnets;
        _plainConfigSubnets = plainConfigSubnets ?? ReadPlainConfigSubnets;
        _stopTimeout = stopTimeout ?? TimeSpan.FromSeconds(20);
    }

    public static TunnelConflictCleaner Create(IScm scm, TunnelPaths paths, Action<string> log) =>
        new(scm, paths, TunnelConflictTargets.Collect(paths, log), log);

    public ConflictCleanupResult Clean()
    {
        IReadOnlyList<TunnelConflict> conflicts = FindConflicts(out bool enumerationFailed);
        if (enumerationFailed)
            return new ConflictCleanupResult(0, 1);

        int removed = 0;
        int failures = 0;
        foreach (TunnelConflict conflict in conflicts)
        {
            string serviceName = conflict.ServiceName;
            _log($"conflict check: removing external tunnel service {serviceName} ({conflict.Reason})");
            try
            {
                if (conflict.Running)
                    _scm.Stop(serviceName, _stopTimeout);
                _scm.Delete(serviceName);
                removed++;
            }
            catch (Exception ex) when (ex is ScmException or IOException or UnauthorizedAccessException)
            {
                failures++;
                _log($"conflict check: could not remove {serviceName}: {ex.Message}");
            }
        }
        if (removed > 0)
            _log($"conflict check: removed {removed} conflicting external tunnel service(s).");
        return new ConflictCleanupResult(removed, failures);
    }

    // Read-only counterpart of Clean(): reports the external tunnel services that
    // installing the engine would stop and remove, without touching them.
    public IReadOnlyList<TunnelConflict> FindConflicts() => FindConflicts(out _);

    private IReadOnlyList<TunnelConflict> FindConflicts(out bool enumerationFailed)
    {
        enumerationFailed = false;
        IReadOnlyList<ServiceRecord> records;
        try
        {
            records = _scm.Enumerate(TunnelPaths.LegacyTunnelServicePrefix);
        }
        catch (Exception ex) when (ex is ScmException or IOException or UnauthorizedAccessException)
        {
            _log("conflict check: could not enumerate tunnel services: " + ex.Message);
            enumerationFailed = true;
            return Array.Empty<TunnelConflict>();
        }

        var conflicts = new List<TunnelConflict>();
        foreach (ServiceRecord record in records.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            string serviceName = record.Name;
            if (!serviceName.StartsWith(TunnelPaths.LegacyTunnelServicePrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            string tunnelName = serviceName[TunnelPaths.LegacyTunnelServicePrefix.Length..];
            if (!TunnelName.IsValid(tunnelName))
                continue;
            if (TunnelOwnership.IsOwned(tunnelName, record.ImagePath, _paths))
                continue;

            bool running = record.State != TunnelStates.Stopped;
            bool sameName = _targets.HasName(tunnelName);
            string detail = "";
            bool sameSubnet = false;
            if (!sameName && running)
            {
                detail = DescribeOverlap(_adapterSubnets(tunnelName));
                if (detail.Length == 0)
                    detail = DescribeOverlap(_plainConfigSubnets(record.ImagePath));
                sameSubnet = detail.Length > 0;
            }
            if (!sameName && !sameSubnet)
                continue;

            string reason = sameName ? TunnelConflictReason.SameName : TunnelConflictReason.SameSubnet;
            conflicts.Add(new TunnelConflict(serviceName, tunnelName, reason, detail, running));
        }
        return conflicts;
    }

    private string DescribeOverlap(IReadOnlyList<Ipv4Subnet> foreign)
    {
        var overlapping = new List<string>();
        foreach (Ipv4Subnet candidate in foreign)
        {
            string text = candidate.ToString();
            if (_targets.Overlaps(candidate) && !overlapping.Contains(text))
                overlapping.Add(text);
        }
        return string.Join(", ", overlapping);
    }

    private static IReadOnlyList<Ipv4Subnet> ReadPlainConfigSubnets(string imagePath)
    {
        foreach (string arg in CommandLine.Split(imagePath))
        {
            if (!arg.EndsWith(".conf", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                if (!File.Exists(arg))
                    continue;
                var info = new FileInfo(arg);
                if (info.Length > TunnelConfigPolicy.MaxConfigChars * 4)
                    continue;
                return TunnelConfigAddresses.Parse(File.ReadAllText(arg, Encoding.UTF8));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException
                or ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }
        return Array.Empty<Ipv4Subnet>();
    }
}

internal sealed class TunnelConflictTargets
{
    public const string DefaultCompanySubnet = "10.1.1.0/24";

    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Ipv4Subnet> _subnets = new();

    public IReadOnlyCollection<string> Names => _names;

    public IReadOnlyCollection<Ipv4Subnet> Subnets => _subnets;

    public bool HasName(string tunnelName) => _names.Contains(tunnelName);

    public void AddName(string tunnelName)
    {
        if (TunnelName.IsValid(tunnelName))
            _names.Add(tunnelName);
    }

    public void AddSubnet(Ipv4Subnet subnet) => _subnets.Add(subnet);

    public bool Overlaps(Ipv4Subnet candidate)
    {
        foreach (Ipv4Subnet target in _subnets)
        {
            if (target.Overlaps(candidate))
                return true;
        }
        return false;
    }

    public bool OverlapsSubnet(IEnumerable<Ipv4Subnet> foreign)
    {
        foreach (Ipv4Subnet candidate in foreign)
        {
            if (Overlaps(candidate))
                return true;
        }
        return false;
    }

    public bool AddConfig(string? tunnelName, string? config)
    {
        if (!TunnelName.IsValid(tunnelName))
            return false;
        if (!TunnelConfigPolicy.IsAcceptable(config, out _))
            return false;
        _names.Add(tunnelName!);
        foreach (Ipv4Subnet subnet in TunnelConfigAddresses.Parse(config))
            _subnets.Add(subnet);
        return true;
    }

    public static TunnelConflictTargets Collect(
        TunnelPaths paths, Action<string> log, IEnumerable<string>? userConfigDirs = null)
    {
        var targets = new TunnelConflictTargets();
        if (Ipv4Subnet.TryParse(DefaultCompanySubnet, out Ipv4Subnet defaultSubnet))
            targets.AddSubnet(defaultSubnet);

        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        targets.LoadDirectory(paths.ConfigsDir, seenDirs, log);
        IEnumerable<string> dirs = userConfigDirs ?? DefaultUserConfigDirs();
        foreach (string dir in dirs)
        {
            string full;
            try
            {
                full = Path.GetFullPath(dir);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }
            targets.LoadDirectory(full, seenDirs, log);
        }
        return targets;
    }

    private void LoadDirectory(string dir, HashSet<string> seenDirs, Action<string> log)
    {
        string full;
        try
        {
            full = Path.GetFullPath(dir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }
        if (!seenDirs.Add(full))
            return;
        try
        {
            if (!Directory.Exists(full))
                return;
            foreach (string file in Directory.EnumerateFiles(full, "*.conf"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!TunnelName.IsValid(name))
                    continue;
                try
                {
                    var info = new FileInfo(file);
                    if (info.Length > TunnelConfigPolicy.MaxConfigChars * 4)
                        continue;
                    AddConfig(name, File.ReadAllText(file, Encoding.UTF8));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                {
                    log($"conflict check: could not read {file}: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            log($"conflict check: could not list {full}: {ex.Message}");
        }
    }

    private static IEnumerable<string> DefaultUserConfigDirs()
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (roaming.Length > 0)
                dirs.Add(Path.Combine(roaming, "BkCad", "wireguard"));
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        try
        {
            using RegistryKey? profileList = RegistryKey
                .OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            if (profileList != null)
            {
                foreach (string sid in profileList.GetSubKeyNames())
                {
                    using RegistryKey? key = profileList.OpenSubKey(sid);
                    if (key?.GetValue("ProfileImagePath") is not string profilePath || profilePath.Trim().Length == 0)
                        continue;
                    try
                    {
                        string expanded = Environment.ExpandEnvironmentVariables(profilePath.Trim());
                        dirs.Add(Path.Combine(expanded, "AppData", "Roaming", "BkCad", "wireguard"));
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                    }
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return dirs;
    }
}

internal static class TunnelConfigAddresses
{
    public static IReadOnlyList<Ipv4Subnet> Parse(string? config)
    {
        var result = new List<Ipv4Subnet>();
        if (string.IsNullOrWhiteSpace(config))
            return result;
        bool inInterface = false;
        foreach (string rawLine in config.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';')
                continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                inInterface = line[1..^1].Trim().Equals("Interface", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inInterface)
                continue;
            int eq = line.IndexOf('=');
            if (eq <= 0 || !line[..eq].Trim().Equals("Address", StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (string rawToken in line[(eq + 1)..].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (Ipv4Subnet.TryParse(rawToken.Trim(), out Ipv4Subnet subnet) && !result.Contains(subnet))
                    result.Add(subnet);
            }
        }
        return result;
    }
}

internal static class WireGuardAdapters
{
    public static IReadOnlyList<Ipv4Subnet> ReadSubnets(string tunnelName)
    {
        var result = new List<Ipv4Subnet>();
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!string.Equals(nic.Name, tunnelName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (nic.Description.IndexOf("WireGuard", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                foreach (UnicastIPAddressInformation unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;
                    if (Ipv4Subnet.TryFromAddress(unicast.Address, unicast.PrefixLength, out Ipv4Subnet subnet)
                        && !result.Contains(subnet))
                    {
                        result.Add(subnet);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException
            or InvalidOperationException or NotSupportedException)
        {
        }
        return result;
    }
}
