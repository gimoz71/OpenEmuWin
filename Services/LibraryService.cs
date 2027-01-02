using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

public readonly record struct ScanProgress(string Phase, int Done, int Total, int Added, string CurrentItem, bool IsIndeterminate = false);

/// <summary>Outcome of <see cref="LibraryService.CleanupLibraryAsync"/>.</summary>
public sealed record LibraryCleanupResult(
    int RemovedMissing,
    int RemovedJunk,
    int RemovedDuplicates,
    int KeptOffline,
    int RemovedStaleExclusions,
    IReadOnlyList<string> RemovedTitles)
{
    public int TotalRemoved => RemovedMissing + RemovedJunk + RemovedDuplicates;
}

public sealed record MultiDiscGroupResult(int GroupsCreated, int DiscsMerged, IReadOnlyList<string> GroupTitles);

public sealed record CacheCleanupResult(int OrphanExtractedRemoved, int BoxArtFilesRemoved, int GameInfoFilesRemoved, long BytesFreed);

public sealed record ConsolidateResult(int Copied, int SkippedMissing, int Failed, long BytesCopied, int SourceFilesDeleted = 0);

public class LibraryData
{
    public List<GameEntry> Games { get; set; } = new();
    public List<SaveStateEntry> SaveStates { get; set; } = new();
    public List<ScreenshotEntry> Screenshots { get; set; } = new();
    public List<CollectionEntry> Collections { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(LibraryData))]
[JsonSerializable(typeof(AppSettings))]
internal partial class LibraryJsonContext : JsonSerializerContext
{
}

public class LibraryService
{
    public string BaseDataDir { get; private set; } = "";
    public string RomsDir { get; private set; } = "";
    public string SaveStatesDir { get; private set; } = "";
    public string BatterySavesDir { get; private set; } = "";
    public string ScreenshotsDir { get; private set; } = "";
    public string SystemBiosDir { get; private set; } = "";
    public string ManualsDir { get; private set; } = "";
    public StorageLocationInfo Location { get; private set; } = null!;

    private string _libraryFile = "";
    private string _settingsFile = "";

    public ObservableCollection<GameEntry> Games { get; } = new();
    public ObservableCollection<SaveStateEntry> SaveStates { get; } = new();
    public ObservableCollection<ScreenshotEntry> Screenshots { get; } = new();
    public ObservableCollection<CollectionEntry> Collections { get; } = new();
    public AppSettings Settings { get; private set; } = new();

    public BoxArtService BoxArt { get; private set; } = null!;
    public GameInfoService GameInfo { get; private set; } = null!;
    public ConsoleInfoService ConsoleInfo { get; private set; } = null!;
    public OverlayService Overlays { get; private set; } = null!;
    public bool IsPlayerSubprocess { get; set; }
    public event Action<GameEntry>? GameArtUpdated;
    public event Action<GameEntry>? GameMetadataUpdated;

    private Timer? _saveDebounceTimer;
    private readonly object _saveLock = new();
    private readonly HashSet<string> _playedGameIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _createdSaveStateIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deletedSaveStateIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _createdScreenshotIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deletedScreenshotIds = new(StringComparer.Ordinal);

    public LibraryService(StorageLocationInfo? locationOverride = null)
    {
        var loc = locationOverride ?? StorageLocationService.Resolve();
        ApplyBaseDataDir(loc.ResolvedPath, loc);
        Load();
        SyncBoxArtSettings();
    }

    public void SyncBoxArtSettings()
    {
        if (BoxArt == null) return;
        BoxArt.RegionPriority = string.IsNullOrWhiteSpace(Settings.CoverRegionPriority)
            ? "eu_us_jp"
            : Settings.CoverRegionPriority;
        BoxArt.SteamGridDbApiKey = Settings.SteamGridDbApiKey ?? "";
    }

    public async Task<bool> ApplyCoverFromUrlAsync(
        GameEntry game,
        string url,
        string sourceLabel,
        byte[]? fallbackBytes = null,
        CancellationToken ct = default,
        string? fallbackUrl = null)
    {
        SyncBoxArtSettings();
        var saved = await BoxArt.ApplyCoverFromUrlAsync(game, url, sourceLabel, fallbackBytes, ct, fallbackUrl);
        if (saved == null) return false;
        Application.Current?.Dispatcher.Invoke(() => GameArtUpdated?.Invoke(game));
        Save();
        return true;
    }

    public string GetSystemBiosDir(string? systemId, bool create = true) =>
        DataTaxonomyService.GetSystemBiosDir(SystemBiosDir, systemId, create);

    public bool BiosFileExists(string systemId, string fileName) =>
        DataTaxonomyService.BiosFileExists(SystemBiosDir, systemId, fileName);

    public string ResolveBiosFilePath(string systemId, string fileName) =>
        DataTaxonomyService.ResolveBiosFilePath(SystemBiosDir, systemId, fileName);

    public void MigrateLegacyDataLayout()
    {
        if (DataTaxonomyService.MigrateLegacyDataLayout(BaseDataDir, BatterySavesDir, Games.ToList(), Settings))
            Save();
    }

    public string SetCustomBoxArtAndNotify(GameEntry game, string localImagePath)
    {
        string saved = BoxArt.SetCustomBoxArt(game, localImagePath);
        Application.Current?.Dispatcher.Invoke(() => GameArtUpdated?.Invoke(game));
        Save();
        return saved;
    }

    private void ApplyBaseDataDir(string baseDataDir, StorageLocationInfo locationInfo)
    {
        Location = locationInfo;
        BaseDataDir = StorageLocationService.NormalizeDirPath(baseDataDir);
        RomsDir = Path.Combine(BaseDataDir, "Game Library");
        SaveStatesDir = Path.Combine(BaseDataDir, "Save States");
        BatterySavesDir = Path.Combine(BaseDataDir, "Battery Saves");
        ScreenshotsDir = Path.Combine(BaseDataDir, "Screenshots");
        SystemBiosDir = Path.Combine(BaseDataDir, "BIOS");
        ManualsDir = Path.Combine(BaseDataDir, "Manuals");

        Directory.CreateDirectory(BaseDataDir);
        Directory.CreateDirectory(RomsDir);
        Directory.CreateDirectory(SaveStatesDir);
        Directory.CreateDirectory(BatterySavesDir);
        Directory.CreateDirectory(ScreenshotsDir);
        Directory.CreateDirectory(SystemBiosDir);
        Directory.CreateDirectory(ManualsDir);
        DataTaxonomyService.OrganizeBiosDirectory(SystemBiosDir);

        _libraryFile = Path.Combine(BaseDataDir, "library.json");
        _settingsFile = Path.Combine(BaseDataDir, "settings.json");
        BoxArt = new BoxArtService(BaseDataDir);
        GameInfo = new GameInfoService(BaseDataDir, BoxArt, () => Screenshots.ToList());
        Overlays = new OverlayService(BaseDataDir, SystemBiosDir);
        ConsoleInfo = new ConsoleInfoService(BaseDataDir, BoxArt);
    }

    private string ToStoredPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        string full;
        try { full = Path.GetFullPath(path); }
        catch { return path; }

        string baseNorm = StorageLocationService.NormalizeDirPath(BaseDataDir);
        if (string.Equals(full, baseNorm, StringComparison.OrdinalIgnoreCase))
            return ".";

        string prefix = baseNorm.EndsWith(Path.DirectorySeparatorChar) ? baseNorm : baseNorm + Path.DirectorySeparatorChar;
        if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return ".\\" + Path.GetRelativePath(baseNorm, full);

        return path;
    }

    private string ResolveStoredPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        if (!Path.IsPathRooted(path))
            return Path.GetFullPath(Path.Combine(BaseDataDir, path));
        return path;
    }

    private static string RewritePathPrefix(string? path, string oldBaseDir, string newBaseDir)
    {
        if (string.IsNullOrEmpty(path)) return "";
        string full;
        try { full = Path.GetFullPath(path); }
        catch { return path; }

        string oldNorm = StorageLocationService.NormalizeDirPath(oldBaseDir);
        string newNorm = StorageLocationService.NormalizeDirPath(newBaseDir);
        if (string.Equals(full, oldNorm, StringComparison.OrdinalIgnoreCase))
            return newNorm;

        string prefix = oldNorm.EndsWith(Path.DirectorySeparatorChar) ? oldNorm : oldNorm + Path.DirectorySeparatorChar;
        if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return Path.Combine(newNorm, Path.GetRelativePath(oldNorm, full));

        return path;
    }

    public bool IsPathInsideLibrary(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            string full = StorageLocationService.NormalizeDirPath(path);
            string baseNorm = StorageLocationService.NormalizeDirPath(BaseDataDir);
            if (string.Equals(full, baseNorm, StringComparison.OrdinalIgnoreCase))
                return true;
            string prefix = baseNorm.EndsWith(Path.DirectorySeparatorChar) ? baseNorm : baseNorm + Path.DirectorySeparatorChar;
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public bool IsPathInsideRomsDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            string full = StorageLocationService.NormalizeDirPath(path);
            string romsNorm = StorageLocationService.NormalizeDirPath(RomsDir);
            if (string.Equals(full, romsNorm, StringComparison.OrdinalIgnoreCase))
                return true;
            string prefix = romsNorm.EndsWith(Path.DirectorySeparatorChar) ? romsNorm : romsNorm + Path.DirectorySeparatorChar;
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public int GetExternalGamesCount() => Games.Count(g => !IsPathInsideLibrary(g.RomPath));

    public (int consolidatable, int missingOnDisk) GetExternalGamesBreakdown()
    {
        int consolidatable = 0, missing = 0;
        foreach (var g in Games)
        {
            if (IsPathInsideLibrary(g.RomPath)) continue;
            if (!string.IsNullOrWhiteSpace(g.RomPath) && File.Exists(g.RomPath))
                consolidatable++;
            else
                missing++;
        }
        return (consolidatable, missing);
    }

    public int CountGamesUnderFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return 0;
        string prefix = StorageLocationService.NormalizeDirPath(folderPath) + Path.DirectorySeparatorChar;
        return Games.Count(g => !string.IsNullOrWhiteSpace(g.RomPath) &&
                                NormalizePathKey(g.RomPath).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public int RemoveGamesUnderFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return 0;
        string prefix = StorageLocationService.NormalizeDirPath(folderPath) + Path.DirectorySeparatorChar;
        var toDrop = Games.Where(g => !string.IsNullOrWhiteSpace(g.RomPath) &&
                                      NormalizePathKey(g.RomPath).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        if (toDrop.Count == 0) return 0;
        foreach (var g in toDrop)
            Games.Remove(g);
        Save();
        return toDrop.Count;
    }

    public async Task RelocateLibraryAsync(
        StorageLocationMode targetMode,
        string targetDir,
        bool deleteOldFiles,
        IProgress<MoveLibraryProgress>? progress = null,
        CancellationToken ct = default,
        bool consolidateExternalRoms = false)
    {
        Save();
        string oldBaseDir = BaseDataDir;

        await StorageLocationService.MoveLibraryDataAsync(oldBaseDir, targetDir, deleteOldFiles, progress, ct);
        StorageLocationService.SaveLocationPointer(targetMode, targetDir);

        var resolvedLoc = targetMode == StorageLocationMode.Portable
            ? new StorageLocationInfo(StorageLocationMode.Portable, StorageLocationService.NormalizeDirPath(targetDir), $".\\{StorageLocationService.DefaultPortableRelativePath}")
            : StorageLocationService.Resolve();

        void ApplyInMemory()
        {
            ApplyBaseDataDir(targetDir, resolvedLoc);
            foreach (var g in Games)
            {
                g.RomPath = RewritePathPrefix(g.RomPath, oldBaseDir, targetDir);
                if (!string.IsNullOrEmpty(g.CoverArtPath))
                    g.CoverArtPath = RewritePathPrefix(g.CoverArtPath, oldBaseDir, targetDir);
                if (!string.IsNullOrEmpty(g.SourceArchive))
                    g.SourceArchive = RewritePathPrefix(g.SourceArchive, oldBaseDir, targetDir);
                if (!string.IsNullOrEmpty(g.ManualPath))
                    g.ManualPath = RewritePathPrefix(g.ManualPath, oldBaseDir, targetDir);
            }
            foreach (var s in SaveStates)
            {
                s.StatePath = RewritePathPrefix(s.StatePath, oldBaseDir, targetDir);
                if (!string.IsNullOrEmpty(s.ThumbnailPath))
                    s.ThumbnailPath = RewritePathPrefix(s.ThumbnailPath, oldBaseDir, targetDir);
            }
            foreach (var sc in Screenshots)
            {
                sc.ImagePath = RewritePathPrefix(sc.ImagePath, oldBaseDir, targetDir);
            }
            Settings.RomFolders = Settings.RomFolders
                .Select(f => RewritePathPrefix(f, oldBaseDir, targetDir))
                .Where(f => !IsSameDir(f, RomsDir))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            Settings.RemovedRomPaths = Settings.RemovedRomPaths.Select(r => RewritePathPrefix(r, oldBaseDir, targetDir)).ToList();
            App.Cores?.RelocateTo(BaseDataDir);
        }

        var disp = Application.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess())
            disp.Invoke(ApplyInMemory);
        else
            ApplyInMemory();

        if (consolidateExternalRoms)
            await ConsolidateExternalRomsAsync(progress, ct, deleteSourceAfterVerify: deleteOldFiles);

        Save();
    }

    private static bool IsSameDir(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            return string.Equals(
                StorageLocationService.NormalizeDirPath(a),
                StorageLocationService.NormalizeDirPath(b),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public async Task<ConsolidateResult> ConsolidateExternalRomsAsync(
        IProgress<MoveLibraryProgress>? progress = null,
        CancellationToken ct = default,
        bool deleteSourceAfterVerify = false)
    {
        var disp = Application.Current?.Dispatcher;
        List<GameEntry> externalGames = (disp != null && !disp.CheckAccess()
            ? disp.Invoke(() => Games.Where(g => !IsPathInsideLibrary(g.RomPath)).ToList())
            : Games.Where(g => !IsPathInsideLibrary(g.RomPath)).ToList());

        if (externalGames.Count == 0)
            return new ConsolidateResult(0, 0, 0, 0, 0);

        int copied = 0, skippedMissing = 0, failed = 0, deletedCount = 0;
        long totalBytesCopied = 0;
        var verifiedSourcePairs = new List<(string srcFile, string dstFile, long expectedLen)>();

        await Task.Run(() =>
        {
            // Phase 1: Copy all external ROMs (and companion disc files) and verify every copied file
            for (int i = 0; i < externalGames.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var game = externalGames[i];
                progress?.Report(new MoveLibraryProgress(
                    deleteSourceAfterVerify ? "Spostamento ROM nella libreria..." : "Copia ROM nella libreria...",
                    i,
                    externalGames.Count,
                    totalBytesCopied,
                    totalBytesCopied,
                    game.Title));

                if (string.IsNullOrWhiteSpace(game.RomPath) || !File.Exists(game.RomPath))
                {
                    skippedMissing++;
                    continue;
                }

                var sys = ConsoleSystem.GetById(game.SystemId);
                if (sys == null)
                {
                    failed++;
                    continue;
                }

                try
                {
                    var gamePairs = new List<(string srcFile, string dstFile, long expectedLen)>();
                    string newPath = CopyRomIntoManagedLibrary(game.RomPath, sys, out long bytes, gamePairs);

                    // Verify every copied destination file exists and matches expected byte length
                    bool allVerified = File.Exists(newPath);
                    foreach (var (_, dstFile, expectedLen) in gamePairs)
                    {
                        if (!File.Exists(dstFile) || new FileInfo(dstFile).Length != expectedLen)
                        {
                            allVerified = false;
                            break;
                        }
                    }

                    if (!allVerified)
                    {
                        failed++;
                        continue;
                    }

                    totalBytesCopied += bytes;
                    verifiedSourcePairs.AddRange(gamePairs);

                    void UpdateGame()
                    {
                        game.RomPath = newPath;
                        if (!string.IsNullOrEmpty(game.SourceArchive) && !IsPathInsideLibrary(game.SourceArchive))
                            game.SourceArchive = null;
                    }
                    if (disp != null && !disp.CheckAccess()) disp.Invoke(UpdateGame);
                    else UpdateGame();
                    copied++;
                }
                catch
                {
                    failed++;
                }
            }
        }, ct);

        // Phase 2: Persist updated relative paths in library.json BEFORE deleting any source files
        if (copied > 0)
            Save();

        // Phase 3: Safely delete verified external source files only if requested and no game still references them
        if (deleteSourceAfterVerify && verifiedSourcePairs.Count > 0)
        {
            List<string> stillReferencedPaths = (disp != null && !disp.CheckAccess()
                ? disp.Invoke(() => Games.Select(g => NormalizePathKey(g.RomPath)).ToList())
                : Games.Select(g => NormalizePathKey(g.RomPath)).ToList());
            var stillReferencedSet = new HashSet<string>(stillReferencedPaths, StringComparer.OrdinalIgnoreCase);

            await Task.Run(() =>
            {
                progress?.Report(new MoveLibraryProgress(
                    "Pulizia file dalla vecchia posizione...",
                    externalGames.Count,
                    externalGames.Count,
                    totalBytesCopied,
                    totalBytesCopied,
                    ""));

                var deletedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (srcFile, dstFile, expectedLen) in verifiedSourcePairs)
                {
                    string normSrc = NormalizePathKey(srcFile);
                    if (deletedSet.Contains(normSrc)) continue;
                    if (IsPathInsideLibrary(srcFile)) continue;
                    if (stillReferencedSet.Contains(normSrc)) continue;

                    try
                    {
                        if (File.Exists(srcFile) && File.Exists(dstFile) && new FileInfo(dstFile).Length == expectedLen)
                        {
                            File.Delete(srcFile);
                            deletedSet.Add(normSrc);
                            deletedCount++;
                        }
                    }
                    catch { }
                }
            }, ct);
        }

        progress?.Report(new MoveLibraryProgress(
            "Consolidamento completato",
            externalGames.Count,
            externalGames.Count,
            totalBytesCopied,
            totalBytesCopied,
            ""));

        return new ConsolidateResult(copied, skippedMissing, failed, totalBytesCopied, deletedCount);
    }

    private string CopyRomIntoManagedLibrary(
        string sourceRomPath,
        ConsoleSystem sys,
        out long bytesCopied,
        List<(string srcFile, string dstFile, long expectedLen)>? copiedPairs = null)
    {
        bytesCopied = 0;
        if (IsPathInsideRomsDir(sourceRomPath))
            return sourceRomPath;

        string sysDir = Path.Combine(RomsDir, SanitizeFileName(sys.Name));
        Directory.CreateDirectory(sysDir);

        string ext = Path.GetExtension(sourceRomPath).ToLowerInvariant();
        string fileName = Path.GetFileName(sourceRomPath);
        string srcDir = Path.GetDirectoryName(sourceRomPath) ?? "";

        // Multi-file disc formats (.m3u, .cue, .ccd): copy into a dedicated game subfolder preserving relative sheet references
        if (ext == ".m3u")
        {
            string gameFolder = Path.Combine(sysDir, SanitizeFileName(Path.GetFileNameWithoutExtension(sourceRomPath)));
            Directory.CreateDirectory(gameFolder);
            var copiedLines = new List<string>();
            foreach (var rawLine in File.ReadAllLines(sourceRomPath))
            {
                string trimmed = rawLine.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
                {
                    copiedLines.Add(rawLine);
                    continue;
                }
                string discSrc = Path.GetFullPath(Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(srcDir, trimmed));
                if (File.Exists(discSrc))
                {
                    string copiedDisc = CopySingleOrDiscSheetToDir(discSrc, gameFolder, ref bytesCopied, copiedPairs);
                    copiedLines.Add(Path.GetFileName(copiedDisc));
                }
                else
                {
                    copiedLines.Add(trimmed);
                }
            }
            string destM3u = Path.Combine(gameFolder, fileName);
            File.WriteAllLines(destM3u, copiedLines);
            long m3uLen = new FileInfo(destM3u).Length;
            copiedPairs?.Add((sourceRomPath, destM3u, m3uLen));
            return destM3u;
        }

        if (ext is ".cue" or ".ccd")
        {
            string gameFolder = Path.Combine(sysDir, SanitizeFileName(Path.GetFileNameWithoutExtension(sourceRomPath)));
            Directory.CreateDirectory(gameFolder);
            return CopySingleOrDiscSheetToDir(sourceRomPath, gameFolder, ref bytesCopied, copiedPairs);
        }

        // Single-file ROM (or arcade .zip/.7z): copy directly into Game Library\<ConsoleName>\
        string destPath = GetNonCollidingDestPath(sysDir, fileName, sourceRomPath);
        long srcLen = new FileInfo(sourceRomPath).Length;
        if (!File.Exists(destPath))
        {
            File.Copy(sourceRomPath, destPath, overwrite: false);
            try { bytesCopied += new FileInfo(destPath).Length; } catch { }
        }
        copiedPairs?.Add((sourceRomPath, destPath, srcLen));
        return destPath;
    }

    private static readonly Regex CueFileDirectiveRegex = new(
        @"^\s*FILE\s+(?:""([^""]+)""|(\S+))\s+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string CopySingleOrDiscSheetToDir(
        string sheetPath,
        string destDir,
        ref long bytesCopied,
        List<(string srcFile, string dstFile, long expectedLen)>? copiedPairs = null)
    {
        string ext = Path.GetExtension(sheetPath).ToLowerInvariant();
        string srcDir = Path.GetDirectoryName(sheetPath) ?? "";
        string fileName = Path.GetFileName(sheetPath);
        string destSheet = Path.Combine(destDir, fileName);

        if (ext == ".cue")
        {
            var outLines = new List<string>();
            foreach (var line in File.ReadAllLines(sheetPath))
            {
                var m = CueFileDirectiveRegex.Match(line);
                if (m.Success)
                {
                    string trackRef = !string.IsNullOrEmpty(m.Groups[1].Value) ? m.Groups[1].Value : m.Groups[2].Value;
                    string trackSrc = Path.GetFullPath(Path.IsPathRooted(trackRef) ? trackRef : Path.Combine(srcDir, trackRef));
                    if (File.Exists(trackSrc))
                    {
                        string trackName = Path.GetFileName(trackSrc);
                        string trackDst = Path.Combine(destDir, trackName);
                        long trackLen = new FileInfo(trackSrc).Length;
                        if (!File.Exists(trackDst))
                        {
                            File.Copy(trackSrc, trackDst, overwrite: false);
                            try { bytesCopied += new FileInfo(trackDst).Length; } catch { }
                        }
                        copiedPairs?.Add((trackSrc, trackDst, trackLen));
                        if (!string.Equals(trackRef, trackName, StringComparison.Ordinal))
                        {
                            outLines.Add(line.Replace(trackRef, trackName));
                            continue;
                        }
                    }
                }
                outLines.Add(line);
            }
            File.WriteAllLines(destSheet, outLines);
            long cueLen = new FileInfo(destSheet).Length;
            bytesCopied += cueLen;
            copiedPairs?.Add((sheetPath, destSheet, cueLen));
            return destSheet;
        }

        if (ext == ".ccd")
        {
            string stem = Path.GetFileNameWithoutExtension(sheetPath);
            foreach (var compExt in new[] { ".ccd", ".img", ".sub" })
            {
                string compSrc = Path.Combine(srcDir, stem + compExt);
                if (File.Exists(compSrc))
                {
                    string compDst = Path.Combine(destDir, stem + compExt);
                    long compLen = new FileInfo(compSrc).Length;
                    if (!File.Exists(compDst))
                    {
                        File.Copy(compSrc, compDst, overwrite: false);
                        try { bytesCopied += new FileInfo(compDst).Length; } catch { }
                    }
                    copiedPairs?.Add((compSrc, compDst, compLen));
                }
            }
            return destSheet;
        }

        long len = new FileInfo(sheetPath).Length;
        if (!File.Exists(destSheet))
        {
            File.Copy(sheetPath, destSheet, overwrite: false);
            try { bytesCopied += new FileInfo(destSheet).Length; } catch { }
        }
        copiedPairs?.Add((sheetPath, destSheet, len));
        return destSheet;
    }

    private static string GetNonCollidingDestPath(string destDir, string fileName, string sourcePath)
    {
        string candidate = Path.Combine(destDir, fileName);
        if (!File.Exists(candidate))
            return candidate;

        try
        {
            var srcInfo = new FileInfo(sourcePath);
            var dstInfo = new FileInfo(candidate);
            if (srcInfo.Length == dstInfo.Length &&
                string.Equals(ComputeQuickCrc32(sourcePath), ComputeQuickCrc32(candidate), StringComparison.OrdinalIgnoreCase))
            {
                return candidate; // Identical ROM already present in managed library
            }
        }
        catch { }

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int n = 2; n < 1000; n++)
        {
            string next = Path.Combine(destDir, $"{stem}_{n}{ext}");
            if (!File.Exists(next))
                return next;
        }
        return Path.Combine(destDir, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    public void Load()
    {
        if (File.Exists(_settingsFile))
        {
            try
            {
                using var fs = File.OpenRead(_settingsFile);
                var loaded = JsonSerializer.Deserialize(fs, LibraryJsonContext.Default.AppSettings);
                if (loaded != null)
                {
                    loaded.RomFolders = loaded.RomFolders
                        .Select(ResolveStoredPath)
                        .Where(f => !string.IsNullOrWhiteSpace(f) && !IsSameDir(f, RomsDir))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    loaded.RemovedRomPaths = loaded.RemovedRomPaths.Select(ResolveStoredPath).ToList();
                    loaded.CopyRomsToLibrary = true;
                    Settings = loaded;
                }
            }
            catch { }
        }

        if (File.Exists(_libraryFile))
        {
            try
            {
                using var fs = File.OpenRead(_libraryFile);
                var data = JsonSerializer.Deserialize(fs, LibraryJsonContext.Default.LibraryData);
                if (data != null)
                {
                    Games.Clear();
                    foreach (var g in data.Games)
                    {
                        g.RomPath = ResolveStoredPath(g.RomPath);
                        if (IsJunkFile(g.RomPath)) continue;
                        if (!string.IsNullOrEmpty(g.CoverArtPath))
                            g.CoverArtPath = ResolveStoredPath(g.CoverArtPath);
                        if (!string.IsNullOrEmpty(g.SourceArchive))
                            g.SourceArchive = ResolveStoredPath(g.SourceArchive);
                        if (!string.IsNullOrEmpty(g.ManualPath))
                            g.ManualPath = ResolveStoredPath(g.ManualPath);
                        Games.Add(g);
                    }

                    SaveStates.Clear();
                    foreach (var s in data.SaveStates)
                    {
                        s.StatePath = ResolveStoredPath(s.StatePath);
                        if (!string.IsNullOrEmpty(s.ThumbnailPath))
                            s.ThumbnailPath = ResolveStoredPath(s.ThumbnailPath);
                        SaveStates.Add(s);
                    }

                    Screenshots.Clear();
                    foreach (var sc in data.Screenshots)
                    {
                        sc.ImagePath = ResolveStoredPath(sc.ImagePath);
                        Screenshots.Add(sc);
                    }

                    Collections.Clear();
                    foreach (var c in data.Collections) Collections.Add(c);
                }
            }
            catch { }
        }
    }

    public void RecordPlayedGame(GameEntry game)
    {
        SyncBoxArtSettings();
        lock (_saveLock)
            _playedGameIds.Add(game.Id);
    }

    public void RecordPlayDuration(GameEntry game, int deltaSeconds)
    {
        if (deltaSeconds <= 0) return;
        SyncBoxArtSettings();
        lock (_saveLock)
            _playedGameIds.Add(game.Id);

        void Apply()
        {
            game.TotalPlaySeconds += deltaSeconds;
        }
        var disp = Application.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess()) disp.Invoke(Apply);
        else Apply();
        ScheduleSave();
    }

    private string GetLibraryMutexName()
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(BaseDataDir.ToUpperInvariant()));
        return "Local\\OpenEmuWin_Lib_" + Convert.ToHexString(hash, 0, 8);
    }

    private void ExecuteWithLibraryMutex(Action action)
    {
        using var mutex = new Mutex(false, GetLibraryMutexName());
        bool acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            action();
        }
        finally
        {
            if (acquired)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }

    private static void WriteTextAtomic(string path, string content)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        string tmp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    private GameEntry CloneGameForStorage(GameEntry g) => new()
    {
        Id = g.Id,
        SystemId = g.SystemId,
        RomPath = ToStoredPath(g.RomPath),
        Crc32 = g.Crc32,
        SourceArchive = string.IsNullOrEmpty(g.SourceArchive) ? null : ToStoredPath(g.SourceArchive),
        CoverFetchAttempted = g.CoverFetchAttempted,
        CoverSource = g.CoverSource,
        HasCanonicalTitle = g.HasCanonicalTitle,
        DateAdded = g.DateAdded,
        CollectionIds = new List<string>(g.CollectionIds),
        Title = g.Title,
        CoverArtPath = string.IsNullOrEmpty(g.CoverArtPath) ? null : ToStoredPath(g.CoverArtPath),
        LastPlayed = g.LastPlayed,
        PlayCount = g.PlayCount,
        TotalPlaySeconds = g.TotalPlaySeconds,
        ManualPath = string.IsNullOrEmpty(g.ManualPath) ? null : ToStoredPath(g.ManualPath),
        RetroAchievementsGameId = g.RetroAchievementsGameId,
        IsFavorite = g.IsFavorite
    };

    private SaveStateEntry CloneSaveStateForStorage(SaveStateEntry s) => new()
    {
        Id = s.Id,
        GameId = s.GameId,
        GameTitle = s.GameTitle,
        SystemId = s.SystemId,
        Name = s.Name,
        StatePath = ToStoredPath(s.StatePath),
        ThumbnailPath = string.IsNullOrEmpty(s.ThumbnailPath) ? null : ToStoredPath(s.ThumbnailPath),
        CreatedAt = s.CreatedAt
    };

    private ScreenshotEntry CloneScreenshotForStorage(ScreenshotEntry sc) => new()
    {
        Id = sc.Id,
        GameId = sc.GameId,
        GameTitle = sc.GameTitle,
        SystemId = sc.SystemId,
        ImagePath = ToStoredPath(sc.ImagePath),
        CreatedAt = sc.CreatedAt
    };

    private void ResolveLoadedGame(GameEntry g)
    {
        g.RomPath = ResolveStoredPath(g.RomPath);
        if (!string.IsNullOrEmpty(g.CoverArtPath))
            g.CoverArtPath = ResolveStoredPath(g.CoverArtPath);
        if (!string.IsNullOrEmpty(g.SourceArchive))
            g.SourceArchive = ResolveStoredPath(g.SourceArchive);
        if (!string.IsNullOrEmpty(g.ManualPath))
            g.ManualPath = ResolveStoredPath(g.ManualPath);
    }

    private void ResolveLoadedSaveState(SaveStateEntry s)
    {
        s.StatePath = ResolveStoredPath(s.StatePath);
        if (!string.IsNullOrEmpty(s.ThumbnailPath))
            s.ThumbnailPath = ResolveStoredPath(s.ThumbnailPath);
    }

    private void ResolveLoadedScreenshot(ScreenshotEntry sc)
    {
        sc.ImagePath = ResolveStoredPath(sc.ImagePath);
    }

    public void ReloadExternalChanges()
    {
        var disp = Application.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess())
        {
            disp.Invoke(ReloadExternalChanges);
            return;
        }

        SyncBoxArtSettings();
        lock (_saveLock)
        {
            ExecuteWithLibraryMutex(() =>
            {
                if (File.Exists(_settingsFile))
                {
                    try
                    {
                        using var fs = File.OpenRead(_settingsFile);
                        var diskSettings = JsonSerializer.Deserialize(fs, LibraryJsonContext.Default.AppSettings);
                        if (diskSettings != null)
                        {
                            Settings.SystemVideoFilters = diskSettings.SystemVideoFilters ?? new();
                            Settings.VectorStyle = diskSettings.VectorStyle;
                            Settings.ArcadeVectorStyle = diskSettings.ArcadeVectorStyle;
                            Settings.ArcadeVectorResolution = string.IsNullOrWhiteSpace(diskSettings.ArcadeVectorResolution)
                                ? AppSettings.DefaultArcadeVectorResolution
                                : diskSettings.ArcadeVectorResolution;
                            Settings.VectorBeamWidth = diskSettings.VectorBeamWidth;
                            Settings.VectorGlow = diskSettings.VectorGlow;
                            Settings.VectorFlicker = diskSettings.VectorFlicker;
                            Settings.VectorPersistence = diskSettings.VectorPersistence;
                            Settings.GameVectorOverrides = diskSettings.GameVectorOverrides ?? new();
                            Settings.GameVectorResolutionOverrides = diskSettings.GameVectorResolutionOverrides ?? new();
                            Settings.GameTrackballOverrides = diskSettings.GameTrackballOverrides ?? new();
                            Settings.GameTrackballSensitivity = diskSettings.GameTrackballSensitivity ?? new();
                            Settings.GameInvertYOverrides = diskSettings.GameInvertYOverrides ?? new();
                            Settings.GameAnalogGainOverrides = diskSettings.GameAnalogGainOverrides ?? new();
                            Settings.GameAnalogDeadzoneOverrides = diskSettings.GameAnalogDeadzoneOverrides ?? new();
                            Settings.GameAnalogAntiDeadzoneOverrides = diskSettings.GameAnalogAntiDeadzoneOverrides ?? new();
                            Settings.GameAnalogTrimXOverrides = diskSettings.GameAnalogTrimXOverrides ?? new();
                            Settings.GameAnalogTrimYOverrides = diskSettings.GameAnalogTrimYOverrides ?? new();
                            Settings.AnalogZeroOffsetX = diskSettings.AnalogZeroOffsetX;
                            Settings.AnalogZeroOffsetY = diskSettings.AnalogZeroOffsetY;
                            Settings.TrackballMouseClickFire = diskSettings.TrackballMouseClickFire;
                            Settings.GamePsxAnalogOverrides = diskSettings.GamePsxAnalogOverrides ?? new();
                            Settings.GameCoreOverrides = diskSettings.GameCoreOverrides ?? new();
                            Settings.AutoFetchOverlays = diskSettings.AutoFetchOverlays;
                            Settings.GameOverlayOverrides = diskSettings.GameOverlayOverrides ?? new();
                            Settings.GameOverlayOpacityOverrides = diskSettings.GameOverlayOpacityOverrides ?? new();
                            Settings.GameCustomOverlays = diskSettings.GameCustomOverlays ?? new();
                            Settings.VideoFilter = diskSettings.VideoFilter;
                            Settings.Volume = diskSettings.Volume;
                            Settings.MaintainAspectRatio = diskSettings.MaintainAspectRatio;
                            Settings.IntegerScaling = diskSettings.IntegerScaling;
                            Settings.AutoSaveOnExit = diskSettings.AutoSaveOnExit;
                            if (diskSettings.SystemControls != null)
                                Settings.SystemControls = diskSettings.SystemControls;
                        }
                    }
                    catch { }
                }

                if (File.Exists(_libraryFile))
                {
                    try
                    {
                        using var fs = File.OpenRead(_libraryFile);
                        var diskData = JsonSerializer.Deserialize(fs, LibraryJsonContext.Default.LibraryData);
                        if (diskData == null) return;

                        var gameById = Games.ToDictionary(g => g.Id, StringComparer.Ordinal);
                        foreach (var dg in diskData.Games)
                        {
                            if (gameById.TryGetValue(dg.Id, out var mg))
                            {
                                if (dg.PlayCount > mg.PlayCount) mg.PlayCount = dg.PlayCount;
                                if (dg.LastPlayed.HasValue && (!mg.LastPlayed.HasValue || dg.LastPlayed > mg.LastPlayed))
                                    mg.LastPlayed = dg.LastPlayed;
                            }
                        }

                        var existingStates = SaveStates.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
                        foreach (var ds in diskData.SaveStates.Reverse<SaveStateEntry>())
                        {
                            if (existingStates.Contains(ds.Id) || _deletedSaveStateIds.Contains(ds.Id))
                                continue;
                            ResolveLoadedSaveState(ds);
                            SaveStates.Insert(0, ds);
                            existingStates.Add(ds.Id);
                        }

                        var existingShots = Screenshots.Select(sc => sc.Id).ToHashSet(StringComparer.Ordinal);
                        foreach (var dsc in diskData.Screenshots.Reverse<ScreenshotEntry>())
                        {
                            if (existingShots.Contains(dsc.Id) || _deletedScreenshotIds.Contains(dsc.Id))
                                continue;
                            ResolveLoadedScreenshot(dsc);
                            Screenshots.Insert(0, dsc);
                            existingShots.Add(dsc.Id);
                        }
                    }
                    catch { }
                }
            });
        }
    }

    public void Save()
    {
        var disp = Application.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess())
        {
            disp.Invoke(Save);
            return;
        }

        SyncBoxArtSettings();
        lock (_saveLock)
        {
            _saveDebounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            ExecuteWithLibraryMutex(() =>
            {
                if (IsPlayerSubprocess)
                    SaveFromSubprocessLocked();
                else
                    SaveFromPrimaryLocked();
            });
        }
    }

    private void SaveFromPrimaryLocked()
    {
        var diskStates = new List<SaveStateEntry>();
        var diskShots = new List<ScreenshotEntry>();
        var diskGamesById = new Dictionary<string, GameEntry>(StringComparer.Ordinal);

        if (File.Exists(_libraryFile))
        {
            try
            {
                using var fs = File.OpenRead(_libraryFile);
                var disk = JsonSerializer.Deserialize(fs, LibraryJsonContext.Default.LibraryData);
                if (disk != null)
                {
                    foreach (var dg in disk.Games) diskGamesById[dg.Id] = dg;
                    diskStates = disk.SaveStates;
                    diskShots = disk.Screenshots;
                }
            }
            catch { }
        }

        var memStateIds = SaveStates.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var extraStates = new List<SaveStateEntry>();
        foreach (var ds in diskStates)
        {
            if (!memStateIds.Contains(ds.Id) && !_deletedSaveStateIds.Contains(ds.Id))
            {
                extraStates.Add(ds);
                var memCopy = new SaveStateEntry
                {
                    Id = ds.Id,
                    GameId = ds.GameId,
                    GameTitle = ds.GameTitle,
                    SystemId = ds.SystemId,
                    Name = ds.Name,
                    StatePath = ResolveStoredPath(ds.StatePath),
                    ThumbnailPath = string.IsNullOrEmpty(ds.ThumbnailPath) ? null : ResolveStoredPath(ds.ThumbnailPath),
                    CreatedAt = ds.CreatedAt
                };
                SaveStates.Insert(0, memCopy);
                memStateIds.Add(ds.Id);
            }
        }

        var memShotIds = Screenshots.Select(sc => sc.Id).ToHashSet(StringComparer.Ordinal);
        var extraShots = new List<ScreenshotEntry>();
        foreach (var dsc in diskShots)
        {
            if (!memShotIds.Contains(dsc.Id) && !_deletedScreenshotIds.Contains(dsc.Id))
            {
                extraShots.Add(dsc);
                var memCopy = new ScreenshotEntry
                {
                    Id = dsc.Id,
                    GameId = dsc.GameId,
                    GameTitle = dsc.GameTitle,
                    SystemId = dsc.SystemId,
                    ImagePath = ResolveStoredPath(dsc.ImagePath),
                    CreatedAt = dsc.CreatedAt
                };
                Screenshots.Insert(0, memCopy);
                memShotIds.Add(dsc.Id);
            }
        }

        foreach (var g in Games)
        {
            if (diskGamesById.TryGetValue(g.Id, out var dg))
            {
                if (dg.PlayCount > g.PlayCount) g.PlayCount = dg.PlayCount;
                if (dg.TotalPlaySeconds > g.TotalPlaySeconds) g.TotalPlaySeconds = dg.TotalPlaySeconds;
                if (dg.LastPlayed.HasValue && (!g.LastPlayed.HasValue || dg.LastPlayed > g.LastPlayed))
                    g.LastPlayed = dg.LastPlayed;
            }
        }

        var data = new LibraryData
        {
            Games = Games.Select(CloneGameForStorage).ToList(),
            SaveStates = SaveStates.Select(CloneSaveStateForStorage).ToList(),
            Screenshots = Screenshots.Select(CloneScreenshotForStorage).ToList(),
            Collections = Collections.ToList()
        };

        var origRomFolders = Settings.RomFolders;
        var origRemoved = Settings.RemovedRomPaths;
        try
        {
            Settings.RomFolders = origRomFolders.Select(ToStoredPath).ToList();
            Settings.RemovedRomPaths = origRemoved.Select(ToStoredPath).ToList();
            WriteTextAtomic(_libraryFile, JsonSerializer.Serialize(data, LibraryJsonContext.Default.LibraryData));
            WriteTextAtomic(_settingsFile, JsonSerializer.Serialize(Settings, LibraryJsonContext.Default.AppSettings));
        }
        finally
        {
            Settings.RomFolders = origRomFolders;
            Settings.RemovedRomPaths = origRemoved;
        }
    }

    private void SaveFromSubprocessLocked()
    {
        LibraryData? diskData = null;
        if (File.Exists(_libraryFile))
        {
            try { using var fs = File.OpenRead(_libraryFile); diskData = JsonSerializer.Deserialize(fs, LibraryJsonContext.Default.LibraryData); }
            catch { }
        }
        diskData ??= new LibraryData();

        var memGames = Games.ToDictionary(g => g.Id, StringComparer.Ordinal);
        foreach (var dg in diskData.Games)
        {
            if (_playedGameIds.Contains(dg.Id) && memGames.TryGetValue(dg.Id, out var mg))
            {
                dg.PlayCount = Math.Max(dg.PlayCount, mg.PlayCount);
                dg.TotalPlaySeconds = Math.Max(dg.TotalPlaySeconds, mg.TotalPlaySeconds);
                if (mg.LastPlayed.HasValue && (!dg.LastPlayed.HasValue || mg.LastPlayed > dg.LastPlayed))
                    dg.LastPlayed = mg.LastPlayed;
            }
        }

        var diskStateIds = diskData.SaveStates.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var memStatesById = SaveStates.ToDictionary(s => s.Id, StringComparer.Ordinal);
        foreach (var createdId in _createdSaveStateIds)
        {
            if (!diskStateIds.Contains(createdId) && memStatesById.TryGetValue(createdId, out var s))
            {
                diskData.SaveStates.Insert(0, CloneSaveStateForStorage(s));
                diskStateIds.Add(createdId);
            }
        }

        var diskShotIds = diskData.Screenshots.Select(sc => sc.Id).ToHashSet(StringComparer.Ordinal);
        var memShotsById = Screenshots.ToDictionary(sc => sc.Id, StringComparer.Ordinal);
        foreach (var createdId in _createdScreenshotIds)
        {
            if (!diskShotIds.Contains(createdId) && memShotsById.TryGetValue(createdId, out var sc))
            {
                diskData.Screenshots.Insert(0, CloneScreenshotForStorage(sc));
                diskShotIds.Add(createdId);
            }
        }

        AppSettings? diskSettings = null;
        if (File.Exists(_settingsFile))
        {
            try { using var fs = File.OpenRead(_settingsFile); diskSettings = JsonSerializer.Deserialize(fs, LibraryJsonContext.Default.AppSettings); }
            catch { }
        }
        diskSettings ??= new AppSettings();
        diskSettings.SystemVideoFilters ??= new();
        foreach (var kv in Settings.SystemVideoFilters)
            diskSettings.SystemVideoFilters[kv.Key] = kv.Value;
        diskSettings.VectorStyle = Settings.VectorStyle;
        diskSettings.ArcadeVectorStyle = Settings.ArcadeVectorStyle;
        diskSettings.ArcadeVectorResolution = Settings.ArcadeVectorResolution;
        diskSettings.VectorBeamWidth = Settings.VectorBeamWidth;
        diskSettings.VectorGlow = Settings.VectorGlow;
        diskSettings.VectorFlicker = Settings.VectorFlicker;
        diskSettings.VectorPersistence = Settings.VectorPersistence;
        diskSettings.RfTuning = Settings.RfTuning;
        diskSettings.RfNoise = Settings.RfNoise;
        diskSettings.RfChromaGhost = Settings.RfChromaGhost;
        diskSettings.InterlaceFlicker = Settings.InterlaceFlicker;
        diskSettings.BezelReflectionIntensity = Settings.BezelReflectionIntensity;
        diskSettings.BezelReflectionSoftness = Settings.BezelReflectionSoftness;
        diskSettings.BezelReflectionSpread = Settings.BezelReflectionSpread;
        diskSettings.BezelReflectionQuality = Settings.BezelReflectionQuality;
        diskSettings.CrtBloom = Settings.CrtBloom;
        diskSettings.CrtBloomSpread = Settings.CrtBloomSpread;
        diskSettings.CrtGlassGlare = Settings.CrtGlassGlare;
        diskSettings.LedVisorGlow = Settings.LedVisorGlow;
        diskSettings.LedVisorSpread = Settings.LedVisorSpread;
        diskSettings.GameCrtEffectOverrides = new Dictionary<string, CrtGameEffectOverride>(Settings.GameCrtEffectOverrides ?? new());
        diskSettings.GameVectorOverrides ??= new();
        foreach (var kv in Settings.GameVectorOverrides)
            diskSettings.GameVectorOverrides[kv.Key] = kv.Value;
        diskSettings.GameVectorResolutionOverrides = new Dictionary<string, string>(Settings.GameVectorResolutionOverrides);
        diskSettings.GameTrackballOverrides ??= new();
        foreach (var kv in Settings.GameTrackballOverrides)
            diskSettings.GameTrackballOverrides[kv.Key] = kv.Value;
        diskSettings.GameTrackballSensitivity ??= new();
        foreach (var kv in Settings.GameTrackballSensitivity)
            diskSettings.GameTrackballSensitivity[kv.Key] = kv.Value;
        diskSettings.GameInvertYOverrides ??= new();
        foreach (var kv in Settings.GameInvertYOverrides)
            diskSettings.GameInvertYOverrides[kv.Key] = kv.Value;
        diskSettings.GameAnalogGainOverrides ??= new();
        foreach (var kv in Settings.GameAnalogGainOverrides)
            diskSettings.GameAnalogGainOverrides[kv.Key] = kv.Value;
        diskSettings.GameAnalogDeadzoneOverrides ??= new();
        foreach (var kv in Settings.GameAnalogDeadzoneOverrides)
            diskSettings.GameAnalogDeadzoneOverrides[kv.Key] = kv.Value;
        diskSettings.GameAnalogAntiDeadzoneOverrides ??= new();
        foreach (var kv in Settings.GameAnalogAntiDeadzoneOverrides)
            diskSettings.GameAnalogAntiDeadzoneOverrides[kv.Key] = kv.Value;
        diskSettings.GameAnalogTrimXOverrides ??= new();
        foreach (var kv in Settings.GameAnalogTrimXOverrides)
            diskSettings.GameAnalogTrimXOverrides[kv.Key] = kv.Value;
        diskSettings.GameAnalogTrimYOverrides ??= new();
        foreach (var kv in Settings.GameAnalogTrimYOverrides)
            diskSettings.GameAnalogTrimYOverrides[kv.Key] = kv.Value;
        diskSettings.AnalogZeroOffsetX = Settings.AnalogZeroOffsetX;
        diskSettings.AnalogZeroOffsetY = Settings.AnalogZeroOffsetY;
        diskSettings.TrackballMouseClickFire = Settings.TrackballMouseClickFire;
        diskSettings.GamePsxAnalogOverrides ??= new();
        foreach (var kv in Settings.GamePsxAnalogOverrides)
            diskSettings.GamePsxAnalogOverrides[kv.Key] = kv.Value;
        diskSettings.GameCoreOverrides = new Dictionary<string, string>(Settings.GameCoreOverrides);
        diskSettings.AutoFetchOverlays = Settings.AutoFetchOverlays;
        diskSettings.GameOverlayOverrides = new Dictionary<string, bool>(Settings.GameOverlayOverrides);
        diskSettings.GameOverlayOpacityOverrides = new Dictionary<string, double>(Settings.GameOverlayOpacityOverrides);
        diskSettings.GameCustomOverlays = new Dictionary<string, string>(Settings.GameCustomOverlays);
        diskSettings.Volume = Settings.Volume;
        diskSettings.MaintainAspectRatio = Settings.MaintainAspectRatio;
        diskSettings.IntegerScaling = Settings.IntegerScaling;
        diskSettings.AutoSaveOnExit = Settings.AutoSaveOnExit;

        WriteTextAtomic(_libraryFile, JsonSerializer.Serialize(diskData, LibraryJsonContext.Default.LibraryData));
        WriteTextAtomic(_settingsFile, JsonSerializer.Serialize(diskSettings, LibraryJsonContext.Default.AppSettings));
    }

    public void ScheduleSave()
    {
        SyncBoxArtSettings();
        lock (_saveLock)
        {
            _saveDebounceTimer ??= new Timer(_ =>
            {
                try { Save(); } catch { }
            }, null, Timeout.Infinite, Timeout.Infinite);
            _saveDebounceTimer.Change(1200, Timeout.Infinite);
        }
    }

    public string GetSramPath(GameEntry game) =>
        Path.Combine(BatterySavesDir, game.SystemId, $"{game.Id}.srm");

    private readonly System.Threading.SemaphoreSlim _artGate = new(4);

    private static readonly HashSet<string> ArcadeBiosOnlyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "neogeo", "qsound", "pgm", "skns", "cpzn1", "cpzn2", "ym2608",
        "namco51", "namco52", "namco54", "midssio", "decocass", "isgsm",
        "taitogn", "sys573", "naomi", "awbios", "chihiro", "hikaru",
        "acpsx", "galgbios", "coh1000a", "bubsys", "cchip", "crysbios",
        "konamigx", "konamigv", "megatech", "nss", "playch10", "stvbios",
        "taitofx1", "tps", "zn1", "zn2"
    };

    private static bool IsArcadeBiosArchive(string filePath) =>
        ArcadeBiosOnlyNames.Contains(Path.GetFileNameWithoutExtension(filePath));

    private static bool IsLikelyArcadeArchive(string archivePath)
    {
        if (IsArcadeBiosArchive(archivePath)) return false;
        try
        {
            int romParts = 0;
            string ext = Path.GetExtension(archivePath).ToLowerInvariant();
            if (ext == ".zip")
            {
                using var zip = ZipFile.OpenRead(archivePath);
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name) || IsJunkFile(entry.FullName)) continue;
                    string entryExt = Path.GetExtension(entry.Name).ToLowerInvariant();
                    if (ConsoleSystem.DetectExt(entryExt, archivePath) != null) return false;
                    if (entryExt is not (".txt" or ".nfo" or ".diz" or ".md" or ".jpg" or ".png" or ".url"))
                        romParts++;
                }
            }
            else if (ext == ".7z")
            {
                using var arc = SharpCompress.Archives.ArchiveFactory.OpenArchive(archivePath);
                foreach (var entry in arc.Entries)
                {
                    if (entry.IsDirectory || entry.Key == null || IsJunkFile(entry.Key)) continue;
                    string entryExt = Path.GetExtension(entry.Key).ToLowerInvariant();
                    if (ConsoleSystem.DetectExt(entryExt, archivePath) != null) return false;
                    if (entryExt is not (".txt" or ".nfo" or ".diz" or ".md" or ".jpg" or ".png" or ".url"))
                        romParts++;
                }
            }
            return romParts >= 2;
        }
        catch
        {
            return false;
        }
    }

    public async Task<List<GameEntry>> ImportFilesAsync(
        IEnumerable<string> paths,
        string? forcedSystemId = null,
        bool respectRemoved = false,
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        var imported = new List<GameEntry>();
        var knownPaths = new HashSet<string>(Games.Select(g => g.RomPath), StringComparer.OrdinalIgnoreCase);
        var knownArchives = new HashSet<string>(
            Games.Where(g => g.SourceArchive != null).Select(g => g.SourceArchive!), StringComparer.OrdinalIgnoreCase);
        var removed = new HashSet<string>(Settings.RemovedRomPaths, StringComparer.OrdinalIgnoreCase);
        var forced = forcedSystemId != null ? ConsoleSystem.GetById(forcedSystemId) : null;

        var candidates = new List<string>();
        foreach (var p in paths)
        {
            if (ct.IsCancellationRequested) break;
            progress?.Report(new ScanProgress("Ricerca file ROM...", 0, 0, 0, Path.GetFileName(p) ?? p, IsIndeterminate: true));
            if (Directory.Exists(p)) candidates.AddRange(EnumerateFilesSafe(p, ct));
            else candidates.Add(p);
        }

        int total = candidates.Count;
        long lastReportMs = 0;

        // Collect disc paths already referenced by .m3u playlists so individual discs are not duplicated
        var m3uReferencedDiscs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cand in candidates)
        {
            if (string.Equals(Path.GetExtension(cand), ".m3u", StringComparison.OrdinalIgnoreCase) && File.Exists(cand))
            {
                string? m3uDir = Path.GetDirectoryName(cand);
                if (m3uDir == null) continue;
                try
                {
                    foreach (var line in File.ReadAllLines(cand))
                    {
                        var trimmed = line.Trim();
                        if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#')) continue;
                        string resolved = Path.GetFullPath(Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(m3uDir, trimmed));
                        m3uReferencedDiscs.Add(resolved);
                    }
                }
                catch { }
            }
        }

        for (int i = 0; i < total; i++)
        {
            if (ct.IsCancellationRequested) break;
            string rawPath = candidates[i];
            int prevAdded = imported.Count;

            if (File.Exists(rawPath) && !IsJunkFile(rawPath))
            {
                // Explicitly imported files are no longer "removed"
                if (!respectRemoved) Settings.RemovedRomPaths.RemoveAll(r => string.Equals(r, rawPath, StringComparison.OrdinalIgnoreCase));

                string ext = Path.GetExtension(rawPath).ToLowerInvariant();
                var toAdd = new List<(string path, ConsoleSystem sys, string? archive)>();

                ConsoleSystem? system = forced ?? ConsoleSystem.Detect(rawPath);
                bool isArchive = ext == ".zip" || ext == ".7z";

                if (isArchive && system != null && system.KeepArchive)
                {
                    if (!(respectRemoved && system.Id == "arcade" && IsArcadeBiosArchive(rawPath)))
                        toAdd.Add((rawPath, system, null));          // arcade romset: the zip/7z IS the rom
                }
                else if (isArchive)
                {
                    if (!knownArchives.Contains(rawPath) && !knownPaths.Contains(rawPath))
                    {
                        try
                        {
                            var extracted = ExtractArchive(rawPath, forced);
                            if (extracted.Count > 0)
                            {
                                foreach (var r in extracted) toAdd.Add((r.path, r.sys, rawPath));
                            }
                            else if (forced == null && IsLikelyArcadeArchive(rawPath))
                            {
                                var arcadeSys = ConsoleSystem.GetById("arcade");
                                if (arcadeSys != null) toAdd.Add((rawPath, arcadeSys, null));
                            }
                        }
                        catch { }
                    }
                }
                else if (system != null && (forced != null || system.Extensions.Contains(ext)))
                {
                    // Avoid duplicate library entry when a .img accompanies a .ccd or .cue disc sheet in the same folder
                    bool skipDisc = forced == null && m3uReferencedDiscs.Contains(NormalizePathKey(rawPath));
                    if (!skipDisc && forced == null && ext == ".img" &&
                        system.Id is "psx" or "saturn" or "pcfx" or "pcecd" or "segacd")
                    {
                        string stem = Path.Combine(Path.GetDirectoryName(rawPath) ?? "", Path.GetFileNameWithoutExtension(rawPath));
                        if (File.Exists(stem + ".ccd") || File.Exists(stem + ".cue"))
                            skipDisc = true;
                    }
                    if (!skipDisc)
                        toAdd.Add((rawPath, system, null));
                }

                foreach (var (candidateRomPath, sys, archive) in toAdd)
                {
                    if (knownPaths.Contains(candidateRomPath)) continue;
                    if (respectRemoved && removed.Contains(candidateRomPath)) continue;

                    string crc = ComputeQuickCrc32(candidateRomPath);
                    string candidateName = Path.GetFileName(candidateRomPath);

                    // Prevent duplicate copies when re-scanning external folders with CopyRomsToLibrary enabled
                    if (Settings.CopyRomsToLibrary && !IsPathInsideRomsDir(candidateRomPath))
                    {
                        bool alreadyManaged = Games.Any(g =>
                            string.Equals(g.SystemId, sys.Id, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(Path.GetFileName(g.RomPath), candidateName, StringComparison.OrdinalIgnoreCase) &&
                            (string.IsNullOrEmpty(crc) || string.Equals(g.Crc32, crc, StringComparison.OrdinalIgnoreCase)));
                        if (alreadyManaged)
                            continue;
                    }

                    string finalRomPath = candidateRomPath;
                    string? finalArchive = archive;
                    if (Settings.CopyRomsToLibrary && !IsPathInsideRomsDir(candidateRomPath))
                    {
                        try
                        {
                            finalRomPath = CopyRomIntoManagedLibrary(candidateRomPath, sys, out _);
                            finalArchive = null;
                        }
                        catch
                        {
                            finalRomPath = candidateRomPath;
                        }
                    }

                    if (knownPaths.Contains(finalRomPath)) continue;
                    if (respectRemoved && removed.Contains(finalRomPath)) continue;
                    knownPaths.Add(finalRomPath);

                    var entry = new GameEntry
                    {
                        SystemId = sys.Id,
                        RomPath = finalRomPath,
                        SourceArchive = finalArchive,
                        Title = CleanRomTitle(Path.GetFileNameWithoutExtension(finalRomPath)),
                        Crc32 = crc,
                        DateAdded = DateTime.Now
                    };

                    if (!Settings.EnabledSystems.Contains(sys.Id))
                        Settings.EnabledSystems.Add(sys.Id);

                    var disp = Application.Current?.Dispatcher;
                    if (disp != null && !disp.CheckAccess()) disp.Invoke(() => Games.Add(entry));
                    else Games.Add(entry);
                    imported.Add(entry);

                    if (Settings.AutoFetchBoxArt && Application.Current != null)
                        _ = FetchArtLaterAsync(entry);
                }
            }

            if (progress != null)
            {
                long nowMs = Environment.TickCount64;
                if (i == 0 || i + 1 == total || imported.Count != prevAdded || nowMs - lastReportMs >= 40)
                {
                    lastReportMs = nowMs;
                    progress.Report(new ScanProgress("Scansione ROM", i + 1, total, imported.Count, Path.GetFileName(rawPath)));
                }
            }
        }

        if (imported.Count > 0 || !respectRemoved)
            Save();

        if (imported.Count > 0)
            await DetectAndGroupMultiDiscAsync(ct);

        return imported;
    }

    private async Task FetchArtLaterAsync(GameEntry entry)
    {
        await _artGate.WaitAsync();
        try
        {
            if (!entry.HasCanonicalTitle)
            {
                var resolvedTitle = await BoxArt.ResolveCanonicalTitleAsync(entry);
                if (!string.IsNullOrWhiteSpace(resolvedTitle))
                {
                    Application.Current?.Dispatcher.Invoke(() =>
                    {
                        entry.Title = resolvedTitle;
                        entry.HasCanonicalTitle = true;
                        GameMetadataUpdated?.Invoke(entry);
                    });
                }
            }

            var res = await BoxArt.FetchBoxArtAsync(entry);
            Application.Current?.Dispatcher.Invoke(() =>
            {
                entry.CoverFetchAttempted = true;
                if (!entry.HasCanonicalTitle && !string.IsNullOrWhiteSpace(res.ResolvedTitle))
                {
                    entry.Title = res.ResolvedTitle;
                    entry.HasCanonicalTitle = true;
                    GameMetadataUpdated?.Invoke(entry);
                }
                if (res.LocalPath != null)
                {
                    entry.CoverArtPath = res.LocalPath;
                    entry.CoverSource = res.SourceName;
                    GameArtUpdated?.Invoke(entry);
                }
            });
            ScheduleSave();
        }
        catch { }
        finally { _artGate.Release(); }
    }

    /// <summary>
    /// Resolves clean official titles for games whose Title hasn't been resolved yet.
    /// </summary>
    public async Task<int> ResolveMissingTitlesAsync(
        IProgress<(int done, int total)>? progress = null,
        CancellationToken ct = default)
    {
        var targets = Games.Where(g => !g.HasCanonicalTitle).ToList();
        if (targets.Count == 0) return 0;

        var systems = targets
            .Select(g => ConsoleSystem.GetById(g.SystemId))
            .Where(s => s != null)
            .Cast<ConsoleSystem>()
            .ToList();

        await BoxArt.OpenVgdb.EnsureInitializedAsync(ct);
        await Task.WhenAll(systems.DistinctBy(s => s.Id).Select(s => BoxArt.RomIdentifier.EnsureDatLoadedAsync(s, ct)));

        int total = targets.Count;
        int done = 0;
        int updated = 0;
        using var gate = new SemaphoreSlim(8);

        var tasks = targets.Select(async game =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var resolved = await BoxArt.ResolveCanonicalTitleAsync(game, ct);
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    if (!string.IsNullOrWhiteSpace(resolved) && !string.Equals(game.Title, resolved, StringComparison.Ordinal))
                    {
                        game.Title = resolved;
                        Interlocked.Increment(ref updated);
                    }
                    game.HasCanonicalTitle = true;
                    GameMetadataUpdated?.Invoke(game);
                });
            }
            catch { }
            finally
            {
                int cur = Interlocked.Increment(ref done);
                progress?.Report((cur, total));
                if (cur % 25 == 0) ScheduleSave();
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);
        Save();
        return updated;
    }

    /// <summary>
    /// Downloads covers for all games missing artwork (either unattempted or all missing on retry).
    /// Pre-warms OpenVGDB, No-Intro DATs, and GitHub tree caches once per console.
    /// </summary>
    public async Task<(int found, int total)> FetchMissingBoxArtAsync(
        bool retryPreviouslyAttempted,
        IProgress<(int done, int total, int found)>? progress = null,
        CancellationToken ct = default)
    {
        var targets = Games
            .Where(g => !g.HasCoverArt && (retryPreviouslyAttempted || !g.CoverFetchAttempted))
            .ToList();

        if (targets.Count == 0)
            return (0, 0);

        var systems = targets
            .Select(g => ConsoleSystem.GetById(g.SystemId))
            .Where(s => s != null)
            .Cast<ConsoleSystem>()
            .ToList();

        await BoxArt.WarmUpCachesForSystemsAsync(systems, ct);

        int total = targets.Count;
        int done = 0;
        int found = 0;
        using var gate = new SemaphoreSlim(6);

        var tasks = targets.Select(async game =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var res = await BoxArt.FetchBoxArtAsync(game, forceRefresh: retryPreviouslyAttempted, ct);
                bool hasArt = res.LocalPath != null;

                Application.Current?.Dispatcher.Invoke(() =>
                {
                    game.CoverFetchAttempted = true;
                    if (!game.HasCanonicalTitle && !string.IsNullOrWhiteSpace(res.ResolvedTitle))
                    {
                        game.Title = res.ResolvedTitle;
                        game.HasCanonicalTitle = true;
                        GameMetadataUpdated?.Invoke(game);
                    }
                    if (hasArt)
                    {
                        game.CoverArtPath = res.LocalPath;
                        game.CoverSource = res.SourceName;
                        GameArtUpdated?.Invoke(game);
                    }
                });

                if (hasArt) Interlocked.Increment(ref found);
                int curDone = Interlocked.Increment(ref done);
                progress?.Report((curDone, total, Volatile.Read(ref found)));
                if (curDone % 15 == 0) ScheduleSave();
            }
            catch
            {
                int curDone = Interlocked.Increment(ref done);
                progress?.Report((curDone, total, Volatile.Read(ref found)));
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);
        Save();
        return (found, total);
    }

    private List<(string path, ConsoleSystem sys)> ExtractArchive(string archivePath, ConsoleSystem? forced)
    {
        var result = new List<(string, ConsoleSystem)>();
        string baseName = Path.GetFileNameWithoutExtension(archivePath);
        string ext = Path.GetExtension(archivePath).ToLowerInvariant();
        var psx = ConsoleSystem.GetById("psx");

        static int ReadUpTo(Stream s, byte[] buf)
        {
            int total = 0;
            while (total < buf.Length)
            {
                int n = s.Read(buf, total, buf.Length - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        void ProcessEntry(string entryName, Func<Stream> openStream, bool hasDiscSheet)
        {
            if (IsJunkFile(entryName)) return;
            string e = Path.GetExtension(entryName).ToLowerInvariant();
            string fileName = Path.GetFileName(entryName);

            bool isDiscCompanion = hasDiscSheet && e is ".bin" or ".img" or ".sub";
            ConsoleSystem? s = isDiscCompanion
                ? (forced ?? psx)
                : (forced ?? ConsoleSystem.DetectExt(e, archivePath));

            if (e == ".iso" && s == null)
            {
                using var src = openStream();
                byte[] header = new byte[48 * 1024];
                int headerLen = ReadUpTo(src, header);
                s = ConsoleSystem.DetectIsoBytes(header.AsSpan(0, headerLen));
                if (s == null || !s.Extensions.Contains(e)) return;

                string dest = BuildExtractPath(s, baseName, fileName, hasDiscSheet);
                if (!File.Exists(dest))
                {
                    using var dst = File.Create(dest);
                    dst.Write(header, 0, headerLen);
                    src.CopyTo(dst);
                }
                result.Add((dest, s));
                return;
            }

            if (s == null || (!isDiscCompanion && !s.Extensions.Contains(e))) return;

            string outPath = BuildExtractPath(s, baseName, fileName, hasDiscSheet);
            if (!File.Exists(outPath))
            {
                using var src = openStream();
                using var dst = File.Create(outPath);
                src.CopyTo(dst);
            }

            // Keep companion track files extracted on disk alongside .cue/.ccd, but register only the sheet
            if (!isDiscCompanion)
                result.Add((outPath, s));
        }

        string BuildExtractPath(ConsoleSystem s, string arcBase, string fileName, bool keepSubdir)
        {
            string sysRoot = Path.Combine(RomsDir, SanitizeFileName(s.Name));
            string dir = keepSubdir ? Path.Combine(sysRoot, arcBase) : sysRoot;
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, fileName);
        }

        if (ext == ".zip")
        {
            using var zip = ZipFile.OpenRead(archivePath);
            bool hasDiscSheet = zip.Entries.Any(en =>
                !string.IsNullOrEmpty(en.Name) && !IsJunkFile(en.FullName) &&
                Path.GetExtension(en.Name).ToLowerInvariant() is ".cue" or ".ccd");
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                ProcessEntry(entry.FullName, () => entry.Open(), hasDiscSheet);
            }
        }
        else
        {
            using var arc = SharpCompress.Archives.ArchiveFactory.OpenArchive(archivePath);
            var entries = arc.Entries.Where(en => !en.IsDirectory && en.Key != null).ToList();
            bool hasDiscSheet = entries.Any(en =>
                !IsJunkFile(en.Key!) &&
                Path.GetExtension(en.Key!).ToLowerInvariant() is ".cue" or ".ccd");
            foreach (var entry in entries)
            {
                ProcessEntry(entry.Key!, () => entry.OpenEntryStream(), hasDiscSheet);
            }
        }
        return result;
    }

    /// <summary>macOS resource-fork files (._name), .DS_Store and __MACOSX contents are not ROMs.</summary>
    private static bool IsJunkFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("._") || name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
            || path.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Recursively lists files, skipping folders that can't be read.</summary>
    private static List<string> EnumerateFilesSafe(string folder, CancellationToken ct = default)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System
        };
        var result = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*", opts))
            {
                if (ct.IsCancellationRequested) break;
                if (IsJunkFile(f)) continue;
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ConsoleSystem.Detect(f) != null || ext is ".zip" or ".7z")
                    result.Add(f);
            }
        }
        catch { }
        return result;
    }

    /// <summary>Scans all configured ROM folders (and the default library folder) including subfolders.
    /// Returns the number of newly added games.</summary>
    public async Task<int> ScanFoldersAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var folders = Settings.RomFolders
            .Append(RomsDir)
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (folders.Count == 0) return 0;

        int before = Games.Count;
        await ImportFilesAsync(folders, null, respectRemoved: true, progress, ct);
        return Games.Count - before;
    }

    /// <summary>
    /// Reconciles the library database with the files really present on disk:
    ///  • removes entries whose ROM file (and source archive, if any) no longer exists;
    ///  • removes macOS junk entries (._*, .DS_Store, __MACOSX) and duplicate entries pointing to the same file;
    ///  • drops stale "removed ROM" exclusions for files that no longer exist.
    /// Entries on an unavailable volume (unplugged USB / offline network share) are kept unless
    /// <paramref name="includeOfflineVolumes"/> is true. Save states and screenshots are never deleted.
    /// </summary>
    public async Task<LibraryCleanupResult> CleanupLibraryAsync(bool includeOfflineVolumes = false, CancellationToken ct = default)
    {
        var disp = Application.Current?.Dispatcher;
        List<GameEntry> snapshot = disp != null && !disp.CheckAccess()
            ? disp.Invoke(() => Games.ToList())
            : Games.ToList();
        List<string> removedSnapshot = disp != null && !disp.CheckAccess()
            ? disp.Invoke(() => Settings.RemovedRomPaths.ToList())
            : Settings.RemovedRomPaths.ToList();

        var (toRemove, dupRemap, missing, junk, dups, offline, staleExclusions) = await Task.Run(() =>
        {
            var volumeCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            bool VolumeOnline(string path)
            {
                try
                {
                    string? root = Path.GetPathRoot(Path.GetFullPath(path));
                    if (string.IsNullOrEmpty(root)) return true;
                    if (!volumeCache.TryGetValue(root, out bool online))
                    {
                        online = Directory.Exists(root);
                        volumeCache[root] = online;
                    }
                    return online;
                }
                catch { return true; }
            }

            var remove = new HashSet<GameEntry>();
            var remap = new Dictionary<string, string>(StringComparer.Ordinal);
            int nMissing = 0, nJunk = 0, nDup = 0, nOffline = 0;

            foreach (var g in snapshot)
            {
                if (ct.IsCancellationRequested) break;
                if (string.IsNullOrWhiteSpace(g.RomPath) || IsJunkFile(g.RomPath))
                {
                    remove.Add(g); nJunk++;
                    continue;
                }

                bool present = File.Exists(g.RomPath)
                    || (!string.IsNullOrEmpty(g.SourceArchive) && File.Exists(g.SourceArchive));
                if (present) continue;

                if (!includeOfflineVolumes && !VolumeOnline(g.RomPath))
                {
                    nOffline++;
                    continue;
                }
                remove.Add(g); nMissing++;
            }

            // Duplicate entries pointing to the same physical file: keep the richest one
            foreach (var grp in snapshot.Where(g => !remove.Contains(g))
                         .GroupBy(g => NormalizePathKey(g.RomPath), StringComparer.OrdinalIgnoreCase)
                         .Where(x => x.Count() > 1))
            {
                var keep = grp
                    .OrderByDescending(g => g.HasCoverArt)
                    .ThenByDescending(g => g.HasCanonicalTitle)
                    .ThenByDescending(g => g.PlayCount)
                    .ThenBy(g => g.DateAdded)
                    .First();
                foreach (var d in grp.Where(g => !ReferenceEquals(g, keep)))
                {
                    remove.Add(d);
                    remap[d.Id] = keep.Id;
                    if (d.PlayCount > keep.PlayCount) keep.PlayCount = d.PlayCount;
                    if (d.LastPlayed.HasValue && (!keep.LastPlayed.HasValue || d.LastPlayed > keep.LastPlayed))
                        keep.LastPlayed = d.LastPlayed;
                    foreach (var cid in d.CollectionIds)
                        if (!keep.CollectionIds.Contains(cid)) keep.CollectionIds.Add(cid);
                    nDup++;
                }
            }

            var stale = removedSnapshot
                .Where(r => !File.Exists(r) && (includeOfflineVolumes || VolumeOnline(r)))
                .ToList();

            return (remove, remap, nMissing, nJunk, nDup, nOffline, stale);
        }, ct);

        var result = new LibraryCleanupResult(missing, junk, dups, offline, staleExclusions.Count,
            toRemove.Select(g => g.Title).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase).ToList());

        if (ct.IsCancellationRequested || (toRemove.Count == 0 && staleExclusions.Count == 0))
            return result;

        void Apply()
        {
            foreach (var g in toRemove) Games.Remove(g);
            foreach (var s in SaveStates)
                if (dupRemap.TryGetValue(s.GameId, out var newId)) s.GameId = newId;
            foreach (var sc in Screenshots)
                if (dupRemap.TryGetValue(sc.GameId, out var newId)) sc.GameId = newId;
            var staleSet = new HashSet<string>(staleExclusions, StringComparer.OrdinalIgnoreCase);
            Settings.RemovedRomPaths.RemoveAll(r => staleSet.Contains(r));
            Save();
        }

        if (disp != null && !disp.CheckAccess()) disp.Invoke(Apply);
        else Apply();

        return result;
    }

    private static string NormalizePathKey(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch { return path; }
    }

    public (string id, string statePath) PrepareSaveStatePaths(GameEntry game)
    {
        string id = Guid.NewGuid().ToString("N");
        string dir = Path.Combine(SaveStatesDir, game.SystemId, game.Id);
        Directory.CreateDirectory(dir);
        return (id, Path.Combine(dir, $"{id}.state"));
    }

    public SaveStateEntry CommitSaveStateRecord(
        GameEntry game,
        string id,
        string statePath,
        string name,
        (byte[] bgra, int width, int height)? frame)
    {
        string dir = Path.GetDirectoryName(statePath)!;
        string? thumbPath = null;

        if (frame.HasValue)
        {
            thumbPath = Path.Combine(dir, $"{id}.png");
            SaveBgraAsPng(frame.Value.bgra, frame.Value.width, frame.Value.height, thumbPath);
        }

        var entry = new SaveStateEntry
        {
            Id = id,
            GameId = game.Id,
            GameTitle = game.Title,
            SystemId = game.SystemId,
            Name = name,
            StatePath = statePath,
            ThumbnailPath = thumbPath,
            CreatedAt = DateTime.Now
        };

        Application.Current.Dispatcher.Invoke(() =>
        {
            SyncBoxArtSettings();
        lock (_saveLock)
                _createdSaveStateIds.Add(entry.Id);
            SaveStates.Insert(0, entry);
            Save();
        });

        return entry;
    }

    public SaveStateEntry CreateSaveStateRecord(GameEntry game, string name, (byte[] bgra, int width, int height)? frame)
    {
        var (id, statePath) = PrepareSaveStatePaths(game);
        return CommitSaveStateRecord(game, id, statePath, name, frame);
    }

    public ScreenshotEntry? SaveScreenshot(GameEntry game, (byte[] bgra, int width, int height)? frame)
    {
        if (!frame.HasValue) return null;

        string id = Guid.NewGuid().ToString("N");
        string safeTitle = Regex.Replace(game.Title, @"[^a-zA-Z0-9_\-\s]", "").Trim();
        if (string.IsNullOrEmpty(safeTitle)) safeTitle = "Screenshot";
        string path = Path.Combine(ScreenshotsDir, $"{safeTitle}_{DateTime.Now:yyyyMMdd_HHmmss}.png");

        SaveBgraAsPng(frame.Value.bgra, frame.Value.width, frame.Value.height, path);

        var entry = new ScreenshotEntry
        {
            Id = id,
            GameId = game.Id,
            GameTitle = game.Title,
            SystemId = game.SystemId,
            ImagePath = path,
            CreatedAt = DateTime.Now
        };

        Application.Current.Dispatcher.Invoke(() =>
        {
            SyncBoxArtSettings();
        lock (_saveLock)
                _createdScreenshotIds.Add(entry.Id);
            Screenshots.Insert(0, entry);
            Save();
        });

        return entry;
    }

    public void RemoveGame(GameEntry game)
    {
        Games.Remove(game);
        if (!Settings.RemovedRomPaths.Contains(game.RomPath, StringComparer.OrdinalIgnoreCase))
            Settings.RemovedRomPaths.Add(game.RomPath);
        Save();
    }

    /// <summary>Drops a game whose file is gone, without blacklisting its path (it will be re-imported if it reappears).</summary>
    public void ForgetGame(GameEntry game)
    {
        Games.Remove(game);
        Save();
    }

    public void RemoveSaveState(SaveStateEntry state)
    {
        SyncBoxArtSettings();
        lock (_saveLock)
            _deletedSaveStateIds.Add(state.Id);
        SaveStates.Remove(state);
        try { if (File.Exists(state.StatePath)) File.Delete(state.StatePath); } catch { }
        try { if (!string.IsNullOrEmpty(state.ThumbnailPath) && File.Exists(state.ThumbnailPath)) File.Delete(state.ThumbnailPath); } catch { }
        Save();
    }

    public CollectionEntry AddCollection(string name)
    {
        var col = new CollectionEntry { Name = name.Trim() };
        Collections.Add(col);
        Save();
        return col;
    }

    public void RemoveCollection(CollectionEntry col)
    {
        Collections.Remove(col);
        foreach (var g in Games)
            g.CollectionIds.Remove(col.Id);
        Save();
    }

    public void RenameCollection(CollectionEntry col, string newName)
    {
        string trimmed = (newName ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed)) return;
        col.Name = trimmed;
        Save();
    }

    /// <summary>
    /// Returns an existing PDF manual path for the game (either already linked or auto-discovered
    /// inside Manuals\&lt;systemId&gt;\, Manuals\, or alongside the ROM file).
    /// </summary>
    public string? FindOrDiscoverManual(GameEntry game)
    {
        if (!string.IsNullOrEmpty(game.ManualPath) && File.Exists(game.ManualPath))
            return game.ManualPath;

        string[] candidateDirs =
        {
            Path.Combine(ManualsDir, game.SystemId),
            ManualsDir,
            Path.GetDirectoryName(game.RomPath) ?? ""
        };

        string romStem = Path.GetFileNameWithoutExtension(game.RomPath);
        string safeTitle = SanitizeFileName(game.Title);

        foreach (var dir in candidateDirs)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            string[] exactNames = { $"{romStem}.pdf", $"{safeTitle}.pdf", $"{game.Id}.pdf" };
            foreach (var name in exactNames)
            {
                string p = Path.Combine(dir, name);
                if (File.Exists(p))
                {
                    game.ManualPath = p;
                    ScheduleSave();
                    return p;
                }
            }
        }
        return null;
    }

    /// <summary>Copies a user-chosen PDF manual into Manuals\&lt;systemId&gt;\ and links it to the game.</summary>
    public string AttachManual(GameEntry game, string sourcePdfPath)
    {
        string sysDir = Path.Combine(ManualsDir, game.SystemId);
        Directory.CreateDirectory(sysDir);
        string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(game.Title) ? game.Id : game.Title);
        string dest = Path.Combine(sysDir, $"{safeName}.pdf");
        if (!string.Equals(Path.GetFullPath(sourcePdfPath), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            File.Copy(sourcePdfPath, dest, overwrite: true);
        game.ManualPath = dest;
        Save();
        return dest;
    }

    private static string SanitizeFileName(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "manual" : cleaned;
    }

    private static readonly Regex MultiDiscTagRegex = new(
        @"(?:[\s_\-]*[\(\[])?(?<![a-zA-Z])(?:Disc|Disk|CD|Side|Tape|Part)(?:[\s_\-]*0*(\d+)|[\s_\-]+([A-Z])(?![a-zA-Z]))(?:[\s_\-]*(?:of|di|/)[\s_\-]*(?:\d+|[A-Z](?![a-zA-Z])))?(?:[\)\]])?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Groups multi-disc / multi-side / multi-tape games across all supported disc & computer systems
    /// (e.g. "Final Fantasy VII (Disc 1)", "Sonic_the_Hedgehog_Side_A_R5", "triad-neon_side1")
    /// into a single .m3u playlist entry, preserving play history, favorites, collections, cover art and manuals.
    /// </summary>
    public async Task<MultiDiscGroupResult> DetectAndGroupMultiDiscAsync(CancellationToken ct = default)
    {
        var disp = Application.Current?.Dispatcher;
        List<GameEntry> snapshot = disp != null && !disp.CheckAccess()
            ? disp.Invoke(() => Games.ToList())
            : Games.ToList();

        var groups = await Task.Run(() =>
        {
            var candidates = new List<(GameEntry Game, string Dir, string BaseKey, string DisplayBase, int DiscNum)>();
            foreach (var g in snapshot)
            {
                if (ct.IsCancellationRequested) break;
                if (g.SystemId is not ("psx" or "psp" or "segacd" or "saturn" or "dc" or "3do" or "pcfx" or "pcecd" or "gc" or "amiga" or "c64" or "msx" or "zxspectrum" or "atarist" or "amstradcpc" or "apple2" or "apple2gs" or "vic20" or "plus4" or "atari800" or "x68000")) continue;
                string fullRomPath = ResolveStoredPath(g.RomPath);
                if (string.IsNullOrWhiteSpace(fullRomPath) || !File.Exists(fullRomPath)) continue;
                if (string.Equals(Path.GetExtension(fullRomPath), ".m3u", StringComparison.OrdinalIgnoreCase)) continue;

                string fileStem = Path.GetFileNameWithoutExtension(fullRomPath);
                var m = MultiDiscTagRegex.Match(fileStem);
                if (!m.Success) continue;
                string rawDisc = !string.IsNullOrEmpty(m.Groups[1].Value) ? m.Groups[1].Value : m.Groups[2].Value;
                int discNum;
                if (int.TryParse(rawDisc, out int n)) discNum = n;
                else if (rawDisc.Length == 1 && char.IsLetter(rawDisc[0])) discNum = char.ToUpperInvariant(rawDisc[0]) - 'A' + 1;
                else continue;

                string baseStem = Regex.Replace(MultiDiscTagRegex.Replace(fileStem, " "), @"[\s_\-]+", " ").Trim();
                if (string.IsNullOrWhiteSpace(baseStem)) continue;

                string dir = Path.GetDirectoryName(fullRomPath) ?? "";
                string displayBase = Regex.Replace(MultiDiscTagRegex.Replace(g.Title, " "), @"[\s_\-]+", " ").Trim();
                if (string.IsNullOrWhiteSpace(displayBase)) displayBase = CleanRomTitle(baseStem);

                candidates.Add((g, dir, $"{g.SystemId}|{dir.ToLowerInvariant()}|{baseStem.ToLowerInvariant()}", displayBase, discNum));
            }

            return candidates
                .GroupBy(c => c.BaseKey)
                .Where(grp => grp.Select(x => x.DiscNum).Distinct().Count() >= 2)
                .Select(grp => grp.OrderBy(x => x.DiscNum).ToList())
                .ToList();
        }, ct);

        if (ct.IsCancellationRequested)
            return new MultiDiscGroupResult(0, 0, Array.Empty<string>());

        var titles = new List<string>();
        int merged = 0;

        static bool IsSelfContainedDisc(string path) =>
            Path.GetExtension(path).ToLowerInvariant() is
                ".adf" or ".ipf" or ".dms" or ".d64" or ".t64" or ".g64" or
                ".st" or ".msa" or ".stx" or ".dim" or ".dsk" or ".cas" or ".cdt" or ".tzx" or ".tap" or ".trd" or
                ".iso" or ".chd" or ".pbp" or ".cso" or ".img";

        void Apply()
        {
            foreach (var grp in groups)
            {
                var first = grp[0].Game;
                string dir = grp[0].Dir;
                string baseName = SanitizeFileName(grp[0].DisplayBase);
                bool canMoveToSubfolder = grp.All(x => IsSelfContainedDisc(x.Game.RomPath));
                string targetDir = canMoveToSubfolder && !string.Equals(Path.GetFileName(dir), baseName, StringComparison.OrdinalIgnoreCase)
                    ? Path.Combine(dir, baseName)
                    : dir;

                if (targetDir != dir)
                    Directory.CreateDirectory(targetDir);

                var lines = new List<string>(grp.Count);
                foreach (var x in grp)
                {
                    string src = ResolveStoredPath(x.Game.RomPath);
                    string dest = Path.Combine(targetDir, Path.GetFileName(src));
                    if (targetDir != dir && !string.Equals(src, dest, StringComparison.OrdinalIgnoreCase) && File.Exists(src))
                    {
                        try
                        {
                            if (!File.Exists(dest))
                                File.Move(src, dest);
                            x.Game.RomPath = dest;
                        }
                        catch { dest = src; }
                    }
                    lines.Add(Path.GetFileName(dest));
                }

                string m3uPath = Path.Combine(targetDir, $"{baseName}.m3u");
                File.WriteAllLines(m3uPath, lines);

                var existingM3u = Games.FirstOrDefault(x => string.Equals(NormalizePathKey(x.RomPath), NormalizePathKey(m3uPath), StringComparison.OrdinalIgnoreCase));
                var target = existingM3u ?? first;

                target.RomPath = m3uPath;
                target.Title = grp[0].DisplayBase;
                target.SourceArchive = null;
                target.TotalPlaySeconds = grp.Sum(x => x.Game.TotalPlaySeconds);
                target.PlayCount = grp.Sum(x => x.Game.PlayCount);
                target.LastPlayed = grp.Select(x => x.Game.LastPlayed).Where(d => d.HasValue).Max();
                target.IsFavorite = grp.Any(x => x.Game.IsFavorite);
                foreach (var cid in grp.SelectMany(x => x.Game.CollectionIds).Distinct())
                    if (!target.CollectionIds.Contains(cid)) target.CollectionIds.Add(cid);
                target.ManualPath ??= grp.Select(x => x.Game.ManualPath).FirstOrDefault(p => !string.IsNullOrEmpty(p));

                foreach (var item in grp)
                {
                    if (!ReferenceEquals(item.Game, target))
                    {
                        foreach (var s in SaveStates.Where(s => s.GameId == item.Game.Id)) s.GameId = target.Id;
                        foreach (var sc in Screenshots.Where(sc => sc.GameId == item.Game.Id)) sc.GameId = target.Id;
                        Games.Remove(item.Game);
                        merged++;
                    }
                }
                titles.Add(target.Title);
            }

            // Also migrate any existing flat .m3u floppy sets into their own subfolder
            foreach (var g in Games.ToList())
            {
                if (!string.Equals(Path.GetExtension(g.RomPath), ".m3u", StringComparison.OrdinalIgnoreCase) || !File.Exists(g.RomPath))
                    continue;
                string? dir = Path.GetDirectoryName(g.RomPath);
                if (string.IsNullOrEmpty(dir)) continue;
                string baseName = SanitizeFileName(Path.GetFileNameWithoutExtension(g.RomPath));
                if (string.Equals(Path.GetFileName(dir), baseName, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    var refLines = File.ReadAllLines(g.RomPath)
                        .Select(l => l.Trim())
                        .Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith('#'))
                        .ToList();
                    if (refLines.Count < 2) continue;

                    var fullDiscs = refLines
                        .Select(l => Path.GetFullPath(Path.IsPathRooted(l) ? l : Path.Combine(dir, l)))
                        .ToList();
                    if (!fullDiscs.All(p => File.Exists(p) && string.Equals(Path.GetDirectoryName(p), dir, StringComparison.OrdinalIgnoreCase) && IsSelfContainedDisc(p)))
                        continue;

                    string subDir = Path.Combine(dir, baseName);
                    Directory.CreateDirectory(subDir);
                    var newLines = new List<string>(fullDiscs.Count);
                    foreach (var d in fullDiscs)
                    {
                        string dest = Path.Combine(subDir, Path.GetFileName(d));
                        if (!File.Exists(dest))
                            File.Move(d, dest);
                        newLines.Add(Path.GetFileName(dest));
                    }
                    string newM3u = Path.Combine(subDir, Path.GetFileName(g.RomPath));
                    File.WriteAllLines(newM3u, newLines);
                    try { File.Delete(g.RomPath); } catch { }
                    g.RomPath = newM3u;
                    if (!titles.Contains(g.Title)) titles.Add(g.Title);
                }
                catch { }
            }

            if (titles.Count > 0 || merged > 0)
                Save();
        }

        if (disp != null && !disp.CheckAccess()) disp.Invoke(Apply);
        else Apply();

        return new MultiDiscGroupResult(Math.Max(groups.Count, titles.Count), merged, titles);
    }

    /// <summary>
    /// Cleans orphaned _extracted folders and optionally clears BoxArt / GameInfo caches.
    /// </summary>
    public async Task<CacheCleanupResult> ClearUnusedCacheAsync(
        bool clearBoxArt,
        bool clearGameInfo,
        bool clearOrphanExtracted = true,
        CancellationToken ct = default)
    {
        var disp = Application.Current?.Dispatcher;
        var activePaths = (disp != null && !disp.CheckAccess()
            ? disp.Invoke(() => Games.Select(g => NormalizePathKey(g.RomPath)).ToList())
            : Games.Select(g => NormalizePathKey(g.RomPath)).ToList());

        var (orphans, boxFiles, infoFiles, freed) = await Task.Run(() =>
        {
            int nOrphans = 0, nBox = 0, nInfo = 0;
            long bytes = 0;

            if (clearOrphanExtracted)
            {
                string extractedRoot = Path.Combine(RomsDir, "_extracted");
                if (Directory.Exists(extractedRoot))
                {
                    foreach (var sysDir in Directory.EnumerateDirectories(extractedRoot))
                    {
                        foreach (var arcDir in Directory.EnumerateDirectories(sysDir))
                        {
                            if (ct.IsCancellationRequested) break;
                            string prefix = NormalizePathKey(arcDir) + Path.DirectorySeparatorChar;
                            bool inUse = activePaths.Any(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                            if (!inUse)
                            {
                                try
                                {
                                    bytes += Directory.EnumerateFiles(arcDir, "*", SearchOption.AllDirectories)
                                        .Sum(f => new FileInfo(f).Length);
                                    Directory.Delete(arcDir, recursive: true);
                                    nOrphans++;
                                }
                                catch { }
                            }
                        }
                    }
                }
            }

            if (clearBoxArt)
            {
                string boxDir = Path.Combine(BaseDataDir, "BoxArt");
                if (Directory.Exists(boxDir))
                {
                    foreach (var f in Directory.EnumerateFiles(boxDir, "*", SearchOption.AllDirectories))
                    {
                        if (ct.IsCancellationRequested) break;
                        try { bytes += new FileInfo(f).Length; File.Delete(f); nBox++; } catch { }
                    }
                }
            }

            if (clearGameInfo)
            {
                foreach (var infoDir in new[]
                {
                    Path.Combine(BaseDataDir, "GameInfo"),
                    Path.Combine(BaseDataDir, "Cache", "GameInfo"),
                    Path.Combine(BaseDataDir, "Cache", "ConsoleInfo")
                })
                {
                    if (!Directory.Exists(infoDir)) continue;
                    foreach (var f in Directory.EnumerateFiles(infoDir, "*", SearchOption.AllDirectories))
                    {
                        if (ct.IsCancellationRequested) break;
                        try { bytes += new FileInfo(f).Length; File.Delete(f); nInfo++; } catch { }
                    }
                }
            }

            return (nOrphans, nBox, nInfo, bytes);
        }, ct);

        if (clearBoxArt)
        {
            void ResetCovers()
            {
                foreach (var g in Games)
                {
                    g.CoverArtPath = null;
                    g.CoverSource = null;
                    g.CoverFetchAttempted = false;
                }
                Save();
            }
            if (disp != null && !disp.CheckAccess()) disp.Invoke(ResetCovers);
            else ResetCovers();
        }

        return new CacheCleanupResult(orphans, boxFiles, infoFiles, freed);
    }

    public static void SaveBgraAsPng(byte[] bgra, int width, int height, string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write);
        encoder.Save(fs);
    }

    private static string CleanRomTitle(string raw) =>
        BoxArtService.FormatDisplayTitle(raw);

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n => { uint c = (uint)n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; return c; }).ToArray();

    private static string ComputeQuickCrc32(string filePath)
    {
        try
        {
            uint crc = 0xFFFFFFFF;
            using var fs = File.OpenRead(filePath);
            bool fullFile = fs.Length <= 64L * 1024 * 1024;
            byte[] buf = new byte[65536];
            int read;
            long total = 0;
            // Full CRC32 for cartridge ROMs <= 64 MB; cap huge disc ISOs at 2 MB
            while ((fullFile || total < 2 * 1024 * 1024) && (read = fs.Read(buf, 0, buf.Length)) > 0)
            {
                total += read;
                for (int i = 0; i < read; i++)
                {
                    crc = CrcTable[(crc ^ buf[i]) & 0xFF] ^ (crc >> 8);
                }
            }
            return (~crc).ToString("X8");
        }
        catch
        {
            return "00000000";
        }
    }
}

