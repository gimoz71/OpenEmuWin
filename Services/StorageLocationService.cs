using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace OpenEmuWin.Services;

public enum StorageLocationMode
{
    Default = 0,
    Custom = 1,
    Portable = 2
}

public sealed record StorageLocationInfo(StorageLocationMode Mode, string ResolvedPath, string DisplayPath);

public readonly record struct MoveLibraryProgress(
    string Phase,
    int FilesDone,
    int TotalFiles,
    long BytesDone,
    long TotalBytes,
    string CurrentFile);

internal sealed class LocationPointerConfig
{
    public string Mode { get; set; } = "default";
    public string? Path { get; set; }
    public string? RelativePath { get; set; }
}

public static class StorageLocationService
{
    public const string DefaultPortableRelativePath = "OpenEmuWin";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string ExecutableDir =>
        Path.GetDirectoryName(Environment.ProcessPath)
        ?? AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static string DefaultDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenEmuWin");

    public static string PortableMarkerFile => Path.Combine(ExecutableDir, "portable.json");
    public static string PointerFile => Path.Combine(DefaultDataDir, "location.json");

    public static string NormalizeDirPath(string path)
    {
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return full;
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool IsSubPathOf(string candidateDir, string potentialParentDir)
    {
        string cand = NormalizeDirPath(candidateDir);
        string parent = NormalizeDirPath(potentialParentDir);
        if (string.Equals(cand, parent, StringComparison.OrdinalIgnoreCase))
            return false;
        string prefix = parent.EndsWith(Path.DirectorySeparatorChar) ? parent : parent + Path.DirectorySeparatorChar;
        return cand.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static StorageLocationInfo Resolve()
    {
        if (File.Exists(PortableMarkerFile))
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<LocationPointerConfig>(File.ReadAllText(PortableMarkerFile), JsonOpts);
                if (cfg != null && string.Equals(cfg.Mode, "portable", StringComparison.OrdinalIgnoreCase))
                {
                    string rel = string.IsNullOrWhiteSpace(cfg.RelativePath)
                        ? DefaultPortableRelativePath
                        : cfg.RelativePath.Trim();
                    string resolved = NormalizeDirPath(Path.Combine(ExecutableDir, rel));
                    string cleanRel = rel.TrimStart('.', '\\', '/');
                    return new StorageLocationInfo(StorageLocationMode.Portable, resolved, $".\\{cleanRel}");
                }
            }
            catch { }
        }

        if (File.Exists(PointerFile))
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<LocationPointerConfig>(File.ReadAllText(PointerFile), JsonOpts);
                if (cfg != null &&
                    string.Equals(cfg.Mode, "custom", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(cfg.Path))
                {
                    string resolved = NormalizeDirPath(cfg.Path);
                    if (string.Equals(resolved, NormalizeDirPath(DefaultDataDir), StringComparison.OrdinalIgnoreCase))
                        return new StorageLocationInfo(StorageLocationMode.Default, resolved, resolved);
                    return new StorageLocationInfo(StorageLocationMode.Custom, resolved, resolved);
                }
            }
            catch { }
        }

        string def = NormalizeDirPath(DefaultDataDir);
        return new StorageLocationInfo(StorageLocationMode.Default, def, def);
    }

    public static void SaveLocationPointer(
        StorageLocationMode mode,
        string targetDir,
        string portableRelativePath = DefaultPortableRelativePath)
    {
        string normalizedTarget = NormalizeDirPath(targetDir);
        string normalizedDefault = NormalizeDirPath(DefaultDataDir);

        if (mode == StorageLocationMode.Portable)
        {
            var cfg = new LocationPointerConfig
            {
                Mode = "portable",
                RelativePath = portableRelativePath
            };
            File.WriteAllText(PortableMarkerFile, JsonSerializer.Serialize(cfg, JsonOpts));
            TryDeleteFile(PointerFile);
            return;
        }

        TryDeleteFile(PortableMarkerFile);

        if (mode == StorageLocationMode.Default ||
            string.Equals(normalizedTarget, normalizedDefault, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(PointerFile);
            return;
        }

        Directory.CreateDirectory(DefaultDataDir);
        var customCfg = new LocationPointerConfig
        {
            Mode = "custom",
            Path = normalizedTarget
        };
        File.WriteAllText(PointerFile, JsonSerializer.Serialize(customCfg, JsonOpts));
    }

    public static (int fileCount, long totalBytes) MeasureDirectory(string sourceDir)
    {
        if (!Directory.Exists(sourceDir))
            return (0, 0);

        int count = 0;
        long bytes = 0;
        foreach (var file in EnumerateMovableFiles(sourceDir))
        {
            count++;
            try { bytes += new FileInfo(file).Length; } catch { }
        }
        return (count, bytes);
    }

    private static List<string> EnumerateMovableFiles(string sourceDir)
    {
        var list = new List<string>();
        if (!Directory.Exists(sourceDir)) return list;

        string normSource = NormalizeDirPath(sourceDir);
        string normDefault = NormalizeDirPath(DefaultDataDir);
        bool isDefaultRoot = string.Equals(normSource, normDefault, StringComparison.OrdinalIgnoreCase);

        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var file in Directory.EnumerateFiles(normSource, "*", opts))
        {
            string name = Path.GetFileName(file);
            if (isDefaultRoot && string.Equals(name, "location.json", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(name, "LibretroShim.dll", StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(file);
        }
        return list;
    }

    public static async Task MoveLibraryDataAsync(
        string sourceDir,
        string destDir,
        bool deleteSourceAfterVerify,
        IProgress<MoveLibraryProgress>? progress = null,
        CancellationToken ct = default)
    {
        string src = NormalizeDirPath(sourceDir);
        string dst = NormalizeDirPath(destDir);

        if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La cartella di destinazione coincide già con la posizione attuale.");
        if (IsSubPathOf(dst, src))
            throw new InvalidOperationException("La cartella di destinazione non può trovarsi dentro la cartella attuale della libreria.");
        if (IsSubPathOf(src, dst))
            throw new InvalidOperationException("La cartella di destinazione non può contenere direttamente la cartella attuale della libreria.");

        // Probe write permissions in destination
        Directory.CreateDirectory(dst);
        string probe = Path.Combine(dst, $".openemu_write_test_{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(probe, Array.Empty<byte>(), ct);
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new IOException($"Impossibile scrivere nella cartella di destinazione:\n{ex.Message}", ex);
        }

        // Release any pooled SQLite handles (e.g. Cache\openvgdb.sqlite) before moving files
        try
        {
            SqliteConnection.ClearAllPools();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        catch { }

        var files = EnumerateMovableFiles(src);
        long totalBytes = 0;
        var fileLengths = new long[files.Count];
        for (int i = 0; i < files.Count; i++)
        {
            try { fileLengths[i] = new FileInfo(files[i]).Length; } catch { fileLengths[i] = 0; }
            totalBytes += fileLengths[i];
        }

        var copiedPairs = new List<(string srcFile, string dstFile, long expectedLen)>(files.Count);
        long bytesDone = 0;
        long lastReportMs = 0;
        byte[] buffer = new byte[256 * 1024];

        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            string srcFile = files[i];
            string rel = Path.GetRelativePath(src, srcFile);
            string dstFile = Path.Combine(dst, rel);
            string tempDstFile = dstFile + ".openemu_copy.tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);

            try
            {
                using (var inStream = new FileStream(srcFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 256 * 1024, useAsync: true))
                using (var outStream = new FileStream(tempDstFile, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024, useAsync: true))
                {
                    int read;
                    while ((read = await inStream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                    {
                        await outStream.WriteAsync(buffer, 0, read, ct);
                        bytesDone += read;

                        if (progress != null)
                        {
                            long nowMs = Environment.TickCount64;
                            if (nowMs - lastReportMs >= 50)
                            {
                                lastReportMs = nowMs;
                                progress.Report(new MoveLibraryProgress("Copia file libreria...", i, files.Count, bytesDone, totalBytes, rel));
                            }
                        }
                    }
                }

                File.Move(tempDstFile, dstFile, overwrite: true);
                copiedPairs.Add((srcFile, dstFile, fileLengths[i]));
            }
            catch
            {
                TryDeleteFile(tempDstFile);
                throw;
            }

            if (progress != null && (i == 0 || i + 1 == files.Count || Environment.TickCount64 - lastReportMs >= 50))
            {
                lastReportMs = Environment.TickCount64;
                progress.Report(new MoveLibraryProgress("Copia file libreria...", i + 1, files.Count, bytesDone, totalBytes, rel));
            }
        }

        // Verify all copied files before touching source
        progress?.Report(new MoveLibraryProgress("Verifica integrità file...", files.Count, files.Count, bytesDone, totalBytes, ""));
        foreach (var (_, dstFile, expectedLen) in copiedPairs)
        {
            if (!File.Exists(dstFile))
                throw new IOException($"Verifica fallita: file mancante in destinazione ({dstFile}).");
            if (new FileInfo(dstFile).Length != expectedLen)
                throw new IOException($"Verifica fallita: dimensione non corrispondente ({dstFile}).");
        }

        if (deleteSourceAfterVerify && copiedPairs.Count > 0)
        {
            progress?.Report(new MoveLibraryProgress("Pulizia vecchia posizione...", files.Count, files.Count, totalBytes, totalBytes, ""));
            foreach (var (srcFile, _, _) in copiedPairs)
            {
                TryDeleteFile(srcFile);
            }

            try
            {
                var subdirs = Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories)
                    .OrderByDescending(d => d.Length)
                    .ToList();
                foreach (var dir in subdirs)
                {
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(dir).Any())
                            Directory.Delete(dir, recursive: false);
                    }
                    catch { }
                }

                if (!string.Equals(src, NormalizeDirPath(DefaultDataDir), StringComparison.OrdinalIgnoreCase) &&
                    !Directory.EnumerateFileSystemEntries(src).Any())
                {
                    Directory.Delete(src, recursive: false);
                }
            }
            catch { }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }
}
