using System.Text;

namespace BkCad.Remote;

public sealed record HostConfigApplyResult(bool ConfigChanged, bool OptionsChanged, string Salt);

/// <summary>
/// Writes the BkRemote (RustDesk 1.5.5) TOML files. The server reads
/// BkRemote.toml (permanent password and salt) and BkRemote2.toml ([options]);
/// the viewer also reads BkRemote_local.toml for per-user window options.
/// Existing keys and unrelated options are preserved; files are only rewritten
/// when their content differs.
/// </summary>
public static class BkRemoteConfig
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static readonly (string Key, string Value)[] HostOptions =
    {
        ("approve-mode", "both"),
        ("verification-method", "use-permanent-password"),
        ("allow-hide-cm", "N"),
        ("disable-change-id", "Y"),
        ("disable-change-permanent-password", "Y"),
    };

    // disable_audio is a UserDefaultConfig string read by RustDesk itself (peer defaults bypass custom.txt overrides).
    private static readonly (string Key, string Value)[] ViewerDefaultOptions =
    {
        ("view_style", "adaptive"),
        ("scroll_style", "scrollbar"),
        ("disable_audio", "Y"),
    };

    // PeerConfig serializes disable_audio as a native TOML bool; a quoted value deserializes to false.
    private static readonly (string Key, string Value)[] ViewerPeerOptions =
    {
        ("view_style", "adaptive"),
        ("scroll_style", "scrollbar"),
        ("disable_audio", "true"),
    };

    private static readonly HashSet<string> ViewerPeerRawKeys = new(StringComparer.Ordinal) { "disable_audio" };

    public static HostConfigApplyResult ApplyHostConfig(
        string configDir, string password, string? salt, string server, string? relay, string key)
    {
        if (!RemoteSecrets.IsValidPassword(password)) throw new ArgumentException("Invalid remote password.", nameof(password));
        if (!RemoteSecrets.IsValidServer(server)) throw new ArgumentException("Invalid remote server.", nameof(server));
        string resolvedRelay = string.IsNullOrWhiteSpace(relay) ? server : relay!;
        if (!RemoteSecrets.IsValidServer(resolvedRelay)) throw new ArgumentException("Invalid relay server.", nameof(relay));
        if (!RemoteSecrets.IsValidKey(key)) throw new ArgumentException("Invalid remote public key.", nameof(key));
        ValidateSalt(salt, allowEmpty: true);

        Directory.CreateDirectory(configDir);
        string configPath = Path.Combine(configDir, RemotePaths.ConfigFileName);
        string optionsPath = Path.Combine(configDir, RemotePaths.OptionsFileName);

        string existingConfig = TryRead(configPath) ?? "";
        string resolvedSalt = !string.IsNullOrEmpty(salt) ? salt! : ReadTopLevelValue(existingConfig, "salt") ?? "";
        if (resolvedSalt.Length == 0) resolvedSalt = RemoteSecrets.GenerateSalt();
        string newConfig = UpdateTopLevel(
            existingConfig,
            new (string, string)[] { ("password", password), ("salt", resolvedSalt) });
        bool configChanged = WriteIfChanged(configPath, newConfig);

        string existingOptions = TryRead(optionsPath) ?? "";
        string rendezvous = RendezvousWithPort(server);
        var allOptions = new List<(string, string)>
        {
            ("custom-rendezvous-server", server),
            ("relay-server", resolvedRelay),
            ("key", key),
        };
        allOptions.AddRange(HostOptions);
        string newOptions = UpdateOptions(existingOptions, rendezvous, allOptions);
        bool optionsChanged = WriteIfChanged(optionsPath, newOptions);
        return new HostConfigApplyResult(configChanged, optionsChanged, resolvedSalt);
    }

    /// <summary>
    /// Writes the per-user viewer options without touching host-only settings,
    /// makes each connection open in its own window instead of a new tab, fits
    /// the remote desktop to non-maximized windows without edge scrolling, and
    /// keeps remote audio muted.
    /// </summary>
    public static bool ApplyViewerConfig(string configDir, string server, string? relay, string key)
    {
        if (!RemoteSecrets.IsValidServer(server)) return false;
        string resolvedRelay = string.IsNullOrWhiteSpace(relay) ? server : relay!;
        if (!RemoteSecrets.IsValidServer(resolvedRelay) || !RemoteSecrets.IsValidKey(key)) return false;
        Directory.CreateDirectory(configDir);
        string optionsPath = Path.Combine(configDir, RemotePaths.OptionsFileName);
        string existing = TryRead(optionsPath) ?? "";
        string updated = UpdateOptions(existing, RendezvousWithPort(server), new (string, string)[]
        {
            ("custom-rendezvous-server", server),
            ("relay-server", resolvedRelay),
            ("key", key),
        });
        bool optionsChanged = WriteIfChanged(optionsPath, updated);

        // RustDesk adds later --connect sessions as tabs unless this local option is "N".
        string localPath = Path.Combine(configDir, RemotePaths.LocalConfigFileName);
        string existingLocal = TryRead(localPath) ?? "";
        string updatedLocal = UpdateOptions(existingLocal, null, new (string, string)[]
        {
            ("enable-open-new-connections-in-tabs", "N"),
        });
        bool localChanged = WriteIfChanged(localPath, updatedLocal);

        string defaultPath = Path.Combine(configDir, RemotePaths.DefaultConfigFileName);
        string existingDefault = TryRead(defaultPath) ?? "";
        string updatedDefault = UpdateOptions(existingDefault, null, ViewerDefaultOptions);
        bool defaultChanged = WriteIfChanged(defaultPath, updatedDefault);

        bool peersChanged = false;
        string peersDir = Path.Combine(configDir, RemotePaths.PeersDirName);
        if (Directory.Exists(peersDir))
        {
            string[] peers;
            try
            {
                peers = Directory.GetFiles(peersDir, "*.toml");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                peers = Array.Empty<string>();
            }
            Array.Sort(peers, StringComparer.OrdinalIgnoreCase);
            foreach (string peerPath in peers)
            {
                string? existingPeer = TryRead(peerPath);
                if (existingPeer == null) continue;
                string updatedPeer = UpdateTopLevel(existingPeer, ViewerPeerOptions, ViewerPeerRawKeys);
                if (WriteIfChanged(peerPath, updatedPeer)) peersChanged = true;
            }
        }
        return optionsChanged || localChanged || defaultChanged || peersChanged;
    }

    public static string RendezvousWithPort(string server)
    {
        int colon = server.LastIndexOf(':');
        if (colon > 0 && int.TryParse(server[(colon + 1)..], out _)) return server;
        return server + ":" + RemoteDefaults.RendezvousPort;
    }

    public static string? ReadTopLevelValue(string toml, string key)
    {
        foreach (string raw in toml.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[') break;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            if (!string.Equals(line[..eq].Trim(), key, StringComparison.Ordinal)) continue;
            return Unquote(line[(eq + 1)..].Trim());
        }
        return null;
    }

    internal static string UpdateTopLevel(
        string existing, IEnumerable<(string Key, string Value)> updates, ISet<string>? rawKeys = null)
    {
        var lines = SplitLines(existing);
        var updateMap = updates.ToDictionary(u => u.Key, u => u.Value, StringComparer.Ordinal);
        var applied = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        string Format(string key, string value) =>
            rawKeys != null && rawKeys.Contains(key) ? key + " = " + value : key + " = " + TomlQuote(value);
        bool inSection = false;
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith('['))
            {
                if (!inSection)
                {
                    foreach (var pair in updates)
                        if (applied.Add(pair.Key))
                            result.Add(Format(pair.Key, pair.Value));
                }
                inSection = true;
                result.Add(line);
                continue;
            }
            if (!inSection && TryKey(trimmed, out string key) && updateMap.TryGetValue(key, out string? value))
            {
                if (applied.Add(key)) result.Add(Format(key, value));
                continue;
            }
            result.Add(line);
        }
        if (!inSection)
        {
            foreach (var pair in updates)
                if (applied.Add(pair.Key))
                    result.Add(Format(pair.Key, pair.Value));
        }
        return string.Join("\n", TrimEmptyEdges(result)) + "\n";
    }

    internal static string UpdateOptions(string existing, string? rendezvousServer, IEnumerable<(string Key, string Value)> options)
    {
        var lines = new List<string>(SplitLines(existing));
        // Top-level rendezvous_server is cached by the app; keep it aligned with the custom server.
        bool inSection = false;
        bool rendezvousDone = rendezvousServer == null;
        int optionsStart = -1;
        int optionsEnd = lines.Count;
        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.StartsWith('['))
            {
                if (inSection && optionsStart >= 0)
                {
                    optionsEnd = i;
                    break;
                }
                inSection = true;
                if (trimmed == "[options]")
                {
                    optionsStart = i;
                    continue;
                }
            }
            if (rendezvousServer != null && !inSection && TryKey(trimmed, out string key) && key == "rendezvous_server")
            {
                lines[i] = "rendezvous_server = " + TomlQuote(rendezvousServer);
                rendezvousDone = true;
            }
        }
        if (!rendezvousDone)
        {
            if (optionsStart >= 0) lines.Insert(optionsStart, "rendezvous_server = " + TomlQuote(rendezvousServer!));
            else lines.Insert(0, "rendezvous_server = " + TomlQuote(rendezvousServer!));
            if (optionsStart >= 0) { optionsStart++; optionsEnd++; }
        }
        var desired = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in options) desired[key] = value;
        var applied = new HashSet<string>(StringComparer.Ordinal);
        if (optionsStart < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length != 0) lines.Add("");
            lines.Add("[options]");
            foreach (var pair in desired)
                lines.Add(pair.Key + " = " + TomlQuote(pair.Value));
            return string.Join("\n", TrimEmptyEdges(lines)) + "\n";
        }
        // Rebuild the [options] section in place.
        var body = new List<string>();
        for (int i = optionsStart + 1; i < optionsEnd; i++)
        {
            string trimmed = lines[i].Trim();
            if (TryKey(trimmed, out string key) && desired.TryGetValue(key, out string? value))
            {
                if (applied.Add(key)) body.Add(key + " = " + TomlQuote(value));
                continue;
            }
            body.Add(lines[i]);
        }
        foreach (var pair in desired)
            if (applied.Add(pair.Key))
                body.Add(pair.Key + " = " + TomlQuote(pair.Value));
        while (body.Count > 0 && body[^1].Trim().Length == 0) body.RemoveAt(body.Count - 1);
        var rebuilt = new List<string>();
        rebuilt.AddRange(lines.Take(optionsStart + 1));
        rebuilt.AddRange(body);
        for (int i = optionsEnd; i < lines.Count; i++)
        {
            if (i == optionsEnd && rebuilt[^1].Trim().Length != 0 && lines[i].Trim().Length != 0)
                rebuilt.Add("");
            rebuilt.Add(lines[i]);
        }
        return string.Join("\n", TrimEmptyEdges(rebuilt)) + "\n";
    }

    private static void ValidateSalt(string? salt, bool allowEmpty)
    {
        if (string.IsNullOrEmpty(salt))
        {
            if (!allowEmpty) throw new ArgumentException("Salt is required.", nameof(salt));
            return;
        }
        if (salt!.Length > 128) throw new ArgumentException("Salt is too long.", nameof(salt));
        foreach (char ch in salt)
            if (char.IsControl(ch) || ch == '\'' || char.IsWhiteSpace(ch))
                throw new ArgumentException("Salt contains invalid characters.", nameof(salt));
    }

    private static string TomlQuote(string value)
    {
        foreach (char ch in value)
            if (char.IsControl(ch) || ch == '\'')
                throw new ArgumentException("Value contains invalid TOML characters.", nameof(value));
        return "'" + value + "'";
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'') return value[1..^1];
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') return value[1..^1].Replace("\\\"", "\"");
        return value;
    }

    private static bool TryKey(string trimmedLine, out string key)
    {
        key = "";
        if (trimmedLine.Length == 0 || trimmedLine[0] == '#' || trimmedLine[0] == '[') return false;
        int eq = trimmedLine.IndexOf('=');
        if (eq <= 0) return false;
        key = trimmedLine[..eq].Trim();
        return key.Length > 0;
    }

    private static List<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();

    private static List<string> TrimEmptyEdges(List<string> lines)
    {
        int start = 0, end = lines.Count;
        while (start < end && lines[start].Trim().Length == 0) start++;
        while (end > start && lines[end - 1].Trim().Length == 0) end--;
        return lines.GetRange(start, end - start);
    }

    private static string? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool WriteIfChanged(string path, string content)
    {
        string normalized = content.Replace("\r\n", "\n");
        string? existing = TryRead(path);
        if (existing != null && string.Equals(existing.Replace("\r\n", "\n"), normalized, StringComparison.Ordinal))
            return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, normalized, Utf8NoBom);
        File.Move(temp, path, overwrite: true);
        return true;
    }
}
