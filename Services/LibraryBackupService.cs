using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

[Flags]
public enum PackageCategories
{
    None              = 0,
    Settings          = 1 << 0, // settings.json
    Bios              = 1 << 1, // BIOS/
    Cores             = 1 << 2, // Cores/
    OverlaysAndBezels = 1 << 3, // Overlays/
    LibraryAndCovers  = 1 << 4, // library.json + BoxArt/ + Manuals/
    SavesAndMedia     = 1 << 5, // Battery Saves/ + Save States/ + Screenshots/
    Roms              = 1 << 6, // Game Library/
}

public enum PackageImportMode
{
    MergeSmart,
    OverwriteAll
}

public sealed record CategoryStats(PackageCategories Category, int FileCount, long TotalBytes);

public sealed record PackageExportOptions(
    PackageCategories Categories,
    bool SanitizeForSharing);

public sealed record PackageProgress(int ProcessedFiles, int TotalFiles, string CurrentItem);

public sealed record LibraryBackupResult(
    string ZipPath,
    int FilesArchived,
    int BatterySaveFiles,
    int SaveStateFiles,
    long ZipBytes,
    PackageCategories IncludedCategories = PackageCategories.None,
    bool WasSanitized = false);

public sealed record PackageInspectionResult(
    string PackagePath,
    long PackageBytes,
    int ManifestVersion,
    string AppVersion,
    DateTime? CreatedUtc,
    bool WasSanitized,
    PackageCategories AvailableCategories,
    Dictionary<PackageCategories, int> CategoryFileCounts,
    int TotalEntries);

public sealed record PackageImportResult(
    int FilesImported,
    int FilesSkipped,
    int FilesFailed,
    bool SettingsUpdated,
    bool LibraryUpdated,
    string? BackupFolderUsed,
    List<string> Warnings);

/// <summary>
/// Portable migration &amp; backup package engine (.oewpack / .zip).
/// Supports selective export, privacy sanitization for friend-sharing,
/// manifest v1/v2/manifestless inspection, Zip Slip protection, and smart-merge or full restore.
/// </summary>
public static class LibraryBackupService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> PreCompressedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".gz", ".bz2", ".xz", ".chd", ".rvz", ".cso", ".gcz", ".pbp",
        ".png", ".jpg", ".jpeg", ".webp", ".mp3", ".ogg", ".flac", ".mp4", ".webm"
    };

    private sealed class PackageManifestV2
    {
        public int SchemaVersion { get; set; } = 2;
        public string App { get; set; } = "OpenEmuWin";
        public string AppVersion { get; set; } = "";
        public string CreatedUtc { get; set; } = "";
        public bool Sanitized { get; set; }
        public List<string> Categories { get; set; } = new();
        public Dictionary<string, int> CategoryCounts { get; set; } = new();
        public int GamesCount { get; set; }
        public int CollectionsCount { get; set; }
        public int FilesArchived { get; set; }
    }

    public static string GetCurrentAppVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v != null ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.9";
    }

    public static Task<Dictionary<PackageCategories, CategoryStats>> EstimateExportSizesAsync(
        LibraryService library,
        string coresDir,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var map = new Dictionary<PackageCategories, CategoryStats>();

            // Settings
            string settingsPath = Path.Combine(library.BaseDataDir, "settings.json");
            map[PackageCategories.Settings] = File.Exists(settingsPath)
                ? new CategoryStats(PackageCategories.Settings, 1, new FileInfo(settingsPath).Length)
                : new CategoryStats(PackageCategories.Settings, 0, 0);

            map[PackageCategories.Bios] = MeasureDir(PackageCategories.Bios, library.SystemBiosDir, ct);
            map[PackageCategories.Cores] = MeasureDir(PackageCategories.Cores, coresDir, ct);
            map[PackageCategories.OverlaysAndBezels] = MeasureDir(PackageCategories.OverlaysAndBezels, Path.Combine(library.BaseDataDir, "Overlays"), ct);

            // Library + BoxArt + Manuals
            int libFiles = 0;
            long libBytes = 0;
            string libPath = Path.Combine(library.BaseDataDir, "library.json");
            if (File.Exists(libPath)) { libFiles++; libBytes += new FileInfo(libPath).Length; }
            var box = MeasureDir(PackageCategories.LibraryAndCovers, Path.Combine(library.BaseDataDir, "BoxArt"), ct);
            var man = MeasureDir(PackageCategories.LibraryAndCovers, library.ManualsDir, ct);
            map[PackageCategories.LibraryAndCovers] = new CategoryStats(
                PackageCategories.LibraryAndCovers, libFiles + box.FileCount + man.FileCount, libBytes + box.TotalBytes + man.TotalBytes);

            // Saves + States + Screenshots
            var bat = MeasureDir(PackageCategories.SavesAndMedia, library.BatterySavesDir, ct);
            var st = MeasureDir(PackageCategories.SavesAndMedia, library.SaveStatesDir, ct);
            var sc = MeasureDir(PackageCategories.SavesAndMedia, library.ScreenshotsDir, ct);
            map[PackageCategories.SavesAndMedia] = new CategoryStats(
                PackageCategories.SavesAndMedia, bat.FileCount + st.FileCount + sc.FileCount, bat.TotalBytes + st.TotalBytes + sc.TotalBytes);

            // ROMs
            map[PackageCategories.Roms] = MeasureDir(PackageCategories.Roms, library.RomsDir, ct);

            return map;
        }, ct);
    }

    private static CategoryStats MeasureDir(PackageCategories cat, string dir, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return new CategoryStats(cat, 0, 0);

        int count = 0;
        long bytes = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                    count++;
                    bytes += fi.Length;
                }
                catch { }
            }
        }
        catch { }
        return new CategoryStats(cat, count, bytes);
    }

    /// <summary>Legacy quick backup helper (preserved for compatibility).</summary>
    public static Task<LibraryBackupResult> CreateBackupZipAsync(
        LibraryService library,
        string destinationZipPath,
        CancellationToken ct = default) =>
        CreatePackageAsync(
            library,
            App.Cores.CoresDirectory,
            destinationZipPath,
            new PackageExportOptions(
                PackageCategories.Settings | PackageCategories.LibraryAndCovers | PackageCategories.SavesAndMedia,
                SanitizeForSharing: false),
            progress: null,
            ct);

    public static Task<LibraryBackupResult> CreatePackageAsync(
        LibraryService library,
        string coresDir,
        string destinationPath,
        PackageExportOptions options,
        IProgress<PackageProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            library.Save();

            var cats = options.Categories;
            var entriesToCopy = new List<(string SourcePath, string EntryName, PackageCategories Category)>();

            if (cats.HasFlag(PackageCategories.Bios))
                CollectDirFiles(library.SystemBiosDir, "BIOS", PackageCategories.Bios, entriesToCopy, ct);

            if (cats.HasFlag(PackageCategories.Cores))
                CollectDirFiles(coresDir, "Cores", PackageCategories.Cores, entriesToCopy, ct);

            if (cats.HasFlag(PackageCategories.OverlaysAndBezels))
                CollectDirFiles(Path.Combine(library.BaseDataDir, "Overlays"), "Overlays", PackageCategories.OverlaysAndBezels, entriesToCopy, ct);

            if (cats.HasFlag(PackageCategories.LibraryAndCovers))
            {
                string libPath = Path.Combine(library.BaseDataDir, "library.json");
                if (File.Exists(libPath))
                    entriesToCopy.Add((libPath, "library.json", PackageCategories.LibraryAndCovers));
                CollectDirFiles(Path.Combine(library.BaseDataDir, "BoxArt"), "BoxArt", PackageCategories.LibraryAndCovers, entriesToCopy, ct);
                CollectDirFiles(library.ManualsDir, "Manuals", PackageCategories.LibraryAndCovers, entriesToCopy, ct);
            }

            int batterySaveCount = 0;
            int saveStateCount = 0;
            if (cats.HasFlag(PackageCategories.SavesAndMedia))
            {
                int beforeBat = entriesToCopy.Count;
                CollectDirFiles(library.BatterySavesDir, "Battery Saves", PackageCategories.SavesAndMedia, entriesToCopy, ct);
                batterySaveCount = entriesToCopy.Count - beforeBat;

                int beforeSt = entriesToCopy.Count;
                CollectDirFiles(library.SaveStatesDir, "Save States", PackageCategories.SavesAndMedia, entriesToCopy, ct);
                saveStateCount = entriesToCopy.Count - beforeSt;

                CollectDirFiles(library.ScreenshotsDir, "Screenshots", PackageCategories.SavesAndMedia, entriesToCopy, ct);
            }

            if (cats.HasFlag(PackageCategories.Roms))
                CollectDirFiles(library.RomsDir, "Game Library", PackageCategories.Roms, entriesToCopy, ct);

            bool hasSettings = cats.HasFlag(PackageCategories.Settings) &&
                               File.Exists(Path.Combine(library.BaseDataDir, "settings.json"));
            int totalFiles = entriesToCopy.Count + (hasSettings ? 1 : 0);
            int processed = 0;

            string tempZip = destinationPath + ".tmp";
            if (File.Exists(tempZip)) File.Delete(tempZip);

            var categoryCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            void IncCat(PackageCategories c)
            {
                string k = c.ToString();
                categoryCounts[k] = categoryCounts.TryGetValue(k, out int v) ? v + 1 : 1;
            }

            try
            {
                using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
                {
                    if (hasSettings)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new PackageProgress(processed, totalFiles, "settings.json"));
                        string settingsJson = BuildExportSettingsJson(
                            Path.Combine(library.BaseDataDir, "settings.json"),
                            options.SanitizeForSharing);
                        var entry = zip.CreateEntry("settings.json", CompressionLevel.Optimal);
                        using (var sw = new StreamWriter(entry.Open()))
                            sw.Write(settingsJson);
                        processed++;
                        IncCat(PackageCategories.Settings);
                    }

                    foreach (var item in entriesToCopy)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new PackageProgress(processed, totalFiles, item.EntryName));
                        try
                        {
                            string ext = Path.GetExtension(item.SourcePath);
                            var level = PreCompressedExtensions.Contains(ext)
                                ? CompressionLevel.NoCompression
                                : CompressionLevel.Optimal;
                            zip.CreateEntryFromFile(item.SourcePath, item.EntryName, level);
                            processed++;
                            IncCat(item.Category);
                        }
                        catch
                        {
                            // Skip locked/unreadable file without aborting entire archive
                        }
                    }

                    var manifest = new PackageManifestV2
                    {
                        SchemaVersion = 2,
                        App = "OpenEmuWin",
                        AppVersion = GetCurrentAppVersion(),
                        CreatedUtc = DateTime.UtcNow.ToString("O"),
                        Sanitized = options.SanitizeForSharing,
                        Categories = categoryCounts.Keys.ToList(),
                        CategoryCounts = categoryCounts,
                        GamesCount = library.Games.Count,
                        CollectionsCount = library.Collections.Count,
                        FilesArchived = processed
                    };

                    var mEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
                    using (var mw = new StreamWriter(mEntry.Open()))
                        mw.Write(JsonSerializer.Serialize(manifest, JsonOpts));
                }

                if (File.Exists(destinationPath))
                    File.Delete(destinationPath);
                File.Move(tempZip, destinationPath);
                progress?.Report(new PackageProgress(totalFiles, totalFiles, "Completato"));
            }
            catch
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                throw;
            }

            long zipBytes = new FileInfo(destinationPath).Length;
            return new LibraryBackupResult(
                destinationPath,
                processed,
                batterySaveCount,
                saveStateCount,
                zipBytes,
                cats,
                options.SanitizeForSharing);
        }, ct);
    }

    public static Task<PackageInspectionResult> InspectPackageAsync(string packagePath, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
                throw new FileNotFoundException("File pacchetto non trovato.", packagePath);

            long pkgBytes = new FileInfo(packagePath).Length;
            int manifestVer = 0;
            string appVer = "Sconosciuta";
            DateTime? createdUtc = null;
            bool wasSanitized = false;
            var counts = new Dictionary<PackageCategories, int>();
            int totalEntries = 0;

            using var zip = ZipFile.OpenRead(packagePath);

            // Try manifest.json (v2) or backup_manifest.json (v1)
            var m2 = zip.GetEntry("manifest.json");
            if (m2 != null)
            {
                try
                {
                    using var sr = new StreamReader(m2.Open());
                    var parsed = JsonSerializer.Deserialize<PackageManifestV2>(sr.ReadToEnd(), JsonOpts);
                    if (parsed != null)
                    {
                        manifestVer = parsed.SchemaVersion;
                        if (!string.IsNullOrWhiteSpace(parsed.AppVersion)) appVer = parsed.AppVersion;
                        if (DateTime.TryParse(parsed.CreatedUtc, out var dt)) createdUtc = dt.ToUniversalTime();
                        wasSanitized = parsed.Sanitized;
                    }
                }
                catch { }
            }
            else
            {
                var m1 = zip.GetEntry("backup_manifest.json");
                if (m1 != null)
                {
                    manifestVer = 1;
                    try
                    {
                        using var sr = new StreamReader(m1.Open());
                        using var doc = JsonDocument.Parse(sr.ReadToEnd());
                        if (doc.RootElement.TryGetProperty("createdUtc", out var cEl) &&
                            DateTime.TryParse(cEl.GetString(), out var dt))
                            createdUtc = dt.ToUniversalTime();
                    }
                    catch { }
                }
            }

            // Always inspect actual entries so manifestless or custom zips work 100% reliably
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
                string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (norm.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    norm.Equals("backup_manifest.json", StringComparison.OrdinalIgnoreCase))
                    continue;

                var cat = ClassifyEntry(norm);
                if (cat == PackageCategories.None) continue;

                counts[cat] = counts.TryGetValue(cat, out int v) ? v + 1 : 1;
                totalEntries++;
            }

            PackageCategories available = PackageCategories.None;
            foreach (var kv in counts)
                if (kv.Value > 0) available |= kv.Key;

            return new PackageInspectionResult(
                packagePath,
                pkgBytes,
                manifestVer,
                appVer,
                createdUtc,
                wasSanitized,
                available,
                counts,
                totalEntries);
        }, ct);
    }

    public static Task<PackageImportResult> ImportPackageAsync(
        LibraryService library,
        string coresDir,
        string packagePath,
        PackageCategories selectedCategories,
        PackageImportMode mode,
        IProgress<PackageProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            library.Save();

            int imported = 0;
            int skipped = 0;
            int failed = 0;
            bool settingsUpdated = false;
            bool libraryUpdated = false;
            var warnings = new List<string>();

            // Create safety backup folder for settings.json & library.json before touching anything
            string? bakDir = null;
            if (selectedCategories.HasFlag(PackageCategories.Settings) ||
                selectedCategories.HasFlag(PackageCategories.LibraryAndCovers))
            {
                bakDir = Path.Combine(library.BaseDataDir, "Cache", "PreImportBackup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                try
                {
                    Directory.CreateDirectory(bakDir);
                    string sPath = Path.Combine(library.BaseDataDir, "settings.json");
                    string lPath = Path.Combine(library.BaseDataDir, "library.json");
                    if (File.Exists(sPath)) File.Copy(sPath, Path.Combine(bakDir, "settings.json.bak"), overwrite: true);
                    if (File.Exists(lPath)) File.Copy(lPath, Path.Combine(bakDir, "library.json.bak"), overwrite: true);
                }
                catch { bakDir = null; }
            }

            using var zip = ZipFile.OpenRead(packagePath);
            var targetEntries = new List<(ZipArchiveEntry Entry, string NormPath, PackageCategories Category)>();
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (norm.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    norm.Equals("backup_manifest.json", StringComparison.OrdinalIgnoreCase))
                    continue;
                var cat = ClassifyEntry(norm);
                if (cat != PackageCategories.None && selectedCategories.HasFlag(cat))
                    targetEntries.Add((entry, norm, cat));
            }

            int total = targetEntries.Count;
            int processed = 0;
            string fullBaseDir = Path.GetFullPath(library.BaseDataDir);
            string fullCoresDir = Path.GetFullPath(coresDir);

            foreach (var (entry, norm, cat) in targetEntries)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new PackageProgress(processed, total, norm));
                processed++;

                try
                {
                    if (norm.Equals("settings.json", StringComparison.OrdinalIgnoreCase))
                    {
                        using var sr = new StreamReader(entry.Open());
                        string incomingJson = sr.ReadToEnd();
                        ApplyImportedSettings(library, incomingJson, mode);
                        settingsUpdated = true;
                        imported++;
                        continue;
                    }

                    if (norm.Equals("library.json", StringComparison.OrdinalIgnoreCase))
                    {
                        using var sr = new StreamReader(entry.Open());
                        string incomingJson = sr.ReadToEnd();
                        ApplyImportedLibrary(library, incomingJson, mode);
                        libraryUpdated = true;
                        imported++;
                        continue;
                    }

                    // Determine safe destination path (with Zip Slip validation)
                    string destRoot;
                    string relPath;
                    if (norm.StartsWith("Cores/", StringComparison.OrdinalIgnoreCase))
                    {
                        destRoot = fullCoresDir;
                        relPath = norm.Substring("Cores/".Length);
                    }
                    else
                    {
                        destRoot = fullBaseDir;
                        relPath = norm;
                    }

                    string destPath = Path.GetFullPath(Path.Combine(destRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destPath.StartsWith(destRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        warnings.Add($"Percorso non sicuro ignorato: {norm}");
                        skipped++;
                        continue;
                    }

                    if (mode == PackageImportMode.MergeSmart && File.Exists(destPath))
                    {
                        skipped++;
                        continue;
                    }

                    string? parent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);

                    entry.ExtractToFile(destPath, overwrite: true);
                    imported++;
                }
                catch (Exception ex)
                {
                    failed++;
                    if (warnings.Count < 8)
                        warnings.Add($"{norm}: {ex.Message}");
                }
            }

            if (selectedCategories.HasFlag(PackageCategories.Bios))
                DataTaxonomyService.OrganizeBiosDirectory(library.SystemBiosDir);

            progress?.Report(new PackageProgress(total, total, "Completato"));
            return new PackageImportResult(imported, skipped, failed, settingsUpdated, libraryUpdated, bakDir, warnings);
        }, ct);
    }

    private static string BuildExportSettingsJson(string settingsPath, bool sanitize)
    {
        string raw = File.ReadAllText(settingsPath);
        if (!sanitize)
            return raw;

        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(raw, JsonOpts);
            if (settings == null) return raw;

            // Strip personal API keys, credentials, and machine-local folder/device paths
            settings.SteamGridDbApiKey = "";
            settings.RetroAchievementsEnabled = false;
            settings.RetroAchievementsUsername = "";
            settings.RetroAchievementsApiKey = "";
            settings.RomFolders.Clear();
            settings.RemovedRomPaths.Clear();
            settings.GameCustomOverlays.Clear();
            settings.PortDeviceAssignments.Clear();

            return JsonSerializer.Serialize(settings, JsonOpts);
        }
        catch
        {
            return raw;
        }
    }

    private static void ApplyImportedSettings(LibraryService library, string incomingJson, PackageImportMode mode)
    {
        var incoming = JsonSerializer.Deserialize<AppSettings>(incomingJson, JsonOpts);
        if (incoming == null)
            throw new InvalidDataException("settings.json non valido nel pacchetto.");

        string settingsPath = Path.Combine(library.BaseDataDir, "settings.json");

        if (mode == PackageImportMode.OverwriteAll)
        {
            File.WriteAllText(settingsPath, JsonSerializer.Serialize(incoming, JsonOpts));
            return;
        }

        // Smart merge: adopt visual/shader/bezel/core/hardware/controls setup while preserving local folders & API keys
        AppSettings target = File.Exists(settingsPath)
            ? (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(settingsPath), JsonOpts) ?? new AppSettings())
            : new AppSettings();

        // Preserve local private/machine settings if incoming was sanitized or empty
        var keepRomFolders = new List<string>(target.RomFolders);
        var keepRemovedRoms = new List<string>(target.RemovedRomPaths);
        string keepSteamKey = target.SteamGridDbApiKey;
        bool keepRaEn = target.RetroAchievementsEnabled;
        string keepRaUser = target.RetroAchievementsUsername;
        string keepRaKey = target.RetroAchievementsApiKey;
        var keepPortDevs = new Dictionary<string, string>(target.PortDeviceAssignments);

        // Visuals, shaders, bezel, audio & UX
        target.VideoFilter = incoming.VideoFilter;
        target.RfTuning = incoming.RfTuning;
        target.RfNoise = incoming.RfNoise;
        target.RfChromaGhost = incoming.RfChromaGhost;
        target.InterlaceFlicker = incoming.InterlaceFlicker;
        target.BezelReflectionIntensity = incoming.BezelReflectionIntensity;
        target.BezelReflectionSoftness = incoming.BezelReflectionSoftness;
        target.BezelReflectionSpread = incoming.BezelReflectionSpread;
        target.BezelReflectionQuality = incoming.BezelReflectionQuality;
        target.CrtBloom = incoming.CrtBloom;
        target.CrtBloomSpread = incoming.CrtBloomSpread;
        target.CrtGlassGlare = incoming.CrtGlassGlare;
        target.LedVisorGlow = incoming.LedVisorGlow;
        target.LedVisorSpread = incoming.LedVisorSpread;
        target.VectorStyle = incoming.VectorStyle;
        target.ArcadeVectorStyle = incoming.ArcadeVectorStyle;
        target.ArcadeVectorResolution = incoming.ArcadeVectorResolution;
        target.VectorBeamWidth = incoming.VectorBeamWidth;
        target.VectorGlow = incoming.VectorGlow;
        target.VectorFlicker = incoming.VectorFlicker;
        target.VectorPersistence = incoming.VectorPersistence;
        target.EnableDeviceBezels = incoming.EnableDeviceBezels;
        target.BezelOnlyInFullscreen = incoming.BezelOnlyInFullscreen;
        target.AutoFetchOverlays = incoming.AutoFetchOverlays;
        target.EnableCrtWarmup = incoming.EnableCrtWarmup;
        target.CrtAudioFilter = incoming.CrtAudioFilter;
        target.ShelfTheme = incoming.ShelfTheme;

        // Union enabled systems
        foreach (string sysId in incoming.EnabledSystems)
            if (!target.EnabledSystems.Contains(sysId, StringComparer.OrdinalIgnoreCase))
                target.EnabledSystems.Add(sysId);

        // Merge dictionaries (incoming fills/updates core, video, hardware, controls)
        foreach (var kv in incoming.SelectedCores) target.SelectedCores[kv.Key] = kv.Value;
        foreach (var kv in incoming.SystemVideoFilters) target.SystemVideoFilters[kv.Key] = kv.Value;
        foreach (var kv in incoming.SystemControls) target.SystemControls[kv.Key] = kv.Value;
        foreach (var kv in incoming.SystemExtraPortControls) target.SystemExtraPortControls[kv.Key] = kv.Value;
        foreach (var kv in incoming.SystemHardwareOptions) target.SystemHardwareOptions[kv.Key] = kv.Value;
        foreach (var kv in incoming.GameCrtEffectOverrides)
            if (!target.GameCrtEffectOverrides.ContainsKey(kv.Key))
                target.GameCrtEffectOverrides[kv.Key] = kv.Value;
        foreach (var kv in incoming.GameHardwareOptions)
            if (!target.GameHardwareOptions.ContainsKey(kv.Key))
                target.GameHardwareOptions[kv.Key] = kv.Value;

        // Restore local private/machine settings
        target.RomFolders = keepRomFolders;
        target.RemovedRomPaths = keepRemovedRoms;
        if (!string.IsNullOrWhiteSpace(keepSteamKey)) target.SteamGridDbApiKey = keepSteamKey;
        if (keepRaEn || !string.IsNullOrWhiteSpace(keepRaUser))
        {
            target.RetroAchievementsEnabled = keepRaEn;
            target.RetroAchievementsUsername = keepRaUser;
            target.RetroAchievementsApiKey = keepRaKey;
        }
        if (keepPortDevs.Count > 0) target.PortDeviceAssignments = keepPortDevs;

        File.WriteAllText(settingsPath, JsonSerializer.Serialize(target, JsonOpts));
    }

    private sealed class LibraryFileDto
    {
        public List<GameEntry> Games { get; set; } = new();
        public List<CollectionEntry> Collections { get; set; } = new();
    }

    private static void ApplyImportedLibrary(LibraryService library, string incomingJson, PackageImportMode mode)
    {
        var incoming = JsonSerializer.Deserialize<LibraryFileDto>(incomingJson, JsonOpts);
        if (incoming == null)
            throw new InvalidDataException("library.json non valido nel pacchetto.");

        string libPath = Path.Combine(library.BaseDataDir, "library.json");
        if (mode == PackageImportMode.OverwriteAll || !File.Exists(libPath))
        {
            File.WriteAllText(libPath, incomingJson);
            return;
        }

        // Smart merge: add only games & collections not already present
        var existing = JsonSerializer.Deserialize<LibraryFileDto>(File.ReadAllText(libPath), JsonOpts) ?? new LibraryFileDto();
        var existingIds = new HashSet<string>(existing.Games.Select(g => g.Id), StringComparer.OrdinalIgnoreCase);
        var existingPaths = new HashSet<string>(existing.Games.Select(g => g.RomPath ?? ""), StringComparer.OrdinalIgnoreCase);

        foreach (var g in incoming.Games)
        {
            if (existingIds.Contains(g.Id)) continue;
            if (!string.IsNullOrWhiteSpace(g.RomPath) && existingPaths.Contains(g.RomPath)) continue;
            existing.Games.Add(g);
            existingIds.Add(g.Id);
            if (!string.IsNullOrWhiteSpace(g.RomPath)) existingPaths.Add(g.RomPath);
        }

        var existingCols = new HashSet<string>(existing.Collections.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var c in incoming.Collections)
        {
            if (!existingCols.Contains(c.Name))
            {
                existing.Collections.Add(c);
                existingCols.Add(c.Name);
            }
        }

        File.WriteAllText(libPath, JsonSerializer.Serialize(existing, JsonOpts));
    }

    private static PackageCategories ClassifyEntry(string normPath)
    {
        if (normPath.Equals("settings.json", StringComparison.OrdinalIgnoreCase))
            return PackageCategories.Settings;
        if (normPath.StartsWith("BIOS/", StringComparison.OrdinalIgnoreCase))
            return PackageCategories.Bios;
        if (normPath.StartsWith("Cores/", StringComparison.OrdinalIgnoreCase))
            return PackageCategories.Cores;
        if (normPath.StartsWith("Overlays/", StringComparison.OrdinalIgnoreCase))
            return PackageCategories.OverlaysAndBezels;
        if (normPath.Equals("library.json", StringComparison.OrdinalIgnoreCase) ||
            normPath.StartsWith("BoxArt/", StringComparison.OrdinalIgnoreCase) ||
            normPath.StartsWith("Manuals/", StringComparison.OrdinalIgnoreCase))
            return PackageCategories.LibraryAndCovers;
        if (normPath.StartsWith("Battery Saves/", StringComparison.OrdinalIgnoreCase) ||
            normPath.StartsWith("Save States/", StringComparison.OrdinalIgnoreCase) ||
            normPath.StartsWith("Screenshots/", StringComparison.OrdinalIgnoreCase))
            return PackageCategories.SavesAndMedia;
        if (normPath.StartsWith("Game Library/", StringComparison.OrdinalIgnoreCase))
            return PackageCategories.Roms;
        return PackageCategories.None;
    }

    private static void CollectDirFiles(
        string sourceDir,
        string entryPrefix,
        PackageCategories category,
        List<(string SourcePath, string EntryName, PackageCategories Category)> target,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
            return;

        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                continue;
            string rel = Path.GetRelativePath(sourceDir, file).Replace('\\', '/');
            target.Add((file, $"{entryPrefix}/{rel}", category));
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.1} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.2} MB";
        return $"{mb / 1024.0:0.2} GB";
    }
}
