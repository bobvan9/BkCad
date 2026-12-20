using System.IO.Compression;
using System.Security.Cryptography;
using BkCad.Remote;

namespace BkCad.RemoteHost;

internal static class RuntimeArchive
{
    public static string LocateZip(string hostExeDir)
    {
        string path = Path.Combine(hostExeDir, RemotePaths.RuntimeZipName);
        if (File.Exists(path)) return path;
        string baseDir = Path.Combine(AppContext.BaseDirectory, RemotePaths.RuntimeZipName);
        return baseDir;
    }

    public static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string? FindReadyRuntime(RemotePaths paths, string zipPath)
    {
        if (!File.Exists(zipPath)) return null;
        string dir = paths.RuntimeDir(Sha256File(zipPath));
        return IsReady(dir, Sha256File(zipPath)) ? dir : null;
    }

    public static string EnsureExtracted(RemotePaths paths, string zipPath, Action<string> log)
    {
        if (!File.Exists(zipPath))
            throw new FileNotFoundException("BkRemote runtime archive not found: " + zipPath, zipPath);
        string hash = Sha256File(zipPath);
        string target = paths.RuntimeDir(hash);
        if (IsReady(target, hash)) return target;
        Directory.CreateDirectory(paths.RuntimeRoot);
        string temp = Path.Combine(paths.RuntimeRoot, ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            ZipFile.ExtractToDirectory(zipPath, temp);
            string exe = Path.Combine(temp, RemotePaths.ViewerExeName);
            if (!File.Exists(exe))
                throw new InvalidDataException("The BkRemote runtime archive does not contain " + RemotePaths.ViewerExeName + ".");
            File.WriteAllText(Path.Combine(temp, RemotePaths.RuntimeVersionFileName), hash + "\n");
            if (Directory.Exists(target))
            {
                try { Directory.Delete(target, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log("could not remove stale runtime directory " + target + ": " + ex.Message);
                    throw;
                }
            }
            Directory.Move(temp, target);
            log($"extracted BkRemote runtime {hash[..16]} to {target}");
            return target;
        }
        catch
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    public static bool IsReady(string dir, string expectedHash)
    {
        if (!Directory.Exists(dir)) return false;
        if (!File.Exists(Path.Combine(dir, RemotePaths.ViewerExeName))) return false;
        string marker = Path.Combine(dir, RemotePaths.RuntimeVersionFileName);
        try
        {
            return File.Exists(marker)
                && string.Equals(File.ReadAllText(marker).Trim(), expectedHash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void CleanupOldRuntimes(RemotePaths paths, string keepDir, Action<string> log)
    {
        if (!Directory.Exists(paths.RuntimeRoot)) return;
        foreach (string dir in Directory.EnumerateDirectories(paths.RuntimeRoot))
        {
            if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(keepDir), StringComparison.OrdinalIgnoreCase))
                continue;
            string name = Path.GetFileName(dir);
            if (!name.StartsWith(".tmp-", StringComparison.Ordinal) && name.Length != 16) continue;
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log("could not clean runtime directory " + name + ": " + ex.Message);
            }
        }
    }
}
