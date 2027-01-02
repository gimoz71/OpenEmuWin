using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

/// <summary>
/// Centralizes portable filename sanitization, per-system BIOS taxonomy (<c>BIOS\&lt;systemId&gt;\</c>),
/// and automatic routing/migration of loose BIOS files and legacy directories.
/// </summary>
public static class DataTaxonomyService
{
    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly Dictionary<string, string> ExactBiosFileToSystem = new(StringComparer.OrdinalIgnoreCase)
    {
        // Atari 5200 / 8-bit
        ["5200.rom"] = "atari5200",
        ["ataribas.rom"] = "atari5200",
        ["atariosb.rom"] = "atari5200",
        ["atarixl.rom"] = "atari5200",

        // Atari Lynx
        ["lynxboot.img"] = "lynx",

        // Atari ST
        ["tos.img"] = "atarist",

        // ColecoVision
        ["colecovision.rom"] = "colecovision",

        // Intellivision
        ["exec.bin"] = "intellivision",
        ["grom.bin"] = "intellivision",
        ["ecs.bin"] = "intellivision",
        ["ivoice.bin"] = "intellivision",

        // Famicom Disk System
        ["disksys.rom"] = "fds",

        // SNES coprocessors / BS-X
        ["bs-x.bin"] = "snes",
        ["cx4.rom"] = "snes",
        ["dsp1.rom"] = "snes",
        ["dsp1b.rom"] = "snes",
        ["dsp2.rom"] = "snes",
        ["dsp3.rom"] = "snes",
        ["dsp4.rom"] = "snes",
        ["st010.bin"] = "snes",
        ["st011.bin"] = "snes",
        ["st018.bin"] = "snes",
        ["sdd1.bin"] = "snes",
        ["spc7110.bin"] = "snes",

        // Sega Mega-CD / Genesis
        ["bios_cd_e.bin"] = "genesis",
        ["bios_cd_j.bin"] = "genesis",
        ["bios_cd_u.bin"] = "genesis",
        ["eu_mcd1_9210.bin"] = "genesis",
        ["us_scd1_9210.bin"] = "genesis",
        ["jp_mcd1_9112.bin"] = "genesis",

        // Sega Saturn
        ["mpr-17933.bin"] = "saturn",
        ["sega_101.bin"] = "saturn",
        ["saturn_bios.bin"] = "saturn",

        // PC Engine / PC-FX
        ["syscard3.pce"] = "pce",
        ["syscard2.pce"] = "pce",
        ["syscard1.pce"] = "pce",
        ["gexpress.pce"] = "pce",
        ["pcfx.rom"] = "pcfx",

        // Odyssey2 / Videopac
        ["o2rom.bin"] = "odyssey2",
        ["c52.bin"] = "odyssey2",
        ["g7400.bin"] = "odyssey2",
        ["jopac.bin"] = "odyssey2",

        // GBA / NDS
        ["gba_bios.bin"] = "gba",
        ["bios7.bin"] = "nds",
        ["bios9.bin"] = "nds",
        ["firmware.bin"] = "nds",

        // PlayStation
        ["scph5500.bin"] = "psx",
        ["scph5501.bin"] = "psx",
        ["scph5502.bin"] = "psx",
        ["scph1001.bin"] = "psx",
        ["scph7001.bin"] = "psx",
        ["psxonpsp660.bin"] = "psx",

        // Arcade
        ["neogeo.zip"] = "arcade",
        ["pgm.zip"] = "arcade",
        ["skns.zip"] = "arcade",
        ["qsound.zip"] = "arcade",

        // ScummVM
        ["scummvm.ini"] = "scummvm",

        // Apple IIGS (MAME)
        ["apple2gs.zip"] = "apple2gs",
        ["votrsc01a.zip"] = "apple2gs",

        // Sharp X68000 (PX68k -> keropi\)
        ["iplrom.dat"] = "x68000",
        ["iplrom30.dat"] = "x68000",
        ["iplromco.dat"] = "x68000",
        ["iplromxv.dat"] = "x68000",
        ["cgrom.dat"] = "x68000",

        // Atari 800 / XL / XE & 5200 & Lynx
        ["atarixl.rom"] = "atari800",
        ["ataribas.rom"] = "atari800",
        ["atariosa.rom"] = "atari800",
        ["atariosb.rom"] = "atari800",
        ["5200.rom"] = "atari5200",
        ["lynxboot.img"] = "lynx"
    };

    private static readonly Dictionary<string, string> CoreSubdirToSystem = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PPSSPP"] = "psp",
        ["Machines"] = "msx",
        ["Databases"] = "msx",
        ["mame"] = "arcade",
        ["mame2003-plus"] = "arcade",
        ["fbneo"] = "arcade",
        ["Mupen64plus"] = "n64",
        ["vice"] = "c64",
        ["scummvm"] = "scummvm",
        ["keropi"] = "x68000"
    };

    /// <summary>
    /// Converts an arbitrary game/item title into a portable ASCII-safe filename stem
    /// using underscores (<c>_</c>) instead of spaces.
    /// </summary>
    public static string SanitizePortableName(string? raw, string fallback = "item", int maxLength = 96)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        // Decompose Unicode characters and strip combining diacritics for ASCII portability.
        string normalized = raw.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (char ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;

            if (ch <= 0x7F && (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_'))
            {
                sb.Append(ch);
            }
            else if (char.IsWhiteSpace(ch) || ch == '.' || ch == ':' || ch == '/' || ch == '\\' ||
                     ch == '*' || ch == '?' || ch == '"' || ch == '<' || ch == '>' || ch == '|' ||
                     ch == ',' || ch == ';' || ch == '&' || ch == '+' || ch == '(' || ch == ')' ||
                     ch == '[' || ch == ']')
            {
                sb.Append('_');
            }
        }

        string clean = Regex.Replace(sb.ToString(), @"_+", "_").Trim('_', '-', '.');
        if (string.IsNullOrEmpty(clean))
            clean = fallback;

        if (clean.Length > maxLength)
            clean = clean.Substring(0, maxLength).TrimEnd('_', '-', '.');

        if (string.IsNullOrEmpty(clean))
            clean = fallback;

        if (WindowsReservedNames.Contains(clean))
            clean = "_" + clean;

        return clean;
    }

    /// <summary>
    /// Returns the per-system BIOS directory (<c>BIOS\&lt;systemId&gt;</c>), creating it if requested.
    /// </summary>
    public static string GetSystemBiosDir(string systemBiosRoot, string? systemId, bool create = true)
    {
        string safeSys = string.IsNullOrWhiteSpace(systemId) ? "shared" : SanitizePortableName(systemId.ToLowerInvariant(), "shared", 48);
        string dir = Path.Combine(systemBiosRoot, safeSys);
        if (create)
            Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// Resolves a BIOS filename by checking <c>BIOS\&lt;systemId&gt;\&lt;fileName&gt;</c> first,
    /// falling back to <c>BIOS\&lt;fileName&gt;</c> if not yet migrated.
    /// </summary>
    public static string ResolveBiosFilePath(string systemBiosRoot, string systemId, string fileName)
    {
        string perSystem = Path.Combine(GetSystemBiosDir(systemBiosRoot, systemId, create: false), fileName);
        if (File.Exists(perSystem))
            return perSystem;

        string rootPath = Path.Combine(systemBiosRoot, fileName);
        if (File.Exists(rootPath))
            return rootPath;

        return perSystem;
    }

    /// <summary>
    /// Checks whether a required BIOS file exists in either <c>BIOS\&lt;systemId&gt;\</c> or <c>BIOS\</c> root.
    /// </summary>
    public static bool BiosFileExists(string systemBiosRoot, string systemId, string fileName)
    {
        string sysDir = GetSystemBiosDir(systemBiosRoot, systemId, create: false);
        string perSystem = Path.Combine(sysDir, fileName);
        if (File.Exists(perSystem))
            return true;

        // If BIOS expects a subfolder (e.g. "keropi\iplrom.dat" for X68000) and the user dropped the flat file
        // directly into BIOS\<systemId>\ or BIOS\, auto-mirror it into the expected subfolder so the core finds it.
        string flatName = Path.GetFileName(fileName);
        if (!string.Equals(flatName, fileName, StringComparison.OrdinalIgnoreCase))
        {
            string flatInSys = Path.Combine(sysDir, flatName);
            string flatInRoot = Path.Combine(systemBiosRoot, flatName);
            string? foundFlat = File.Exists(flatInSys) ? flatInSys : (File.Exists(flatInRoot) ? flatInRoot : null);
            if (foundFlat != null)
            {
                try
                {
                    string? parentDir = Path.GetDirectoryName(perSystem);
                    if (!string.IsNullOrEmpty(parentDir))
                        Directory.CreateDirectory(parentDir);
                    File.Copy(foundFlat, perSystem, overwrite: false);
                    return true;
                }
                catch { }
            }
        }

        // Atari 800 shares ROMs with Atari 5200 (atarixl.rom, ataribas.rom, atariosb.rom)
        if (string.Equals(systemId, "atari800", StringComparison.OrdinalIgnoreCase))
        {
            string from5200 = Path.Combine(GetSystemBiosDir(systemBiosRoot, "atari5200", create: false), flatName);
            if (File.Exists(from5200))
            {
                try
                {
                    Directory.CreateDirectory(sysDir);
                    File.Copy(from5200, perSystem, overwrite: false);
                    return true;
                }
                catch { }
            }
        }

        return File.Exists(Path.Combine(systemBiosRoot, fileName));
    }

    /// <summary>
    /// Infers the target <c>systemId</c> for a loose BIOS file in <c>BIOS\</c> root, or null if unknown.
    /// </summary>
    public static string? InferSystemForBiosFile(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        if (ExactBiosFileToSystem.TryGetValue(fileName, out var mapped))
            return mapped;

        string lower = fileName.ToLowerInvariant();
        if (lower.StartsWith("kick", StringComparison.Ordinal) &&
            (lower.Contains(".a500") || lower.Contains(".a600") || lower.Contains(".a1200") ||
             lower.Contains(".a4000") || lower.Contains(".cd32") || lower.EndsWith(".rom", StringComparison.Ordinal)))
            return "amiga";

        if (lower.StartsWith("scph", StringComparison.Ordinal) && lower.EndsWith(".bin", StringComparison.Ordinal))
            return "psx";

        if ((lower.StartsWith("tos", StringComparison.Ordinal) || lower.StartsWith("etos", StringComparison.Ordinal)) &&
            lower.EndsWith(".img", StringComparison.Ordinal))
            return "atarist";

        if (lower.StartsWith("bs-x", StringComparison.Ordinal))
            return "snes";

        if (lower.StartsWith("bios_cd_", StringComparison.Ordinal) && lower.EndsWith(".bin", StringComparison.Ordinal))
            return "segacd";

        // Fallback: check RequiredBios of all registered ConsoleSystems
        foreach (var sys in OpenEmuWin.Models.ConsoleSystem.AllSystems)
        {
            if (sys.RequiredBios == null || sys.RequiredBios.Length == 0) continue;
            foreach (string req in sys.RequiredBios)
            {
                if (string.Equals(Path.GetFileName(req), fileName, StringComparison.OrdinalIgnoreCase))
                    return sys.Id;
            }
        }

        return null;
    }

    public sealed record BiosInstallResult(bool Installed, string FileName, string? SystemId, string? TargetPath, string? ErrorReason);

    /// <summary>
    /// Validates and installs a user-supplied BIOS file into the appropriate <c>BIOS\&lt;systemId&gt;\</c>
    /// (including required subfolders such as <c>keropi\</c> for Sharp X68000).
    /// </summary>
    public static BiosInstallResult InstallBiosFile(string systemBiosRoot, string sourceFilePath)
    {
        string rawName = Path.GetFileName(sourceFilePath);
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return new BiosInstallResult(false, rawName, null, null, "File non trovato");

        // Automatically strip browser duplicate suffixes like "apple2gs (1).zip" -> "apple2gs.zip"
        string stem = Path.GetFileNameWithoutExtension(rawName);
        string ext = Path.GetExtension(rawName);
        string cleanStem = Regex.Replace(stem, @"\s*\(\d+\)$", "").Trim();
        string fileName = string.IsNullOrEmpty(cleanStem) ? rawName : cleanStem + ext;

        string? systemId = InferSystemForBiosFile(rawName) ?? InferSystemForBiosFile(fileName);
        if (string.IsNullOrEmpty(systemId))
            return new BiosInstallResult(false, rawName, null, null, "Non riconosciuto come BIOS noto");
        if (InferSystemForBiosFile(rawName) != null)
            fileName = rawName;

        // Guard against accidentally saved HTML pages (e.g. GitHub blob page instead of Raw download)
        try
        {
            byte[] head = new byte[32];
            using (var fs = File.OpenRead(sourceFilePath))
            {
                int read = fs.Read(head, 0, head.Length);
                if (read == 0)
                    return new BiosInstallResult(false, fileName, systemId, null, "File vuoto");
                string ascii = Encoding.ASCII.GetString(head, 0, read).TrimStart();
                if (ascii.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) ||
                    ascii.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
                    return new BiosInstallResult(false, fileName, systemId, null, "Sembra una pagina HTML, non un file binario (usa Download Raw)");
            }
        }
        catch (Exception ex)
        {
            return new BiosInstallResult(false, fileName, systemId, null, ex.Message);
        }

        string sysDir = GetSystemBiosDir(systemBiosRoot, systemId, create: true);
        string subDir = string.Equals(systemId, "x68000", StringComparison.OrdinalIgnoreCase) ? "keropi" : "";
        string targetDir = string.IsNullOrEmpty(subDir) ? sysDir : Path.Combine(sysDir, subDir);
        Directory.CreateDirectory(targetDir);
        string targetPath = Path.Combine(targetDir, fileName);

        try
        {
            if (!string.Equals(Path.GetFullPath(sourceFilePath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
                File.Copy(sourceFilePath, targetPath, overwrite: true);

            return new BiosInstallResult(true, fileName, systemId, targetPath, null);
        }
        catch (Exception ex)
        {
            return new BiosInstallResult(false, fileName, systemId, null, ex.Message);
        }
    }

    /// <summary>
    /// Automatically routes known loose BIOS files and core asset/config subdirectories
    /// from <c>BIOS\</c> root into <c>BIOS\&lt;systemId&gt;\</c>.
    /// Safe and idempotent: never overwrites existing newer targets.
    /// </summary>
    public static int OrganizeBiosDirectory(string systemBiosRoot)
    {
        if (string.IsNullOrWhiteSpace(systemBiosRoot) || !Directory.Exists(systemBiosRoot))
            return 0;

        int moved = 0;

        // 1. Route known loose BIOS files in BIOS\ root
        foreach (string filePath in Directory.EnumerateFiles(systemBiosRoot))
        {
            string name = Path.GetFileName(filePath);
            if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                continue;

            string? systemId = InferSystemForBiosFile(name);
            if (string.IsNullOrEmpty(systemId))
                continue;

            string targetDir = GetSystemBiosDir(systemBiosRoot, systemId, create: true);
            string targetPath = Path.Combine(targetDir, name);
            try
            {
                if (!File.Exists(targetPath))
                {
                    File.Move(filePath, targetPath);
                    moved++;
                }
                else
                {
                    // Duplicate already exists in target subfolder; remove redundant root copy if identical size
                    var srcInfo = new FileInfo(filePath);
                    var dstInfo = new FileInfo(targetPath);
                    if (srcInfo.Length == dstInfo.Length)
                        File.Delete(filePath);
                }
            }
            catch { }
        }

        // 2. Route known core asset/config subdirectories in BIOS\ root
        foreach (var kv in CoreSubdirToSystem)
        {
            string srcDir = Path.Combine(systemBiosRoot, kv.Key);
            if (!Directory.Exists(srcDir))
                continue;

            string targetSystemDir = GetSystemBiosDir(systemBiosRoot, kv.Value, create: true);
            string dstDir = Path.Combine(targetSystemDir, kv.Key);
            try
            {
                if (!Directory.Exists(dstDir))
                {
                    Directory.Move(srcDir, dstDir);
                    moved++;
                }
                else
                {
                    moved += MergeDirectory(srcDir, dstDir);
                }
            }
            catch { }
        }

        return moved;
    }

    /// <summary>
    /// Allocates a unique portable file path inside <paramref name="directory"/>:
    /// <c>&lt;stem&gt;&lt;suffix&gt;&lt;ext&gt;</c>, or <c>&lt;stem&gt;_2&lt;suffix&gt;&lt;ext&gt;</c>, etc.
    /// If <paramref name="currentOwnedPath"/> already matches one of the candidates, it is reused.
    /// </summary>
    public static string AllocateUniqueFilePath(
        string directory,
        string rawTitle,
        string extension,
        string suffix = "",
        string? currentOwnedPath = null)
    {
        Directory.CreateDirectory(directory);
        string ext = string.IsNullOrWhiteSpace(extension) ? ".png" : extension;
        if (!ext.StartsWith('.')) ext = "." + ext;

        string stem = SanitizePortableName(rawTitle, "game");
        string? ownedNorm = null;
        if (!string.IsNullOrWhiteSpace(currentOwnedPath))
        {
            try { ownedNorm = Path.GetFullPath(currentOwnedPath); } catch { }
        }

        for (int index = 1; index < 1000; index++)
        {
            string counter = index == 1 ? "" : $"_{index}";
            string candidate = Path.Combine(directory, $"{stem}{counter}{suffix}{ext}");
            if (!File.Exists(candidate))
                return candidate;

            if (ownedNorm != null)
            {
                try
                {
                    if (string.Equals(Path.GetFullPath(candidate), ownedNorm, StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }
                catch { }
            }
        }

        return Path.Combine(directory, $"{stem}_{Guid.NewGuid().ToString("N").Substring(0, 6)}{suffix}{ext}");
    }

    private static int MergeDirectory(string sourceDir, string destDir)
    {
        int count = 0;
        Directory.CreateDirectory(destDir);

        foreach (string file in Directory.EnumerateFiles(sourceDir))
        {
            string name = Path.GetFileName(file);
            string dst = Path.Combine(destDir, name);
            try
            {
                if (!File.Exists(dst))
                {
                    File.Move(file, dst);
                    count++;
                }
                else
                {
                    File.Delete(file);
                }
            }
            catch { }
        }

        foreach (string sub in Directory.EnumerateDirectories(sourceDir))
        {
            string name = Path.GetFileName(sub);
            string dstSub = Path.Combine(destDir, name);
            count += MergeDirectory(sub, dstSub);
        }

        try
        {
            if (!Directory.EnumerateFileSystemEntries(sourceDir).Any())
                Directory.Delete(sourceDir, recursive: false);
        }
        catch { }

        return count;
    }

    private static string SanitizeWindowsFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '-' : c);
        return sb.ToString().Trim();
    }

    /// <summary>
    /// Migrates legacy GUID-named BoxArt, Overlays, GameInfo media, and residual <c>Saves\</c>
    /// into the portable per-system underscore-separated taxonomy. Safe and idempotent.
    /// </summary>
    public static bool MigrateLegacyDataLayout(
        string baseDataDir,
        string batterySavesDir,
        IReadOnlyList<GameEntry> games,
        AppSettings settings)
    {
        bool libraryChanged = false;

        // 1. Consolidate legacy Saves\ -> Battery Saves\
        string legacySavesDir = Path.Combine(baseDataDir, "Saves");
        if (Directory.Exists(legacySavesDir))
        {
            try
            {
                MergeDirectory(legacySavesDir, batterySavesDir);
            }
            catch { }
        }

        string boxArtRoot = Path.Combine(baseDataDir, "BoxArt");
        string overlaysRoot = Path.Combine(baseDataDir, "Overlays");
        string gameInfoDir = Path.Combine(baseDataDir, "Cache", "GameInfo");
        string gameInfoMediaRoot = Path.Combine(gameInfoDir, "media");

        string boxArtRootNorm = "";
        try { boxArtRootNorm = Path.GetFullPath(boxArtRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); } catch { }

        foreach (var game in games)
        {
            string sysFolder = SanitizePortableName(game.SystemId.ToLowerInvariant(), "unknown", 48);

            // 2. Migrate BoxArt\<guid>[_custom].ext -> BoxArt\<systemId>\<Title>[_custom].ext
            if (!string.IsNullOrWhiteSpace(game.CoverArtPath) && File.Exists(game.CoverArtPath) && Directory.Exists(boxArtRoot))
            {
                try
                {
                    string fullCover = Path.GetFullPath(game.CoverArtPath);
                    string? parentDir = Path.GetDirectoryName(fullCover)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string fileName = Path.GetFileName(fullCover);

                    bool isLegacyFlat = string.Equals(parentDir, boxArtRootNorm, StringComparison.OrdinalIgnoreCase);
                    bool isGuidNamed = fileName.StartsWith(game.Id, StringComparison.OrdinalIgnoreCase);
                    if (isLegacyFlat || isGuidNamed)
                    {
                        string ext = Path.GetExtension(fullCover);
                        if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
                        bool isCustom = Path.GetFileNameWithoutExtension(fullCover)
                            .EndsWith("_custom", StringComparison.OrdinalIgnoreCase);
                        string targetDir = Path.Combine(boxArtRoot, sysFolder);
                        string targetPath = AllocateUniqueFilePath(
                            targetDir,
                            game.Title,
                            ext,
                            suffix: isCustom ? "_custom" : "",
                            currentOwnedPath: fullCover);

                        if (!string.Equals(fullCover, Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
                        {
                            File.Move(fullCover, targetPath);
                            game.CoverArtPath = targetPath;
                            libraryChanged = true;
                        }
                    }
                }
                catch { }
            }

            // 3. Migrate Overlays\<systemId>\<guid>.png -> Overlays\<systemId>\<Title>.png
            string sysOverlayDir = Path.Combine(overlaysRoot, game.SystemId);
            if (Directory.Exists(sysOverlayDir))
            {
                string legacyOv = Path.Combine(sysOverlayDir, $"{game.Id}.png");
                if (File.Exists(legacyOv))
                {
                    try
                    {
                        string targetOv = AllocateUniqueFilePath(sysOverlayDir, game.Title, ".png", currentOwnedPath: legacyOv);
                        if (!string.Equals(Path.GetFullPath(legacyOv), Path.GetFullPath(targetOv), StringComparison.OrdinalIgnoreCase))
                            File.Move(legacyOv, targetOv);
                    }
                    catch { }
                }

                if (settings.GameCustomOverlays.TryGetValue(game.Id, out string? customOv) &&
                    !string.IsNullOrWhiteSpace(customOv) &&
                    File.Exists(customOv))
                {
                    try
                    {
                        string fullCustom = Path.GetFullPath(customOv);
                        if (Path.GetFileName(fullCustom).StartsWith(game.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            string ext = Path.GetExtension(fullCustom);
                            if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
                            string targetCustom = AllocateUniqueFilePath(sysOverlayDir, game.Title, ext, suffix: "_custom", currentOwnedPath: fullCustom);
                            if (!string.Equals(fullCustom, Path.GetFullPath(targetCustom), StringComparison.OrdinalIgnoreCase))
                            {
                                File.Move(fullCustom, targetCustom);
                                settings.GameCustomOverlays[game.Id] = targetCustom;
                                libraryChanged = true;
                            }
                        }
                    }
                    catch { }
                }
            }

            // 4. Migrate Cache\GameInfo\media\<guid>_N_label.ext -> Cache\GameInfo\media\<systemId>\<Title>_N_label.ext
            string cacheJsonPath = Path.Combine(gameInfoDir, $"{game.Id}.json");
            if (File.Exists(cacheJsonPath) && Directory.Exists(gameInfoMediaRoot))
            {
                try
                {
                    string jsonText = File.ReadAllText(cacheJsonPath);
                    var node = System.Text.Json.Nodes.JsonNode.Parse(jsonText);
                    var screenshots = node?["Screenshots"]?.AsArray();
                    if (screenshots != null && screenshots.Count > 0)
                    {
                        bool jsonDirty = false;
                        string targetMediaSysDir = Path.Combine(gameInfoMediaRoot, sysFolder);
                        for (int i = 0; i < screenshots.Count; i++)
                        {
                            var item = screenshots[i]?.AsObject();
                            string? localPath = item?["LocalPath"]?.GetValue<string>();
                            if (string.IsNullOrWhiteSpace(localPath)) continue;

                            string srcFile = Path.IsPathRooted(localPath)
                                ? localPath
                                : Path.Combine(gameInfoMediaRoot, localPath);
                            if (!File.Exists(srcFile))
                            {
                                string flatCandidate = Path.Combine(gameInfoMediaRoot, Path.GetFileName(localPath));
                                if (File.Exists(flatCandidate))
                                    srcFile = flatCandidate;
                                else
                                    continue;
                            }

                            string srcName = Path.GetFileName(srcFile);
                            if (!srcName.StartsWith(game.Id + "_", StringComparison.OrdinalIgnoreCase))
                                continue;

                            string ext = Path.GetExtension(srcFile);
                            if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
                            string labelRaw = item?["Label"]?.GetValue<string>() ?? "img";
                            string safeLabel = Regex.Replace(labelRaw.ToLowerInvariant(), @"[^a-z0-9]", "");
                            if (string.IsNullOrEmpty(safeLabel)) safeLabel = "img";

                            string dstFile = AllocateUniqueFilePath(
                                targetMediaSysDir,
                                game.Title,
                                ext,
                                suffix: $"_{i + 1}_{safeLabel}",
                                currentOwnedPath: srcFile);

                            if (!string.Equals(Path.GetFullPath(srcFile), Path.GetFullPath(dstFile), StringComparison.OrdinalIgnoreCase))
                            {
                                File.Move(srcFile, dstFile);
                                item!["LocalPath"] = Path.Combine(sysFolder, Path.GetFileName(dstFile));
                                jsonDirty = true;
                            }
                        }

                        if (jsonDirty && node != null)
                        {
                            File.WriteAllText(cacheJsonPath, node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                        }
                    }
                }
                catch { }
            }
        }

        // 5. Clean up any unreferenced legacy GUID-named orphan files in BoxArt\ or Cache\GameInfo\media\ root
        var referencedCovers = new HashSet<string>(
            games.Where(g => !string.IsNullOrWhiteSpace(g.CoverArtPath))
                 .Select(g =>
                 {
                     try { return Path.GetFullPath(g.CoverArtPath!); }
                     catch { return g.CoverArtPath!; }
                 }),
            StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(boxArtRoot))
        {
            foreach (string file in Directory.EnumerateFiles(boxArtRoot))
            {
                string stem = Path.GetFileNameWithoutExtension(file);
                if (Regex.IsMatch(stem, @"^[0-9a-f]{32}(_custom)?$", RegexOptions.IgnoreCase))
                {
                    try
                    {
                        if (!referencedCovers.Contains(Path.GetFullPath(file)))
                            File.Delete(file);
                    }
                    catch { }
                }
            }
        }

        if (Directory.Exists(gameInfoMediaRoot))
        {
            foreach (string file in Directory.EnumerateFiles(gameInfoMediaRoot))
            {
                string name = Path.GetFileName(file);
                if (Regex.IsMatch(name, @"^[0-9a-f]{32}_", RegexOptions.IgnoreCase))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }

        // 6. Clean macOS junk files (._*, .DS_Store, __MACOSX) in Game Library\
        string romsDir = Path.Combine(baseDataDir, "Game Library");
        if (Directory.Exists(romsDir))
        {
            try
            {
                foreach (string macDir in Directory.EnumerateDirectories(romsDir, "__MACOSX", SearchOption.AllDirectories).ToList())
                {
                    try { Directory.Delete(macDir, recursive: true); } catch { }
                }

                foreach (string file in Directory.EnumerateFiles(romsDir, "*", SearchOption.AllDirectories).ToList())
                {
                    string name = Path.GetFileName(file);
                    if (name.StartsWith("._", StringComparison.Ordinal) ||
                        name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            catch { }

            // 7. Consolidate legacy Game Library\_extracted\<systemId>\<arcBase>\ into Game Library\<SystemName>\
            string extractedRoot = Path.Combine(romsDir, "_extracted");
            if (Directory.Exists(extractedRoot))
            {
                string extractedNorm = Path.GetFullPath(extractedRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                foreach (var game in games)
                {
                    if (string.IsNullOrWhiteSpace(game.RomPath) || !File.Exists(game.RomPath))
                        continue;

                    try
                    {
                        string fullRom = Path.GetFullPath(game.RomPath);
                        if (!fullRom.StartsWith(extractedNorm, StringComparison.OrdinalIgnoreCase))
                            continue;

                        var sys = ConsoleSystem.GetById(game.SystemId);
                        string sysFolderName = SanitizeWindowsFolderName(sys?.Name ?? game.SystemId);
                        string targetSysDir = Path.Combine(romsDir, sysFolderName);
                        Directory.CreateDirectory(targetSysDir);

                        string? srcDir = Path.GetDirectoryName(fullRom);
                        int siblingCount = srcDir != null && Directory.Exists(srcDir)
                            ? Directory.EnumerateFiles(srcDir).Count()
                            : 1;

                        if (siblingCount <= 1 || srcDir == null)
                        {
                            string fileName = Path.GetFileName(fullRom);
                            string dstPath = Path.Combine(targetSysDir, fileName);
                            if (File.Exists(dstPath) && !string.Equals(fullRom, Path.GetFullPath(dstPath), StringComparison.OrdinalIgnoreCase))
                            {
                                string stem = Path.GetFileNameWithoutExtension(fileName);
                                string ext = Path.GetExtension(fileName);
                                dstPath = AllocateUniqueFilePath(targetSysDir, stem, ext);
                            }

                            if (!File.Exists(dstPath))
                                File.Move(fullRom, dstPath);
                            else if (!string.Equals(fullRom, Path.GetFullPath(dstPath), StringComparison.OrdinalIgnoreCase))
                                File.Delete(fullRom);

                            game.RomPath = dstPath;
                            libraryChanged = true;
                        }
                        else
                        {
                            string arcFolderName = Path.GetFileName(srcDir);
                            string dstSubDir = Path.Combine(targetSysDir, arcFolderName);
                            if (!Directory.Exists(dstSubDir))
                                Directory.Move(srcDir, dstSubDir);
                            else
                                MergeDirectory(srcDir, dstSubDir);

                            game.RomPath = Path.Combine(dstSubDir, Path.GetFileName(fullRom));
                            libraryChanged = true;
                        }
                    }
                    catch { }
                }

                // Remove any remaining empty or orphaned subdirectories inside _extracted
                try
                {
                    var referencedRoms = new HashSet<string>(
                        games.Where(g => !string.IsNullOrWhiteSpace(g.RomPath))
                             .Select(g => { try { return Path.GetFullPath(g.RomPath); } catch { return g.RomPath; } }),
                        StringComparer.OrdinalIgnoreCase);

                    foreach (string dir in Directory.EnumerateDirectories(extractedRoot, "*", SearchOption.AllDirectories)
                                 .OrderByDescending(d => d.Length).ToList())
                    {
                        bool hasReferenced = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                            .Any(f => { try { return referencedRoms.Contains(Path.GetFullPath(f)); } catch { return false; } });
                        if (!hasReferenced)
                        {
                            try { Directory.Delete(dir, recursive: true); } catch { }
                        }
                    }

                    if (!Directory.EnumerateFileSystemEntries(extractedRoot).Any())
                        Directory.Delete(extractedRoot, recursive: false);
                }
                catch { }
            }
        }

        return libraryChanged;
    }
}
