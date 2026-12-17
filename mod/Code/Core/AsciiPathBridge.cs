using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SpireJukebox.Core;

/// <summary>
/// Maps audio file paths containing non-ASCII characters (such as CJK filenames or folders) to a verified
/// pure-ASCII path for FMOD playback:
/// 1. Prefers a same-volume pure-ASCII cache directory so Windows NTFS hard links succeed with 0 bytes copied
///    and without mutating read-only source file attributes.
/// 2. Falls back to an explicit pure-ASCII temp/cache directory (never writing into mod/Steam install dirs)
///    using single-slot temporary copies that clear ReadOnly on the copy and are cleaned up on stop/shutdown.
/// 3. Re-verifies IsPureAscii(destPath) before returning; returns null if no pure-ASCII path can be produced
///    so LocalAudioEngine cleanly falls back to Godot's native Unicode-safe AudioStreamPlayer.
/// </summary>
public static class AsciiPathBridge
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    public static bool IsPureAscii(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return true;

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 0x20 || c > 0x7E)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Selects the first pure-ASCII cache directory candidate (avoiding non-ASCII user profiles).
    /// Returns null if none of the candidates are pure ASCII.
    /// </summary>
    public static string? ResolveAsciiCacheDirectory(string? preferredDir, params string?[] fallbackCandidates)
    {
        if (!string.IsNullOrWhiteSpace(preferredDir) && IsPureAscii(preferredDir))
            return preferredDir;

        if (fallbackCandidates != null)
        {
            foreach (string? candidate in fallbackCandidates)
            {
                if (!string.IsNullOrWhiteSpace(candidate) && IsPureAscii(candidate))
                    return candidate;
            }
        }

        return null;
    }

    public static string ComputeHardLinkFileName(string sourcePath, long fileLength, long lastWriteTicksUtc)
    {
        string normalized = JukeboxConfigStore.NormalizeTrackKey(sourcePath);
        string composite = $"{normalized}|{fileLength}|{lastWriteTicksUtc}";
        return $"hl_{Hash16(composite)}{SanitizeAsciiExtension(sourcePath)}";
    }

    public static string ComputeTempCopyFileName(string sourcePath)
    {
        string normalized = JukeboxConfigStore.NormalizeTrackKey(sourcePath);
        return $"cp_{Hash16(normalized)}{SanitizeAsciiExtension(sourcePath)}";
    }

    public static AsciiBridgeResult? EnsureAsciiSafePath(
        string sourcePath,
        string? preferredAsciiCacheDir,
        out string? error,
        bool allowSourceDriveRootTemp = true)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            error = "Source audio path is empty.";
            return null;
        }

        if (!File.Exists(sourcePath))
        {
            error = $"Audio file not found: {sourcePath}";
            return null;
        }

        if (IsPureAscii(sourcePath))
        {
            return new AsciiBridgeResult(sourcePath, UsedBridge: false, IsHardLink: false, IsTemporaryCopy: false);
        }

        var srcInfo = new FileInfo(sourcePath);
        string? sourceRoot = TryGetPathRoot(sourcePath);

        // Phase 1: Try same-volume pure-ASCII candidates for 0-byte NTFS hard link (never touches source attributes).
        if (OperatingSystem.IsWindows())
        {
            foreach (string sameVolDir in EnumerateSameVolumeCandidates(sourceRoot, preferredAsciiCacheDir, allowSourceDriveRootTemp))
            {
                if (!IsPureAscii(sameVolDir))
                    continue;

                if (!TryEnsureDirectory(sameVolDir))
                    continue;

                string hlDest = Path.Combine(sameVolDir, ComputeHardLinkFileName(sourcePath, srcInfo.Length, srcInfo.LastWriteTimeUtc.Ticks));
                if (!IsPureAscii(hlDest))
                    continue;

                if (File.Exists(hlDest))
                {
                    return new AsciiBridgeResult(hlDest, UsedBridge: true, IsHardLink: true, IsTemporaryCopy: false);
                }

                try
                {
                    if (CreateHardLinkW(hlDest, sourcePath, IntPtr.Zero) && IsPureAscii(hlDest))
                    {
                        return new AsciiBridgeResult(hlDest, UsedBridge: true, IsHardLink: true, IsTemporaryCopy: false);
                    }
                }
                catch
                {
                    // Fall through to next candidate / copy fallback
                }
            }
        }

        // Phase 2: Cross-volume (or non-NTFS) single-slot temporary copy in a verified pure-ASCII cache dir.
        string? copyCacheDir = SelectCopyCacheDirectory(preferredAsciiCacheDir);
        if (string.IsNullOrWhiteSpace(copyCacheDir) || !IsPureAscii(copyCacheDir))
        {
            error = "No pure-ASCII cache directory available for FMOD bridge; falling back to Godot.";
            return null;
        }

        try
        {
            Directory.CreateDirectory(copyCacheDir);
            string cpDest = Path.Combine(copyCacheDir, ComputeTempCopyFileName(sourcePath));
            if (!IsPureAscii(cpDest))
            {
                error = "Resolved bridge path is not pure ASCII.";
                return null;
            }

            // Clean up any stale cross-volume temp copies (single-slot cap prevents gigabyte accumulation)
            PurgeOtherTempCopies(copyCacheDir, keepPath: cpDest);

            if (File.Exists(cpDest))
            {
                var dstInfo = new FileInfo(cpDest);
                if (dstInfo.Length == srcInfo.Length
                    && Math.Abs((dstInfo.LastWriteTimeUtc - srcInfo.LastWriteTimeUtc).TotalSeconds) <= 2.0)
                {
                    // Ensure ReadOnly is cleared on our copy (never called on hard links!)
                    ClearReadOnlyOnCopy(cpDest);
                    return new AsciiBridgeResult(cpDest, UsedBridge: true, IsHardLink: false, IsTemporaryCopy: true);
                }

                ClearReadOnlyOnCopy(cpDest);
                try { File.Delete(cpDest); } catch { /* overwrite below */ }
            }

            File.Copy(sourcePath, cpDest, overwrite: true);
            ClearReadOnlyOnCopy(cpDest);
            try { File.SetLastWriteTimeUtc(cpDest, srcInfo.LastWriteTimeUtc); } catch { /* best effort */ }

            if (!IsPureAscii(cpDest))
            {
                TryDeleteTempCopy(cpDest);
                error = "Copied bridge path failed ASCII check.";
                return null;
            }

            return new AsciiBridgeResult(cpDest, UsedBridge: true, IsHardLink: false, IsTemporaryCopy: true);
        }
        catch (Exception ex)
        {
            error = $"Failed to create ASCII bridge copy: {ex.Message}";
            return null;
        }
    }

    /// <summary>
    /// Safely deletes a cross-volume temporary copy (only files prefixed with "cp_"), clearing ReadOnly first.
    /// Never deletes or modifies hard links or original source files.
    /// </summary>
    public static void TryDeleteTempCopy(string? tempCopyPath)
    {
        if (string.IsNullOrWhiteSpace(tempCopyPath))
            return;

        try
        {
            string fileName = Path.GetFileName(tempCopyPath);
            if (!fileName.StartsWith("cp_", StringComparison.OrdinalIgnoreCase))
                return;

            if (!File.Exists(tempCopyPath))
                return;

            ClearReadOnlyOnCopy(tempCopyPath);
            File.Delete(tempCopyPath);
        }
        catch
        {
            // Ignore locked/already-deleted temp copies
        }
    }

    public static void CleanupAllTempCopies(string? cacheDir)
    {
        if (string.IsNullOrWhiteSpace(cacheDir) || !Directory.Exists(cacheDir))
            return;

        PurgeOtherTempCopies(cacheDir, keepPath: null);
    }

    private static IEnumerable<string> EnumerateSameVolumeCandidates(
        string? sourceRoot,
        string? preferredAsciiCacheDir,
        bool allowSourceDriveRootTemp)
    {
        if (string.IsNullOrWhiteSpace(sourceRoot))
            yield break;

        var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Preferred cache dir if on same volume
        if (!string.IsNullOrWhiteSpace(preferredAsciiCacheDir)
            && IsSameVolume(sourceRoot, preferredAsciiCacheDir)
            && IsPureAscii(preferredAsciiCacheDir)
            && yielded.Add(preferredAsciiCacheDir))
        {
            yield return preferredAsciiCacheDir;
        }

        // 2. Environment TEMP/TMP if on same volume
        string? envTemp = GetEnvTempCacheDir();
        if (!string.IsNullOrWhiteSpace(envTemp)
            && IsSameVolume(sourceRoot, envTemp)
            && IsPureAscii(envTemp)
            && yielded.Add(envTemp))
        {
            yield return envTemp;
        }

        // 3. Source drive <root>Temp\SpireJukeboxCache (avoids writing to C: and enables 0-byte NTFS hard link on D:/E:/G: etc.)
        if (allowSourceDriveRootTemp && !IsCDriveRoot(sourceRoot))
        {
            string driveTemp = Path.Combine(sourceRoot, "Temp", "SpireJukeboxCache");
            if (IsPureAscii(driveTemp) && yielded.Add(driveTemp))
            {
                yield return driveTemp;
            }
        }
    }

    private static string? SelectCopyCacheDirectory(string? preferredAsciiCacheDir)
    {
        string? envTemp = GetEnvTempCacheDir();

        // Prefer an explicit off-C: TEMP/TMP directory when available
        if (!string.IsNullOrWhiteSpace(envTemp) && IsPureAscii(envTemp) && !IsOnCDrive(envTemp))
            return envTemp;

        if (!string.IsNullOrWhiteSpace(preferredAsciiCacheDir) && IsPureAscii(preferredAsciiCacheDir))
            return preferredAsciiCacheDir;

        if (!string.IsNullOrWhiteSpace(envTemp) && IsPureAscii(envTemp))
            return envTemp;

        return null;
    }

    private static string? GetEnvTempCacheDir()
    {
        string? raw = Environment.GetEnvironmentVariable("TEMP");
        if (string.IsNullOrWhiteSpace(raw))
            raw = Environment.GetEnvironmentVariable("TMP");
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        try
        {
            return Path.Combine(Path.GetFullPath(raw.Trim()), "SpireJukeboxCache");
        }
        catch
        {
            return null;
        }
    }

    private static void PurgeOtherTempCopies(string cacheDir, string? keepPath)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(cacheDir, "cp_*", SearchOption.TopDirectoryOnly))
            {
                if (keepPath != null && string.Equals(file, keepPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                TryDeleteTempCopy(file);
            }
        }
        catch
        {
            // Best effort cleanup
        }
    }

    private static void ClearReadOnlyOnCopy(string copyPath)
    {
        try
        {
            var attrs = File.GetAttributes(copyPath);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(copyPath, attrs & ~FileAttributes.ReadOnly);
            }
        }
        catch
        {
            // Ignore attribute errors
        }
    }

    private static bool TryEnsureDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            return Directory.Exists(dir);
        }
        catch
        {
            return false;
        }
    }

    private static string? TryGetPathRoot(string path)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(path)); }
        catch { return null; }
    }

    private static bool IsSameVolume(string sourceRoot, string candidatePath)
    {
        string? candRoot = TryGetPathRoot(candidatePath);
        return !string.IsNullOrEmpty(candRoot)
            && string.Equals(sourceRoot, candRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCDriveRoot(string? root) =>
        !string.IsNullOrEmpty(root) && root.StartsWith("C:", StringComparison.OrdinalIgnoreCase);

    private static bool IsOnCDrive(string path) =>
        IsCDriveRoot(TryGetPathRoot(path));

    private static string Hash16(string input)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    private static string SanitizeAsciiExtension(string sourcePath)
    {
        string ext = Path.GetExtension(sourcePath);
        var cleanExt = new StringBuilder();
        if (!string.IsNullOrEmpty(ext) && ext[0] == '.')
        {
            cleanExt.Append('.');
            for (int i = 1; i < ext.Length && cleanExt.Length < 10; i++)
            {
                char c = char.ToLowerInvariant(ext[i]);
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                    cleanExt.Append(c);
            }
        }
        return cleanExt.Length > 1 ? cleanExt.ToString() : ".bin";
    }
}
