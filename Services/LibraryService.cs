using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

public class LibraryData
{
    public List<GameEntry> Games { get; set; } = new();
    public List<SaveStateEntry> SaveStates { get; set; } = new();
    public List<ScreenshotEntry> Screenshots { get; set; } = new();
    public List<CollectionEntry> Collections { get; set; } = new();
}

public class LibraryService
{
    public string BaseDataDir { get; private set; } = "";
    public string RomsDir { get; private set; } = "";
    public string SaveStatesDir { get; private set; } = "";
    public string BatterySavesDir { get; private set; } = "";
    public string ScreenshotsDir { get; private set; } = "";
    public string SystemBiosDir { get; private set; } = "";
    public StorageLocationInfo Location { get; private set; } = null!;

    private string _libraryFile = "";
    private string _settingsFile = "";
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    public ObservableCollection<GameEntry> Games { get; } = new();
    public ObservableCollection<SaveStateEntry> SaveStates { get; } = new();
    public ObservableCollection<ScreenshotEntry> Screenshots { get; } = new();
    public ObservableCollection<CollectionEntry> Collections { get; } = new();
    public AppSettings Settings { get; private set; } = new();

    public BoxArtService BoxArt { get; private set; } = null!;
    public GameInfoService GameInfo { get; private set; } = null!;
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

        Directory.CreateDirectory(BaseDataDir);
        Directory.CreateDirectory(RomsDir);
        Directory.CreateDirectory(SaveStatesDir);
        Directory.CreateDirectory(BatterySavesDir);
        Directory.CreateDirectory(ScreenshotsDir);
        Directory.CreateDirectory(SystemBiosDir);

        _libraryFile = Path.Combine(BaseDataDir, "library.json");
        _settingsFile = Path.Combine(BaseDataDir, "settings.json");
        BoxArt = new BoxArtService(BaseDataDir);
        GameInfo = new GameInfoService(BaseDataDir, BoxArt, () => Screenshots.ToList());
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

    public async Task RelocateLibraryAsync(
        StorageLocationMode targetMode,
        string targetDir,
        bool deleteOldFiles,
        IProgress<MoveLibraryProgress>? progress = null,
        CancellationToken ct = default)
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
            Settings.RomFolders = Settings.RomFolders.Select(f => RewritePathPrefix(f, oldBaseDir, targetDir)).ToList();
            Settings.RemovedRomPaths = Settings.RemovedRomPaths.Select(r => RewritePathPrefix(r, oldBaseDir, targetDir)).ToList();
            App.Cores?.RelocateTo(BaseDataDir);
        }

        var disp = Application.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess())
            disp.Invoke(ApplyInMemory);
        else
            ApplyInMemory();

        Save();
    }

    public void Load()
    {
        if (File.Exists(_settingsFile))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsFile));
                if (loaded != null)
                {
                    loaded.RomFolders = loaded.RomFolders.Select(ResolveStoredPath).ToList();
                    loaded.RemovedRomPaths = loaded.RemovedRomPaths.Select(ResolveStoredPath).ToList();
                    Settings = loaded;
                }
            }
            catch { }
        }

        if (File.Exists(_libraryFile))
        {
            try
            {
                var data = JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(_libraryFile));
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
        lock (_saveLock)
            _playedGameIds.Add(game.Id);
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

        lock (_saveLock)
        {
            ExecuteWithLibraryMutex(() =>
            {
                if (File.Exists(_settingsFile))
                {
                    try
                    {
                        var diskSettings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsFile));
                        if (diskSettings != null)
                        {
                            Settings.SystemVideoFilters = diskSettings.SystemVideoFilters ?? new();
                            Settings.VectorStyle = diskSettings.VectorStyle;
                            Settings.VideoFilter = diskSettings.VideoFilter;
                            Settings.Volume = diskSettings.Volume;
                            Settings.MaintainAspectRatio = diskSettings.MaintainAspectRatio;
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
                        var diskData = JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(_libraryFile));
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
                var disk = JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(_libraryFile));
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
            WriteTextAtomic(_libraryFile, JsonSerializer.Serialize(data, _jsonOptions));
            WriteTextAtomic(_settingsFile, JsonSerializer.Serialize(Settings, _jsonOptions));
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
            try { diskData = JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(_libraryFile)); }
            catch { }
        }
        diskData ??= new LibraryData();

        var memGames = Games.ToDictionary(g => g.Id, StringComparer.Ordinal);
        foreach (var dg in diskData.Games)
        {
            if (_playedGameIds.Contains(dg.Id) && memGames.TryGetValue(dg.Id, out var mg))
            {
                dg.PlayCount = Math.Max(dg.PlayCount, mg.PlayCount);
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
            try { diskSettings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsFile)); }
            catch { }
        }
        diskSettings ??= new AppSettings();
        diskSettings.SystemVideoFilters ??= new();
        foreach (var kv in Settings.SystemVideoFilters)
            diskSettings.SystemVideoFilters[kv.Key] = kv.Value;
        diskSettings.VectorStyle = Settings.VectorStyle;
        diskSettings.Volume = Settings.Volume;
        diskSettings.SystemControls = Settings.SystemControls;
        diskSettings.MaintainAspectRatio = Settings.MaintainAspectRatio;
        diskSettings.AutoSaveOnExit = Settings.AutoSaveOnExit;

        WriteTextAtomic(_libraryFile, JsonSerializer.Serialize(diskData, _jsonOptions));
        WriteTextAtomic(_settingsFile, JsonSerializer.Serialize(diskSettings, _jsonOptions));
    }

    public void ScheduleSave()
    {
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
                using var arc = SharpCompress.Archives.ArchiveFactory.Open(archivePath);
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
                    bool skipImgCompanion = false;
                    if (forced == null && ext == ".img" && system.Id == "psx")
                    {
                        string stem = Path.Combine(Path.GetDirectoryName(rawPath) ?? "", Path.GetFileNameWithoutExtension(rawPath));
                        if (File.Exists(stem + ".ccd") || File.Exists(stem + ".cue"))
                            skipImgCompanion = true;
                    }
                    if (!skipImgCompanion)
                        toAdd.Add((rawPath, system, null));
                }

                foreach (var (finalRomPath, sys, archive) in toAdd)
                {
                    if (knownPaths.Contains(finalRomPath)) continue;
                    if (respectRemoved && removed.Contains(finalRomPath)) continue;
                    knownPaths.Add(finalRomPath);

                    var entry = new GameEntry
                    {
                        SystemId = sys.Id,
                        RomPath = finalRomPath,
                        SourceArchive = archive,
                        Title = CleanRomTitle(Path.GetFileNameWithoutExtension(finalRomPath)),
                        Crc32 = ComputeQuickCrc32(finalRomPath),
                        DateAdded = DateTime.Now
                    };

                    if (!Settings.EnabledSystems.Contains(sys.Id))
                        Settings.EnabledSystems.Add(sys.Id);

                    Application.Current.Dispatcher.Invoke(() => Games.Add(entry));
                    imported.Add(entry);

                    if (Settings.AutoFetchBoxArt)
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

                string dest = BuildExtractPath(s, baseName, fileName);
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

            string outPath = BuildExtractPath(s, baseName, fileName);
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

        string BuildExtractPath(ConsoleSystem s, string arcBase, string fileName)
        {
            string dir = Path.Combine(RomsDir, "_extracted", s.Id, arcBase);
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
            using var arc = SharpCompress.Archives.ArchiveFactory.Open(archivePath);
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

