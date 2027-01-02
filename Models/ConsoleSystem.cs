using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OpenEmuWin.Models;

public enum VideoFilterMode
{
    NearestPixel = 0,
    SmoothBilinear = 1,
    CrtScanlines = 2,
    LcdGrid = 3,
    CrtArcade = 4,
    CrtRfAntenna = 5,
    Bicubic = 6,
    LedVisor = 7
}

public enum VectorDisplayStyle
{
    VectorCrtP4 = 0,
    VectorCrtGreen = 1,
    VectorCrtAmber = 2,
    VectorClean = 3,
    VectorCrtColor = 4
}

public enum ArcadeVectorKind
{
    None = 0,
    Monochrome = 1,
    Color = 2
}

public sealed class EmulatorCoreInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string DllName { get; init; } = "";
    public string DownloadFile { get; init; } = "";
    public string Description { get; init; } = "";
    public Dictionary<string, string> CoreOptions { get; init; } = new();
    public string DownloadUrl => $"https://buildbot.libretro.com/nightly/windows/x86_64/latest/{DownloadFile}";
}

public class ConsoleSystem
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string ShortName { get; init; } = "";
    public string Manufacturer { get; init; } = "";
    public string CoreName { get; init; } = "";
    public string CoreDllName { get; init; } = "";
    public string CoreDownloadFile { get; init; } = "";
    public string ThumbnailSystemName { get; init; } = "";
    public string AccentColor { get; init; } = "#2B7DE9";
    public string IconGlyph { get; init; } = "🎮";
    public string[] Extensions { get; init; } = System.Array.Empty<string>();
    public double AspectRatio { get; init; } = 4.0 / 3.0;
    public double BoxAspectRatio { get; init; } = 0.72;
    public bool EnabledByDefault { get; init; } = true;
    public string ControllerStyle { get; init; } = "snes"; // nes, snes, gba, gb, genesis, psx, nds, atari

    /// <summary>Extra folder names (normalized) that identify this system, e.g. "n64", "mame".</summary>
    public string[] Hints { get; init; } = System.Array.Empty<string>();
    /// <summary>The archive (.zip) is the ROM itself (arcade romsets) and must not be extracted.</summary>
    public bool KeepArchive { get; init; }
    /// <summary>BIOS files that must be present in the BIOS folder.</summary>
    public string[] RequiredBios { get; init; } = System.Array.Empty<string>();
    /// <summary>If set, the system can be imported but not launched yet (reason shown to user).</summary>
    public string? UnsupportedReason { get; init; }
    /// <summary>Core option values answered to GET_VARIABLE.</summary>
    public Dictionary<string, string> CoreOptions { get; init; } = new();
    /// <summary>True for vector-monitor consoles like Vectrex (uses isotropic vector CRT shader instead of raster scanlines).</summary>
    public bool IsVectorDisplay { get; init; }
    /// <summary>True for Home Computers / Retro PCs (grouped separately in sidebar, enables PC Keyboard & Mouse HUD controls).</summary>
    public bool IsHomeComputer { get; init; }
    /// <summary>True if desktop mouse capture should be enabled by default (MS-DOS, Amiga, ScummVM).</summary>
    public bool SupportsDesktopMouse { get; init; }
    /// <summary>Hardware-authentic default video filter for this console (home CRT TV by default, LCD for handhelds, Arcade PVM for arcade).</summary>
    public VideoFilterMode DefaultVideoFilter { get; init; } = VideoFilterMode.CrtScanlines;
    /// <summary>Human-readable description of the native display and default filter for UI hints.</summary>
    public string NativeDisplayLabel => IsVectorDisplay
        ? "Display nativo: Monitor vettoriale CRT (predefinito: Vector CRT P4)"
        : DefaultVideoFilter switch
        {
            VideoFilterMode.LcdGrid => "Display nativo: LCD portatile integrato (predefinito: LCD Portatile)",
            VideoFilterMode.CrtArcade => "Display nativo: Monitor Arcade CRT (predefinito: CRT Arcade PVM)",
            VideoFilterMode.CrtRfAntenna => "Display nativo: TV CRT via cavo Antenna RF (predefinito: CRT Antenna RF)",
            VideoFilterMode.LedVisor => "Display nativo: Visore LED 224p (predefinito: Visore LED)",
            VideoFilterMode.NearestPixel => "Display nativo: Pixel nativi (predefinito: Pixel Perfetto)",
            VideoFilterMode.SmoothBilinear => "Display nativo: Progressivo / Alta risoluzione (predefinito: Sharp Bilinear)",
            _ => "Display nativo: TV CRT (predefinito: CRT Trinitron)"
        };
    /// <summary>GitHub libretro-thumbnails repository names (in priority order).</summary>
    public string[] ThumbnailRepos { get; init; } = System.Array.Empty<string>();
    /// <summary>No-Intro DAT filename in libretro-database/metadat/no-intro (without .dat).</summary>
    public string? NoIntroDatName { get; init; }
    /// <summary>Optional OpenVGDB SYSTEMS.systemShortName / name hint.</summary>
    public string[] OpenVgdbSystemNames { get; init; } = System.Array.Empty<string>();
    /// <summary>Alternative Libretro cores selectable by the user (e.g. MAME 2003-Plus, MAME Current, FBNeo).</summary>
    public List<EmulatorCoreInfo> AvailableCores { get; init; } = new();
    /// <summary>Optional system assets archive URL and relative verification file inside BIOS dir (e.g. PPSSPP.zip).</summary>
    public string? CoreAssetsUrl { get; init; }
    public string? CoreAssetsCheckPath { get; init; }

    public EmulatorCoreInfo GetEffectiveCore(AppSettings? settings, string? gameId = null)
    {
        if (AvailableCores.Count == 0)
        {
            return new EmulatorCoreInfo
            {
                Id = $"{Id}_default",
                Name = CoreName,
                DllName = CoreDllName,
                DownloadFile = CoreDownloadFile,
                CoreOptions = CoreOptions
            };
        }

        if (!string.IsNullOrEmpty(gameId) &&
            settings?.GameCoreOverrides != null &&
            settings.GameCoreOverrides.TryGetValue(gameId, out var gameCoreId))
        {
            var gameMatch = AvailableCores.FirstOrDefault(c =>
                string.Equals(c.Id, gameCoreId, System.StringComparison.OrdinalIgnoreCase));
            if (gameMatch != null) return gameMatch;
        }

        if (settings?.SelectedCores != null &&
            settings.SelectedCores.TryGetValue(Id, out var selectedId))
        {
            var match = AvailableCores.FirstOrDefault(c =>
                string.Equals(c.Id, selectedId, System.StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
        }

        return AvailableCores[0];
    }

    private static readonly HashSet<string> AmbiguousExtensions = new() { ".bin", ".zip", ".7z", ".rom", ".iso", ".cue", ".chd", ".m3u", ".ccd", ".img", ".pbp" };

    private static string Norm(string s) =>
        new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    public bool MatchesFolderName(string segment)
    {
        var n = Norm(segment);
        if (n.Length == 0) return false;
        return n == Norm(Name) || n == Norm(ShortName) || n == Id || Hints.Any(h => Norm(h) == n);
    }

    /// <summary>Finds the system whose name matches any folder in the path (deepest folder first).</summary>
    public static ConsoleSystem? FromFolderPath(string? filePathOrDir)
    {
        if (string.IsNullOrEmpty(filePathOrDir)) return null;
        var dir = System.IO.Path.HasExtension(filePathOrDir) ? System.IO.Path.GetDirectoryName(filePathOrDir) : filePathOrDir;
        while (!string.IsNullOrEmpty(dir))
        {
            var seg = System.IO.Path.GetFileName(dir);
            var hit = AllSystems.FirstOrDefault(s => s.MatchesFolderName(seg));
            if (hit != null) return hit;
            dir = System.IO.Path.GetDirectoryName(dir);
        }
        return null;
    }

    /// <summary>Detects the system from the file extension, falling back to the folder name for ambiguous ones (.bin, .zip...).</summary>
    public static ConsoleSystem? Detect(string path)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return DetectExt(ext, path);
    }

    public static ConsoleSystem? DetectExt(string ext, string contextPath)
    {
        ext = ext.ToLowerInvariant();
        if (!AmbiguousExtensions.Contains(ext))
            return AllSystems.FirstOrDefault(s => s.Extensions.Contains(ext));

        var byFolder = FromFolderPath(contextPath);
        if (byFolder != null && (byFolder.Extensions.Contains(ext) || ext is ".zip" or ".7z"))
            return byFolder;

        if (ext == ".iso")
            return DetectIsoFile(contextPath);

        if (ext == ".cue")
        {
            var cueSys = DetectCueTargetSystem(contextPath);
            if (cueSys != null) return cueSys;
            return GetById("psx");
        }
        return null;
    }

    private static ConsoleSystem? DetectCueTargetSystem(string cuePath)
    {
        try
        {
            if (!File.Exists(cuePath)) return null;
            string? dir = Path.GetDirectoryName(cuePath);
            if (string.IsNullOrEmpty(dir)) return null;
            foreach (var line in File.ReadLines(cuePath).Take(12))
            {
                var trimmed = line.Trim();
                if (!trimmed.StartsWith("FILE ", StringComparison.OrdinalIgnoreCase)) continue;
                int q1 = trimmed.IndexOf('"');
                int q2 = q1 >= 0 ? trimmed.IndexOf('"', q1 + 1) : -1;
                string trackName = q2 > q1 ? trimmed.Substring(q1 + 1, q2 - q1 - 1) : "";
                if (!string.IsNullOrEmpty(trackName))
                {
                    string trackPath = Path.Combine(dir, trackName);
                    var hit = DetectIsoFile(trackPath);
                    if (hit != null) return hit;
                }
                break;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Inspects disc headers / volume descriptors to distinguish GameCube, Saturn, Sega CD, PC-FX, PCE-CD, PSP and PS1 images.</summary>
    public static ConsoleSystem? DetectIsoBytes(ReadOnlySpan<byte> header)
    {
        // Nintendo GameCube disc magic word 0xC2 0x33 0x9F 0x3D at offset 0x1C
        if (header.Length >= 0x20 && header[0x1C] == 0xC2 && header[0x1D] == 0x33 &&
            header[0x1E] == 0x9F && header[0x1F] == 0x3D)
            return GetById("gc");

        static bool MatchPvdAt(ReadOnlySpan<byte> span, int offset, out string sysId)
        {
            sysId = "";
            if (offset < 0 || span.Length < offset + 40) return false;
            if (span[offset] != 0x01 || span[offset + 1] != (byte)'C' || span[offset + 2] != (byte)'D' ||
                span[offset + 3] != (byte)'0' || span[offset + 4] != (byte)'0' || span[offset + 5] != (byte)'1')
                return false;
            sysId = Encoding.ASCII.GetString(span.Slice(offset + 8, 32));
            return true;
        }

        // Standard 2048-byte sector PVD (sector 16 = 0x8000) and raw 2352-byte CD PVD (Mode 2 = 0x9318, Mode 1 = 0x9310)
        int[] pvdOffsets = { 0x8000, 0x9318, 0x9310 };
        foreach (int off in pvdOffsets)
        {
            if (MatchPvdAt(header, off, out var sysId))
            {
                if (sysId.Contains("PSP GAME", StringComparison.OrdinalIgnoreCase))
                    return GetById("psp");
                if (sysId.Contains("PLAYSTATION", StringComparison.OrdinalIgnoreCase))
                    return GetById("psx");
            }
        }

        // Fallback ASCII signature scan in header (covers IP.BIN / sector 0 headers)
        string text = Encoding.ASCII.GetString(header);
        if (text.Contains("SEGA SEGASATURN", StringComparison.OrdinalIgnoreCase))
            return GetById("saturn");
        if (text.Contains("SEGADISCSYSTEM", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("SEGABOOTDISC", StringComparison.OrdinalIgnoreCase))
            return GetById("segacd");
        if (text.Contains("PC-FX:Hu_CD-ROM", StringComparison.OrdinalIgnoreCase))
            return GetById("pcfx");
        if (text.Contains("PC Engine CD-ROM", StringComparison.OrdinalIgnoreCase))
            return GetById("pcecd");
        if (text.Contains("PSP GAME", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("UMD_DATA.BIN", StringComparison.OrdinalIgnoreCase))
            return GetById("psp");
        if (text.Contains("PLAYSTATION", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Licensed by Sony Computer Entertainment", StringComparison.OrdinalIgnoreCase))
            return GetById("psx");

        return null;
    }

    public static ConsoleSystem? DetectIsoFile(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return null;
            using var fs = File.OpenRead(filePath);
            return DetectIsoStream(fs);
        }
        catch
        {
            return null;
        }
    }

    public static ConsoleSystem? DetectIsoStream(Stream stream)
    {
        try
        {
            byte[] buf = new byte[48 * 1024];
            int total = 0;
            while (total < buf.Length)
            {
                int n = stream.Read(buf, total, buf.Length - total);
                if (n <= 0) break;
                total += n;
            }
            return total > 0 ? DetectIsoBytes(buf.AsSpan(0, total)) : null;
        }
        catch
        {
            return null;
        }
    }


    public string CoreDownloadUrl => $"https://buildbot.libretro.com/nightly/windows/x86_64/latest/{CoreDownloadFile}";
    public string IconResourceUri => $"pack://application:,,,/OpenEmuWin;component/Assets/ConsoleIcons/{Id}.png";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Windows.Media.Imaging.BitmapImage?> _iconCache = new();

    public System.Windows.Media.Imaging.BitmapImage? LoadIconBitmap()
    {
        return _iconCache.GetOrAdd(Id, _ =>
        {
            try
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new System.Uri(IconResourceUri, System.UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        });
    }

    public static readonly List<ConsoleSystem> AllSystems = new()
    {
        new ConsoleSystem
        {
            Id = "nes",
            Name = "Nintendo (NES)",
            ShortName = "NES",
            Manufacturer = "Nintendo",
            CoreName = "Nestopia UE",
            CoreDllName = "nestopia_libretro.dll",
            CoreDownloadFile = "nestopia_libretro.dll.zip",
            ThumbnailSystemName = "Nintendo - Nintendo Entertainment System",
            ThumbnailRepos = new[] { "Nintendo_-_Nintendo_Entertainment_System" },
            NoIntroDatName = "Nintendo - Nintendo Entertainment System",
            OpenVgdbSystemNames = new[] { "Nintendo Entertainment System", "NES" },
            AccentColor = "#E53935",
            IconGlyph = "NES",
            Extensions = new[] { ".nes", ".unf", ".unif", ".fds" },
            AspectRatio = 4.0 / 3.0,
            ControllerStyle = "nes",
            EnabledByDefault = true
        },
        new ConsoleSystem
        {
            Id = "snes",
            Name = "Super Nintendo (SNES)",
            ShortName = "SNES",
            Manufacturer = "Nintendo",
            CoreName = "Snes9x",
            CoreDllName = "snes9x_libretro.dll",
            CoreDownloadFile = "snes9x_libretro.dll.zip",
            ThumbnailSystemName = "Nintendo - Super Nintendo Entertainment System",
            ThumbnailRepos = new[] { "Nintendo_-_Super_Nintendo_Entertainment_System" },
            NoIntroDatName = "Nintendo - Super Nintendo Entertainment System",
            OpenVgdbSystemNames = new[] { "Super Nintendo Entertainment System", "SNES" },
            AccentColor = "#7E57C2",
            IconGlyph = "SNES",
            Extensions = new[] { ".sfc", ".smc", ".swc", ".fig" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 1.38,
            ControllerStyle = "snes",
            EnabledByDefault = true
        },
        new ConsoleSystem
        {
            Id = "gba",
            Name = "Game Boy Advance",
            ShortName = "GBA",
            Manufacturer = "Nintendo",
            CoreName = "mGBA",
            CoreDllName = "mgba_libretro.dll",
            CoreDownloadFile = "mgba_libretro.dll.zip",
            ThumbnailSystemName = "Nintendo - Game Boy Advance",
            ThumbnailRepos = new[] { "Nintendo_-_Game_Boy_Advance" },
            NoIntroDatName = "Nintendo - Game Boy Advance",
            OpenVgdbSystemNames = new[] { "Game Boy Advance", "GBA" },
            AccentColor = "#5C6BC0",
            IconGlyph = "GBA",
            Extensions = new[] { ".gba" },
            AspectRatio = 3.0 / 2.0,
            BoxAspectRatio = 1.0,
            ControllerStyle = "gba",
            DefaultVideoFilter = VideoFilterMode.LcdGrid,
            EnabledByDefault = true
        },
        new ConsoleSystem
        {
            Id = "gb",
            Name = "Game Boy / Color",
            ShortName = "GB/GBC",
            Manufacturer = "Nintendo",
            CoreName = "Gambatte",
            CoreDllName = "gambatte_libretro.dll",
            CoreDownloadFile = "gambatte_libretro.dll.zip",
            ThumbnailSystemName = "Nintendo - Game Boy Color",
            ThumbnailRepos = new[] { "Nintendo_-_Game_Boy_Color", "Nintendo_-_Game_Boy" },
            NoIntroDatName = "Nintendo - Game Boy Color",
            OpenVgdbSystemNames = new[] { "Game Boy Color", "Game Boy", "GBC", "GB" },
            AccentColor = "#66BB6A",
            IconGlyph = "GB",
            Extensions = new[] { ".gb", ".gbc" },
            AspectRatio = 10.0 / 9.0,
            BoxAspectRatio = 1.0,
            ControllerStyle = "gb",
            DefaultVideoFilter = VideoFilterMode.LcdGrid,
            EnabledByDefault = true
        },
        new ConsoleSystem
        {
            Id = "genesis",
            Name = "Sega Genesis / Mega Drive",
            ShortName = "Genesis",
            Manufacturer = "Sega",
            CoreName = "Genesis Plus GX",
            CoreDllName = "genesis_plus_gx_libretro.dll",
            CoreDownloadFile = "genesis_plus_gx_libretro.dll.zip",
            ThumbnailSystemName = "Sega - Mega Drive - Genesis",
            ThumbnailRepos = new[] { "Sega_-_Mega_Drive_-_Genesis" },
            NoIntroDatName = "Sega - Mega Drive - Genesis",
            OpenVgdbSystemNames = new[] { "Sega Genesis", "Mega Drive" },
            AccentColor = "#29B6F6",
            IconGlyph = "MD",
            Extensions = new[] { ".md", ".gen", ".smd", ".bin" },
            Hints = new[] { "genesis", "megadrive", "mega drive", "sega genesis", "sega megadrive" },
            AspectRatio = 4.0 / 3.0,
            ControllerStyle = "genesis",
            EnabledByDefault = true
        },
        new ConsoleSystem
        {
            Id = "sms",
            Name = "Sega Master System",
            ShortName = "SMS",
            Manufacturer = "Sega",
            CoreName = "Genesis Plus GX",
            CoreDllName = "genesis_plus_gx_libretro.dll",
            CoreDownloadFile = "genesis_plus_gx_libretro.dll.zip",
            ThumbnailSystemName = "Sega - Master System - Mark III",
            ThumbnailRepos = new[] { "Sega_-_Master_System_-_Mark_III" },
            NoIntroDatName = "Sega - Master System - Mark III",
            OpenVgdbSystemNames = new[] { "Sega Master System", "Master System" },
            AccentColor = "#EF5350",
            IconGlyph = "SMS",
            Extensions = new[] { ".sms" },
            AspectRatio = 4.0 / 3.0,
            ControllerStyle = "nes",
            EnabledByDefault = true
        },
        new ConsoleSystem
        {
            Id = "gg",
            Name = "Sega Game Gear",
            ShortName = "Game Gear",
            Manufacturer = "Sega",
            CoreName = "Genesis Plus GX",
            CoreDllName = "genesis_plus_gx_libretro.dll",
            CoreDownloadFile = "genesis_plus_gx_libretro.dll.zip",
            ThumbnailSystemName = "Sega - Game Gear",
            ThumbnailRepos = new[] { "Sega_-_Game_Gear" },
            NoIntroDatName = "Sega - Game Gear",
            OpenVgdbSystemNames = new[] { "Game Gear", "Sega Game Gear" },
            AccentColor = "#42A5F5",
            IconGlyph = "GG",
            Extensions = new[] { ".gg" },
            AspectRatio = 10.0 / 9.0,
            ControllerStyle = "gb",
            DefaultVideoFilter = VideoFilterMode.LcdGrid,
            EnabledByDefault = false
        },
        new ConsoleSystem
        {
            Id = "nds",
            Name = "Nintendo DS",
            ShortName = "NDS",
            Manufacturer = "Nintendo",
            CoreName = "melonDS",
            CoreDllName = "melonds_libretro.dll",
            CoreDownloadFile = "melonds_libretro.dll.zip",
            ThumbnailSystemName = "Nintendo - Nintendo DS",
            ThumbnailRepos = new[] { "Nintendo_-_Nintendo_DS" },
            NoIntroDatName = "Nintendo - Nintendo DS",
            OpenVgdbSystemNames = new[] { "Nintendo DS", "NDS" },
            AccentColor = "#90A4AE",
            IconGlyph = "NDS",
            Extensions = new[] { ".nds" },
            AspectRatio = 4.0 / 6.0,
            BoxAspectRatio = 1.0,
            ControllerStyle = "snes",
            DefaultVideoFilter = VideoFilterMode.LcdGrid,
            EnabledByDefault = true
        },
        new ConsoleSystem
        {
            Id = "psx",
            Name = "Sony PlayStation",
            ShortName = "PS1",
            Manufacturer = "Sony",
            CoreName = "PCSX ReARMed",
            CoreDllName = "pcsx_rearmed_libretro.dll",
            CoreDownloadFile = "pcsx_rearmed_libretro.dll.zip",
            ThumbnailSystemName = "Sony - PlayStation",
            ThumbnailRepos = new[] { "Sony_-_PlayStation" },
            OpenVgdbSystemNames = new[] { "PlayStation", "PS1" },
            AccentColor = "#546E7A",
            IconGlyph = "PS1",
            Extensions = new[] { ".cue", ".iso", ".chd", ".pbp", ".m3u", ".img", ".ccd" },
            Hints = new[] { "psx", "ps1", "psone", "playstation", "playstation 1", "playstation1", "sony playstation", "sony playstation 1", "psx1" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 1.0,
            ControllerStyle = "psx",
            EnabledByDefault = true
        },
        new ConsoleSystem
        {
            Id = "atari2600",
            Name = "Atari 2600",
            ShortName = "Atari 2600",
            Manufacturer = "Atari",
            CoreName = "Stella",
            CoreDllName = "stella_libretro.dll",
            CoreDownloadFile = "stella_libretro.dll.zip",
            ThumbnailSystemName = "Atari - 2600",
            ThumbnailRepos = new[] { "Atari_-_2600" },
            NoIntroDatName = "Atari - 2600",
            OpenVgdbSystemNames = new[] { "Atari 2600", "2600" },
            AccentColor = "#FFA726",
            IconGlyph = "2600",
            Extensions = new[] { ".a26", ".bin" },
            AspectRatio = 4.0 / 3.0,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtRfAntenna,
            EnabledByDefault = false
        },
        new ConsoleSystem
        {
            Id = "intellivision",
            Name = "Intellivision",
            ShortName = "Intellivision",
            Manufacturer = "Mattel",
            CoreName = "FreeIntv",
            CoreDllName = "freeintv_libretro.dll",
            CoreDownloadFile = "freeintv_libretro.dll.zip",
            ThumbnailSystemName = "Mattel - Intellivision",
            ThumbnailRepos = new[] { "Mattel_-_Intellivision" },
            NoIntroDatName = "Mattel - Intellivision",
            OpenVgdbSystemNames = new[] { "Intellivision", "Mattel Intellivision" },
            AccentColor = "#8D6E63",
            IconGlyph = "INTV",
            Extensions = new[] { ".int", ".bin", ".rom" },
            AspectRatio = 4.0 / 3.0,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtRfAntenna,
            RequiredBios = new[] { "exec.bin", "grom.bin" }
        },
        new ConsoleSystem
        {
            Id = "colecovision",
            Name = "ColecoVision",
            ShortName = "Coleco",
            Manufacturer = "Coleco",
            CoreName = "Gearcoleco",
            CoreDllName = "gearcoleco_libretro.dll",
            CoreDownloadFile = "gearcoleco_libretro.dll.zip",
            ThumbnailSystemName = "Coleco - ColecoVision",
            ThumbnailRepos = new[] { "Coleco_-_ColecoVision" },
            NoIntroDatName = "Coleco - ColecoVision",
            OpenVgdbSystemNames = new[] { "ColecoVision" },
            AccentColor = "#26A69A",
            IconGlyph = "CV",
            Extensions = new[] { ".col", ".cv", ".rom", ".bin" },
            AspectRatio = 4.0 / 3.0,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtRfAntenna,
            RequiredBios = new[] { "colecovision.rom" }
        },
        new ConsoleSystem
        {
            Id = "vectrex",
            Name = "Vectrex",
            ShortName = "Vectrex",
            Manufacturer = "GCE",
            CoreName = "VecX",
            CoreDllName = "vecx_libretro.dll",
            CoreDownloadFile = "vecx_libretro.dll.zip",
            ThumbnailSystemName = "GCE - Vectrex",
            ThumbnailRepos = new[] { "GCE_-_Vectrex" },
            NoIntroDatName = "GCE - Vectrex",
            OpenVgdbSystemNames = new[] { "Vectrex" },
            AccentColor = "#78909C",
            IconGlyph = "VEC",
            Extensions = new[] { ".vec", ".gam", ".bin" },
            AspectRatio = 3.0 / 4.0,
            ControllerStyle = "snes",
            IsVectorDisplay = true,
            CoreOptions = new()
            {
                ["vecx_use_hw"] = "Software",
                ["vecx_res_multi"] = "3"
            }
        },
        new ConsoleSystem
        {
            Id = "arcade",
            Name = "Arcade",
            ShortName = "Arcade",
            Manufacturer = "Arcade",
            CoreName = "MAME 2003-Plus",
            CoreDllName = "mame2003_plus_libretro.dll",
            CoreDownloadFile = "mame2003_plus_libretro.dll.zip",
            ThumbnailSystemName = "MAME",
            ThumbnailRepos = new[] { "MAME", "FBNeo_-_Arcade_Games" },
            OpenVgdbSystemNames = new[] { "Arcade", "MAME" },
            AccentColor = "#FF7043",
            IconGlyph = "ARC",
            Extensions = new[] { ".zip", ".7z" },
            Hints = new[] { "arcade", "mame", "mame2003", "mame2003plus", "mame2010", "fbneo", "fba", "neogeo", "cps", "cps1", "cps2", "cps3" },
            KeepArchive = true,
            AspectRatio = 4.0 / 3.0,
            ControllerStyle = "snes",
            DefaultVideoFilter = VideoFilterMode.CrtArcade,
            EnabledByDefault = true,
            AvailableCores = new List<EmulatorCoreInfo>
            {
                new()
                {
                    Id = "mame2003_plus",
                    Name = "MAME 2003-Plus",
                    DllName = "mame2003_plus_libretro.dll",
                    DownloadFile = "mame2003_plus_libretro.dll.zip",
                    Description = "Consigliato • leggero (~9 MB), romset 0.78+",
                    CoreOptions = new()
                    {
                        ["mame2003-plus_skip_disclaimer"] = "enabled",
                        ["mame2003-plus_skip_warnings"] = "enabled",
                        ["mame2003-plus_input_interface"] = "simultaneous",
                        ["mame2003-plus_sample_rate"] = "44100",
                        ["mame2003-plus_gamma"] = "1.0",
                        ["mame2003-plus_brightness"] = "1.0",
                        ["mame2003-plus_tate_mode"] = "disabled",
                        ["mame2003-plus_xy_device"] = "mouse",
                        ["mame2003-plus_digital_joy_centering"] = "enabled",
                        ["mame2003-plus_vector_resolution"] = "1024x768",
                        ["mame2003-plus_vector_antialias"] = "enabled",
                        ["mame2003-plus_vector_beam_width"] = "1",
                        ["mame2003-plus_vector_translucency"] = "disabled",
                        ["mame2003-plus_vector_flicker"] = "0"
                    }
                },
                new()
                {
                    Id = "mame",
                    Name = "MAME (libretro)",
                    DllName = "mame_libretro.dll",
                    DownloadFile = "mame_libretro.dll.zip",
                    Description = "MAME completo recente (~103 MB), romset 0.2xx",
                    CoreOptions = new()
                    {
                        ["mame_boot_to_osd"] = "disabled",
                        ["mame_boot_to_bios"] = "disabled",
                        ["mame_read_config"] = "disabled",
                        ["mame_write_config"] = "disabled",
                        ["mame_softlists_enable"] = "disabled",
                        ["mame_softlists_auto_media"] = "disabled",
                        ["mame_auto_save"] = "disabled",
                        ["mame_throttle"] = "disabled",
                        ["mame_mouse_enable"] = "disabled",
                        ["mame_lightgun_mode"] = "none",
                        ["mame_joystick_deadzone"] = "0.0",
                        ["mame_joystick_saturation"] = "0.85"
                    }
                },
                new()
                {
                    Id = "fbneo",
                    Name = "FinalBurn Neo",
                    DllName = "fbneo_libretro.dll",
                    DownloadFile = "fbneo_libretro.dll.zip",
                    Description = "Neo Geo, Capcom CPS1/2/3 e Arcade (~19 MB)",
                    CoreOptions = new()
                    {
                        ["fbneo-diagnostic-input"] = "Hold Start"
                    }
                }
            }
        },
        new ConsoleSystem
        {
            Id = "n64",
            Name = "Nintendo 64",
            ShortName = "N64",
            Manufacturer = "Nintendo",
            CoreName = "Mupen64Plus-Next (software)",
            CoreDllName = "mupen64plus_next_libretro.dll",
            CoreDownloadFile = "mupen64plus_next_libretro.dll.zip",
            ThumbnailSystemName = "Nintendo - Nintendo 64",
            ThumbnailRepos = new[] { "Nintendo_-_Nintendo_64" },
            NoIntroDatName = "Nintendo - Nintendo 64",
            OpenVgdbSystemNames = new[] { "Nintendo 64", "N64" },
            AccentColor = "#43A047",
            IconGlyph = "N64",
            Extensions = new[] { ".z64", ".n64", ".v64" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 1.42,
            ControllerStyle = "snes",
            // CPU-rendered RDP (no OpenGL needed): slower but works with this frontend
            CoreOptions = new()
            {
                ["mupen64plus-rdp-plugin"] = "angrylion",
                ["mupen64plus-rsp-plugin"] = "cxd4",
                ["mupen64plus-cpucore"] = "dynamic_recompiler"
            }
        },
        new ConsoleSystem
        {
            Id = "psp",
            Name = "Sony PSP",
            ShortName = "PSP",
            Manufacturer = "Sony",
            CoreName = "PPSSPP",
            CoreDllName = "ppsspp_libretro.dll",
            CoreDownloadFile = "ppsspp_libretro.dll.zip",
            ThumbnailSystemName = "Sony - PlayStation Portable",
            ThumbnailRepos = new[] { "Sony_-_PlayStation_Portable" },
            OpenVgdbSystemNames = new[] { "PlayStation Portable", "PSP" },
            AccentColor = "#5C6BC0",
            IconGlyph = "PSP",
            Extensions = new[] { ".iso", ".cso" },
            AspectRatio = 16.0 / 9.0,
            BoxAspectRatio = 0.58,
            ControllerStyle = "psx",
            DefaultVideoFilter = VideoFilterMode.LcdGrid,
            CoreAssetsUrl = "https://buildbot.libretro.com/assets/system/PPSSPP.zip",
            CoreAssetsCheckPath = @"PPSSPP\ppge_atlas.zim",
            CoreOptions = new()
            {
                ["ppsspp_backend"] = "opengl",
                ["ppsspp_internal_resolution"] = "960x544",
                ["ppsspp_cpu_core"] = "JIT",
                ["ppsspp_software_rendering"] = "disabled",
                ["ppsspp_auto_frameskip"] = "disabled",
                ["ppsspp_frameskip"] = "0"
            }
        },
        new ConsoleSystem
        {
            Id = "fds",
            Name = "Famicom Disk System",
            ShortName = "FDS",
            Manufacturer = "Nintendo",
            CoreName = "Nestopia UE",
            CoreDllName = "nestopia_libretro.dll",
            CoreDownloadFile = "nestopia_libretro.dll.zip",
            ThumbnailSystemName = "Nintendo - Family Computer Disk System",
            ThumbnailRepos = new[] { "Nintendo_-_Family_Computer_Disk_System" },
            NoIntroDatName = "Nintendo - Family Computer Disk System",
            OpenVgdbSystemNames = new[] { "Famicom Disk System", "FDS" },
            AccentColor = "#E53935",
            IconGlyph = "FDS",
            Extensions = new[] { ".fds" },
            RequiredBios = new[] { "disksys.rom" },
            Hints = new[] { "fds", "famicom disk", "famicomdisksystem" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.85,
            ControllerStyle = "nes",
            AvailableCores = new()
            {
                new EmulatorCoreInfo
                {
                    Id = "nestopia",
                    Name = "Nestopia UE",
                    Description = "Predefinito • alta fedeltà Famicom Disk System",
                    DllName = "nestopia_libretro.dll",
                    DownloadFile = "nestopia_libretro.dll.zip"
                },
                new EmulatorCoreInfo
                {
                    Id = "fceumm",
                    Name = "FCEUmm",
                    Description = "Alternativo • ampia compatibilità ROM/FDS",
                    DllName = "fceumm_libretro.dll",
                    DownloadFile = "fceumm_libretro.dll.zip"
                }
            }
        },
        new ConsoleSystem
        {
            Id = "gc",
            Name = "Nintendo GameCube",
            ShortName = "GC",
            Manufacturer = "Nintendo",
            CoreName = "Dolphin",
            CoreDllName = "dolphin_libretro.dll",
            CoreDownloadFile = "dolphin_libretro.dll.zip",
            ThumbnailSystemName = "Nintendo - GameCube",
            ThumbnailRepos = new[] { "Nintendo_-_GameCube" },
            NoIntroDatName = "Nintendo - GameCube",
            OpenVgdbSystemNames = new[] { "Nintendo GameCube", "GameCube", "GC" },
            AccentColor = "#6A5ACD",
            IconGlyph = "GC",
            Extensions = new[] { ".gcm", ".iso", ".rvz", ".gcz", ".ciso", ".m3u" },
            Hints = new[] { "gc", "ngc", "gamecube", "nintendogamecube", "dolphin" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.71,
            ControllerStyle = "psx",
            DefaultVideoFilter = VideoFilterMode.SmoothBilinear,
            CoreAssetsUrl = "https://buildbot.libretro.com/assets/system/Dolphin.zip",
            CoreAssetsCheckPath = @"dolphin-emu\Sys\codehandler.bin",
            CoreOptions = new()
            {
                ["dolphin_renderer"] = "Hardware",
                ["dolphin_efb_scale"] = "x2 (1280x1056)"
            }
        },
        new ConsoleSystem
        {
            Id = "virtualboy",
            Name = "Virtual Boy",
            ShortName = "VB",
            Manufacturer = "Nintendo",
            CoreName = "Beetle VB",
            CoreDllName = "mednafen_vb_libretro.dll",
            CoreDownloadFile = "mednafen_vb_libretro.dll.zip",
            ThumbnailSystemName = "Nintendo - Virtual Boy",
            ThumbnailRepos = new[] { "Nintendo_-_Virtual_Boy" },
            NoIntroDatName = "Nintendo - Virtual Boy",
            OpenVgdbSystemNames = new[] { "Virtual Boy", "VB" },
            AccentColor = "#D32F2F",
            IconGlyph = "VB",
            Extensions = new[] { ".vb", ".vboy" },
            Hints = new[] { "vb", "vboy", "virtualboy" },
            AspectRatio = 384.0 / 224.0,
            BoxAspectRatio = 1.0,
            ControllerStyle = "snes",
            DefaultVideoFilter = VideoFilterMode.LedVisor
        },
        new ConsoleSystem
        {
            Id = "sg1000",
            Name = "Sega SG-1000",
            ShortName = "SG-1000",
            Manufacturer = "Sega",
            CoreName = "Genesis Plus GX",
            CoreDllName = "genesis_plus_gx_libretro.dll",
            CoreDownloadFile = "genesis_plus_gx_libretro.dll.zip",
            ThumbnailSystemName = "Sega - SG-1000",
            ThumbnailRepos = new[] { "Sega_-_SG-1000" },
            NoIntroDatName = "Sega - SG-1000",
            OpenVgdbSystemNames = new[] { "SG-1000", "SG1000" },
            AccentColor = "#1E88E5",
            IconGlyph = "SG",
            Extensions = new[] { ".sg" },
            Hints = new[] { "sg1000", "sg-1000", "segasg1000" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.72,
            ControllerStyle = "nes"
        },
        new ConsoleSystem
        {
            Id = "segacd",
            Name = "Sega CD / Mega CD",
            ShortName = "Sega CD",
            Manufacturer = "Sega",
            CoreName = "Genesis Plus GX",
            CoreDllName = "genesis_plus_gx_libretro.dll",
            CoreDownloadFile = "genesis_plus_gx_libretro.dll.zip",
            ThumbnailSystemName = "Sega - Mega-CD - Sega CD",
            ThumbnailRepos = new[] { "Sega_-_Mega-CD_-_Sega_CD" },
            NoIntroDatName = "Sega - Mega-CD - Sega CD",
            OpenVgdbSystemNames = new[] { "Sega CD", "Mega-CD", "SegaCD" },
            AccentColor = "#1976D2",
            IconGlyph = "SCD",
            Extensions = new[] { ".cue", ".chd", ".iso", ".m3u" },
            RequiredBios = new[] { "bios_CD_U.bin" },
            Hints = new[] { "segacd", "megacd", "sega cd", "mega cd" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.65,
            ControllerStyle = "genesis"
        },
        new ConsoleSystem
        {
            Id = "sega32x",
            Name = "Sega 32X",
            ShortName = "32X",
            Manufacturer = "Sega",
            CoreName = "PicoDrive",
            CoreDllName = "picodrive_libretro.dll",
            CoreDownloadFile = "picodrive_libretro.dll.zip",
            ThumbnailSystemName = "Sega - 32X",
            ThumbnailRepos = new[] { "Sega_-_32X" },
            NoIntroDatName = "Sega - 32X",
            OpenVgdbSystemNames = new[] { "Sega 32X", "32X" },
            AccentColor = "#FBC02D",
            IconGlyph = "32X",
            Extensions = new[] { ".32x" },
            Hints = new[] { "32x", "sega32x", "sega 32x" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.72,
            ControllerStyle = "genesis"
        },
        new ConsoleSystem
        {
            Id = "saturn",
            Name = "Sega Saturn",
            ShortName = "Saturn",
            Manufacturer = "Sega",
            CoreName = "Beetle Saturn",
            CoreDllName = "mednafen_saturn_libretro.dll",
            CoreDownloadFile = "mednafen_saturn_libretro.dll.zip",
            ThumbnailSystemName = "Sega - Saturn",
            ThumbnailRepos = new[] { "Sega_-_Saturn" },
            NoIntroDatName = "Sega - Saturn",
            OpenVgdbSystemNames = new[] { "Sega Saturn", "Saturn" },
            AccentColor = "#1565C0",
            IconGlyph = "SAT",
            Extensions = new[] { ".cue", ".ccd", ".chd", ".m3u" },
            RequiredBios = new[] { "mpr-17933.bin" },
            Hints = new[] { "saturn", "segasaturn", "sega saturn" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.65,
            ControllerStyle = "genesis"
        },
        new ConsoleSystem
        {
            Id = "atari5200",
            Name = "Atari 5200",
            ShortName = "5200",
            Manufacturer = "Atari",
            CoreName = "a5200",
            CoreDllName = "a5200_libretro.dll",
            CoreDownloadFile = "a5200_libretro.dll.zip",
            ThumbnailSystemName = "Atari - 5200",
            ThumbnailRepos = new[] { "Atari_-_5200" },
            NoIntroDatName = "Atari - 5200",
            OpenVgdbSystemNames = new[] { "Atari 5200", "5200" },
            AccentColor = "#D84315",
            IconGlyph = "5200",
            Extensions = new[] { ".a52", ".bin" },
            RequiredBios = new[] { "5200.rom" },
            Hints = new[] { "atari5200", "atari 5200", "5200" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.73,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtRfAntenna,
            AvailableCores = new()
            {
                new EmulatorCoreInfo
                {
                    Id = "a5200",
                    Name = "a5200",
                    Description = "Predefinito • dedicato Atari 5200",
                    DllName = "a5200_libretro.dll",
                    DownloadFile = "a5200_libretro.dll.zip"
                },
                new EmulatorCoreInfo
                {
                    Id = "atari800",
                    Name = "Atari800",
                    Description = "Alternativo • compatibile 5200 & Atari 8-bit",
                    DllName = "atari800_libretro.dll",
                    DownloadFile = "atari800_libretro.dll.zip"
                }
            }
        },
        new ConsoleSystem
        {
            Id = "atari7800",
            Name = "Atari 7800",
            ShortName = "7800",
            Manufacturer = "Atari",
            CoreName = "ProSystem",
            CoreDllName = "prosystem_libretro.dll",
            CoreDownloadFile = "prosystem_libretro.dll.zip",
            ThumbnailSystemName = "Atari - 7800",
            ThumbnailRepos = new[] { "Atari_-_7800" },
            NoIntroDatName = "Atari - 7800",
            OpenVgdbSystemNames = new[] { "Atari 7800", "7800" },
            AccentColor = "#C62828",
            IconGlyph = "7800",
            Extensions = new[] { ".a78" },
            Hints = new[] { "atari7800", "atari 7800", "7800" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.73,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtRfAntenna
        },
        new ConsoleSystem
        {
            Id = "lynx",
            Name = "Atari Lynx",
            ShortName = "Lynx",
            Manufacturer = "Atari",
            CoreName = "Beetle Lynx",
            CoreDllName = "mednafen_lynx_libretro.dll",
            CoreDownloadFile = "mednafen_lynx_libretro.dll.zip",
            ThumbnailSystemName = "Atari - Lynx",
            ThumbnailRepos = new[] { "Atari_-_Lynx" },
            NoIntroDatName = "Atari - Lynx",
            OpenVgdbSystemNames = new[] { "Atari Lynx", "Lynx" },
            AccentColor = "#EF6C00",
            IconGlyph = "LYNX",
            Extensions = new[] { ".lnx" },
            RequiredBios = new[] { "lynxboot.img" },
            Hints = new[] { "lynx", "atarilynx", "atari lynx" },
            AspectRatio = 160.0 / 102.0,
            BoxAspectRatio = 0.78,
            ControllerStyle = "nes",
            DefaultVideoFilter = VideoFilterMode.LcdGrid,
            AvailableCores = new()
            {
                new EmulatorCoreInfo
                {
                    Id = "mednafen_lynx",
                    Name = "Beetle Lynx",
                    Description = "Predefinito • accurato",
                    DllName = "mednafen_lynx_libretro.dll",
                    DownloadFile = "mednafen_lynx_libretro.dll.zip"
                },
                new EmulatorCoreInfo
                {
                    Id = "handy",
                    Name = "Handy",
                    Description = "Alternativo • leggero",
                    DllName = "handy_libretro.dll",
                    DownloadFile = "handy_libretro.dll.zip"
                }
            }
        },
        new ConsoleSystem
        {
            Id = "pce",
            Name = "TurboGrafx-16 / PC Engine",
            ShortName = "PCE",
            Manufacturer = "NEC",
            CoreName = "Beetle PCE",
            CoreDllName = "mednafen_pce_libretro.dll",
            CoreDownloadFile = "mednafen_pce_libretro.dll.zip",
            ThumbnailSystemName = "NEC - PC Engine - TurboGrafx 16",
            ThumbnailRepos = new[] { "NEC_-_PC_Engine_-_TurboGrafx_16", "NEC_-_PC_Engine_SuperGrafx" },
            NoIntroDatName = "NEC - PC Engine - TurboGrafx 16",
            OpenVgdbSystemNames = new[] { "TurboGrafx-16", "PC Engine", "SuperGrafx", "PCE" },
            AccentColor = "#FF7043",
            IconGlyph = "PCE",
            Extensions = new[] { ".pce", ".sgx" },
            Hints = new[] { "pce", "pcengine", "turbografx", "tg16", "supergrafx" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 1.0,
            ControllerStyle = "nes",
            AvailableCores = new()
            {
                new EmulatorCoreInfo
                {
                    Id = "mednafen_pce",
                    Name = "Beetle PCE",
                    Description = "Predefinito • alta precisione PC Engine / SuperGrafx",
                    DllName = "mednafen_pce_libretro.dll",
                    DownloadFile = "mednafen_pce_libretro.dll.zip"
                },
                new EmulatorCoreInfo
                {
                    Id = "mednafen_pce_fast",
                    Name = "Beetle PCE Fast",
                    Description = "Alternativo • più veloce",
                    DllName = "mednafen_pce_fast_libretro.dll",
                    DownloadFile = "mednafen_pce_fast_libretro.dll.zip"
                },
                new EmulatorCoreInfo
                {
                    Id = "mednafen_supergrafx",
                    Name = "Beetle SuperGrafx",
                    Description = "Dedicato SuperGrafx (.sgx)",
                    DllName = "mednafen_supergrafx_libretro.dll",
                    DownloadFile = "mednafen_supergrafx_libretro.dll.zip"
                }
            }
        },
        new ConsoleSystem
        {
            Id = "pcecd",
            Name = "TurboGrafx-CD / PC Engine CD",
            ShortName = "PCE-CD",
            Manufacturer = "NEC",
            CoreName = "Beetle PCE",
            CoreDllName = "mednafen_pce_libretro.dll",
            CoreDownloadFile = "mednafen_pce_libretro.dll.zip",
            ThumbnailSystemName = "NEC - PC Engine CD - TurboGrafx-CD",
            ThumbnailRepos = new[] { "NEC_-_PC_Engine_CD_-_TurboGrafx-CD" },
            NoIntroDatName = "NEC - PC Engine CD - TurboGrafx-CD",
            OpenVgdbSystemNames = new[] { "TurboGrafx-CD", "PC Engine CD", "PCECD" },
            AccentColor = "#FF5722",
            IconGlyph = "PCE-CD",
            Extensions = new[] { ".cue", ".ccd", ".chd", ".m3u" },
            RequiredBios = new[] { "syscard3.pce" },
            Hints = new[] { "pcecd", "pcenginecd", "pc engine cd", "turbografx-cd", "turbografx cd", "tgcd" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 1.0,
            ControllerStyle = "nes",
            AvailableCores = new()
            {
                new EmulatorCoreInfo
                {
                    Id = "mednafen_pce",
                    Name = "Beetle PCE",
                    Description = "Predefinito • alta precisione PC Engine CD",
                    DllName = "mednafen_pce_libretro.dll",
                    DownloadFile = "mednafen_pce_libretro.dll.zip"
                },
                new EmulatorCoreInfo
                {
                    Id = "mednafen_pce_fast",
                    Name = "Beetle PCE Fast",
                    Description = "Alternativo • più veloce",
                    DllName = "mednafen_pce_fast_libretro.dll",
                    DownloadFile = "mednafen_pce_fast_libretro.dll.zip"
                }
            }
        },
        new ConsoleSystem
        {
            Id = "pcfx",
            Name = "NEC PC-FX",
            ShortName = "PC-FX",
            Manufacturer = "NEC",
            CoreName = "Beetle PC-FX",
            CoreDllName = "mednafen_pcfx_libretro.dll",
            CoreDownloadFile = "mednafen_pcfx_libretro.dll.zip",
            ThumbnailSystemName = "NEC - PC-FX",
            ThumbnailRepos = new[] { "NEC_-_PC-FX" },
            NoIntroDatName = "NEC - PC-FX",
            OpenVgdbSystemNames = new[] { "PC-FX", "PCFX" },
            AccentColor = "#5E35B1",
            IconGlyph = "PCFX",
            Extensions = new[] { ".cue", ".ccd", ".chd", ".m3u" },
            RequiredBios = new[] { "pcfx.rom" },
            Hints = new[] { "pcfx", "pc-fx", "necpcfx" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.72,
            ControllerStyle = "snes"
        },
        new ConsoleSystem
        {
            Id = "ngp",
            Name = "NeoGeo Pocket",
            ShortName = "NGP",
            Manufacturer = "SNK",
            CoreName = "Beetle NeoPop",
            CoreDllName = "mednafen_ngp_libretro.dll",
            CoreDownloadFile = "mednafen_ngp_libretro.dll.zip",
            ThumbnailSystemName = "SNK - Neo Geo Pocket Color",
            ThumbnailRepos = new[] { "SNK_-_Neo_Geo_Pocket_Color", "SNK_-_Neo_Geo_Pocket" },
            NoIntroDatName = "SNK - Neo Geo Pocket Color",
            OpenVgdbSystemNames = new[] { "Neo Geo Pocket Color", "Neo Geo Pocket", "NGPC", "NGP" },
            AccentColor = "#0288D1",
            IconGlyph = "NGP",
            Extensions = new[] { ".ngp", ".ngc" },
            Hints = new[] { "ngp", "ngpc", "neogeopocket", "neo geo pocket" },
            AspectRatio = 160.0 / 152.0,
            BoxAspectRatio = 0.85,
            ControllerStyle = "gb",
            DefaultVideoFilter = VideoFilterMode.LcdGrid
        },
        new ConsoleSystem
        {
            Id = "wonderswan",
            Name = "WonderSwan",
            ShortName = "WS",
            Manufacturer = "Bandai",
            CoreName = "Beetle Cygne",
            CoreDllName = "mednafen_wswan_libretro.dll",
            CoreDownloadFile = "mednafen_wswan_libretro.dll.zip",
            ThumbnailSystemName = "Bandai - WonderSwan Color",
            ThumbnailRepos = new[] { "Bandai_-_WonderSwan_Color", "Bandai_-_WonderSwan" },
            NoIntroDatName = "Bandai - WonderSwan Color",
            OpenVgdbSystemNames = new[] { "WonderSwan Color", "WonderSwan", "WSC", "WS" },
            AccentColor = "#00897B",
            IconGlyph = "WS",
            Extensions = new[] { ".ws", ".wsc" },
            Hints = new[] { "wonderswan", "wsc", "ws", "bandaiwonderswan" },
            AspectRatio = 224.0 / 144.0,
            BoxAspectRatio = 0.80,
            ControllerStyle = "gba",
            DefaultVideoFilter = VideoFilterMode.LcdGrid
        },
        new ConsoleSystem
        {
            Id = "odyssey2",
            Name = "Odyssey² / Videopac+",
            ShortName = "Odyssey²",
            Manufacturer = "Magnavox",
            CoreName = "O2EM",
            CoreDllName = "o2em_libretro.dll",
            CoreDownloadFile = "o2em_libretro.dll.zip",
            ThumbnailSystemName = "Magnavox - Odyssey2",
            ThumbnailRepos = new[] { "Magnavox_-_Odyssey2" },
            NoIntroDatName = "Magnavox - Odyssey2",
            OpenVgdbSystemNames = new[] { "Odyssey 2", "Odyssey2", "Videopac" },
            AccentColor = "#8E24AA",
            IconGlyph = "O2",
            Extensions = new[] { ".o2", ".bin" },
            RequiredBios = new[] { "o2rom.bin" },
            Hints = new[] { "odyssey2", "odyssey", "videopac", "o2em" },
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.72,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtRfAntenna
        },
        new ConsoleSystem
        {
            Id = "dos",
            Name = "MS-DOS (Retro PC)",
            ShortName = "MS-DOS",
            Manufacturer = "IBM / Microsoft",
            CoreName = "DOSBox Pure",
            CoreDllName = "dosbox_pure_libretro.dll",
            CoreDownloadFile = "dosbox_pure_libretro.dll.zip",
            ThumbnailSystemName = "DOS",
            ThumbnailRepos = new[] { "DOS" },
            OpenVgdbSystemNames = new[] { "DOS", "MS-DOS", "PC" },
            AccentColor = "#3949AB",
            IconGlyph = "DOS",
            Extensions = new[] { ".zip", ".dosz", ".exe", ".com", ".bat", ".conf" },
            Hints = new[] { "dos", "msdos", "ms dos", "dosbox", "retropc", "ibm pc" },
            KeepArchive = true,
            IsHomeComputer = true,
            SupportsDesktopMouse = true,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.78,
            ControllerStyle = "snes",
            DefaultVideoFilter = VideoFilterMode.CrtArcade,
            CoreOptions = new()
            {
                ["dosbox_pure_auto_mapping"] = "true",
                ["dosbox_pure_aspect_correction"] = "true",
                ["dosbox_pure_cpu_type"] = "auto",
                ["dosbox_pure_cycles"] = "auto"
            }
        },
        new ConsoleSystem
        {
            Id = "amiga",
            Name = "Commodore Amiga",
            ShortName = "Amiga",
            Manufacturer = "Commodore",
            CoreName = "PUAE",
            CoreDllName = "puae_libretro.dll",
            CoreDownloadFile = "puae_libretro.dll.zip",
            ThumbnailSystemName = "Commodore - Amiga",
            ThumbnailRepos = new[] { "Commodore_-_Amiga" },
            OpenVgdbSystemNames = new[] { "Amiga", "Commodore Amiga" },
            AccentColor = "#E53935",
            IconGlyph = "AMI",
            Extensions = new[] { ".lha", ".adf", ".hdf", ".ipf", ".dms", ".m3u", ".uae" },
            Hints = new[] { "amiga", "commodore amiga", "amiga 500", "amiga 1200", "puae", "whdload" },
            KeepArchive = true,
            IsHomeComputer = true,
            SupportsDesktopMouse = true,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.78,
            ControllerStyle = "snes",
            CoreOptions = new()
            {
                ["puae_model"] = "auto",
                ["puae_video_standard"] = "PAL",
                ["puae_joyport"] = "joystick",
                ["puae_joyport_order"] = "1234",
                ["puae_mapper_vkbd"] = "none"
            }
        },
        new ConsoleSystem
        {
            Id = "c64",
            Name = "Commodore 64",
            ShortName = "C64",
            Manufacturer = "Commodore",
            CoreName = "VICE x64sc",
            CoreDllName = "vice_x64sc_libretro.dll",
            CoreDownloadFile = "vice_x64sc_libretro.dll.zip",
            ThumbnailSystemName = "Commodore - 64",
            ThumbnailRepos = new[] { "Commodore_-_64" },
            OpenVgdbSystemNames = new[] { "Commodore 64", "C64" },
            AccentColor = "#6D4C41",
            IconGlyph = "C64",
            Extensions = new[] { ".d64", ".t64", ".prg", ".crt", ".tap", ".g64", ".m3u" },
            Hints = new[] { "c64", "commodore 64", "commodore64", "vice" },
            IsHomeComputer = true,
            SupportsDesktopMouse = false,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.78,
            ControllerStyle = "atari",
            CoreOptions = new()
            {
                ["vice_Controller"] = "joystick",
                ["vice_joyport"] = "2",
                ["vice_autoloadwarp"] = "enabled"
            },
            AvailableCores = new List<EmulatorCoreInfo>
            {
                new()
                {
                    Id = "vice_x64sc",
                    Name = "VICE x64sc",
                    DllName = "vice_x64sc_libretro.dll",
                    DownloadFile = "vice_x64sc_libretro.dll.zip",
                    Description = "Consigliato • accuratezza cycle-exact (VIC-II/CPU/CIA)",
                    CoreOptions = new()
                    {
                        ["vice_Controller"] = "joystick",
                        ["vice_joyport"] = "2",
                        ["vice_autoloadwarp"] = "enabled"
                    }
                },
                new()
                {
                    Id = "vice_x64",
                    Name = "VICE x64",
                    DllName = "vice_x64_libretro.dll",
                    DownloadFile = "vice_x64_libretro.dll.zip",
                    Description = "Veloce • minore carico CPU per sistemi datati",
                    CoreOptions = new()
                    {
                        ["vice_Controller"] = "joystick",
                        ["vice_joyport"] = "2",
                        ["vice_autoloadwarp"] = "enabled"
                    }
                }
            }
        },
        new ConsoleSystem
        {
            Id = "scummvm",
            Name = "ScummVM",
            ShortName = "ScummVM",
            Manufacturer = "LucasArts / Sierra",
            CoreName = "ScummVM",
            CoreDllName = "scummvm_libretro.dll",
            CoreDownloadFile = "scummvm_libretro.dll.zip",
            ThumbnailSystemName = "ScummVM",
            ThumbnailRepos = new[] { "ScummVM" },
            OpenVgdbSystemNames = new[] { "ScummVM" },
            AccentColor = "#43A047",
            IconGlyph = "SCUMM",
            Extensions = new[] { ".scummvm" },
            Hints = new[] { "scummvm", "scumm" },
            IsHomeComputer = true,
            SupportsDesktopMouse = true,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.78,
            ControllerStyle = "snes",
            DefaultVideoFilter = VideoFilterMode.SmoothBilinear
        },
        new ConsoleSystem
        {
            Id = "msx",
            Name = "MSX / MSX2",
            ShortName = "MSX",
            Manufacturer = "Microsoft / ASCII",
            CoreName = "blueMSX",
            CoreDllName = "bluemsx_libretro.dll",
            CoreDownloadFile = "bluemsx_libretro.dll.zip",
            CoreAssetsUrl = "https://buildbot.libretro.com/assets/system/blueMSX.zip",
            CoreAssetsCheckPath = @"Machines\MSX2\config.ini",
            ThumbnailSystemName = "Microsoft - MSX",
            ThumbnailRepos = new[] { "Microsoft_-_MSX", "Microsoft_-_MSX2" },
            OpenVgdbSystemNames = new[] { "MSX", "MSX2" },
            AccentColor = "#1E88E5",
            IconGlyph = "MSX",
            Extensions = new[] { ".rom", ".mx1", ".mx2", ".dsk", ".cas", ".m3u" },
            Hints = new[] { "msx", "msx2", "bluemsx" },
            IsHomeComputer = true,
            SupportsDesktopMouse = false,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.72,
            ControllerStyle = "nes",
            DefaultVideoFilter = VideoFilterMode.CrtScanlines,
            CoreOptions = new()
            {
                ["bluemsx_msxtype"] = "Auto",
                ["bluemsx_vdp_synctype"] = "Auto"
            }
        },
        new ConsoleSystem
        {
            Id = "zxspectrum",
            Name = "Sinclair ZX Spectrum",
            ShortName = "ZX Spectrum",
            Manufacturer = "Sinclair Research",
            CoreName = "FUSE",
            CoreDllName = "fuse_libretro.dll",
            CoreDownloadFile = "fuse_libretro.dll.zip",
            ThumbnailSystemName = "Sinclair - ZX Spectrum",
            ThumbnailRepos = new[] { "Sinclair_-_ZX_Spectrum" },
            OpenVgdbSystemNames = new[] { "ZX Spectrum", "Sinclair ZX Spectrum" },
            AccentColor = "#E53935",
            IconGlyph = "ZX",
            Extensions = new[] { ".tzx", ".tap", ".z80", ".sna", ".trd", ".dsk", ".m3u" },
            Hints = new[] { "spectrum", "zx", "zxspectrum", "fuse" },
            IsHomeComputer = true,
            SupportsDesktopMouse = false,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.72,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtScanlines,
            CoreOptions = new()
            {
                ["fuse_machine"] = "Spectrum 128K",
                ["fuse_fast_load"] = "enabled"
            }
        },
        new ConsoleSystem
        {
            Id = "atarist",
            Name = "Atari ST / STE",
            ShortName = "Atari ST",
            Manufacturer = "Atari",
            CoreName = "Hatari",
            CoreDllName = "hatari_libretro.dll",
            CoreDownloadFile = "hatari_libretro.dll.zip",
            ThumbnailSystemName = "Atari - ST",
            ThumbnailRepos = new[] { "Atari_-_ST" },
            OpenVgdbSystemNames = new[] { "Atari ST" },
            AccentColor = "#00897B",
            IconGlyph = "ST",
            Extensions = new[] { ".st", ".msa", ".stx", ".dim", ".ipf", ".m3u" },
            Hints = new[] { "atarist", "atari st", "hatari" },
            IsHomeComputer = true,
            SupportsDesktopMouse = true,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.74,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtScanlines,
            CoreOptions = new()
            {
                ["hatari_machinetype"] = "st",
                ["hatari_memory_size"] = "1024",
                ["hatari_fast_floppy"] = "enabled",
                ["hatari_drive_leds"] = "enabled"
            }
        },
        new ConsoleSystem
        {
            Id = "amstradcpc",
            Name = "Amstrad CPC",
            ShortName = "Amstrad CPC",
            Manufacturer = "Amstrad",
            CoreName = "Caprice32",
            CoreDllName = "cap32_libretro.dll",
            CoreDownloadFile = "cap32_libretro.dll.zip",
            ThumbnailSystemName = "Amstrad - CPC",
            ThumbnailRepos = new[] { "Amstrad_-_CPC" },
            OpenVgdbSystemNames = new[] { "Amstrad CPC" },
            AccentColor = "#8E24AA",
            IconGlyph = "CPC",
            Extensions = new[] { ".dsk", ".cdt", ".sna", ".cpr", ".m3u" },
            Hints = new[] { "amstrad", "cpc", "amstradcpc", "cap32" },
            IsHomeComputer = true,
            SupportsDesktopMouse = false,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.72,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtScanlines,
            CoreOptions = new()
            {
                ["cap32_model"] = "6128",
                ["cap32_autorun"] = "enabled"
            }
        },
        new ConsoleSystem
        {
            Id = "apple2",
            Name = "Apple II / II+ / IIe / IIc",
            ShortName = "Apple II",
            Manufacturer = "Apple",
            CoreName = "AppleWin",
            CoreDllName = "applewin_libretro.dll",
            CoreDownloadFile = "applewin_libretro.dll.zip",
            ThumbnailSystemName = "Apple - II",
            ThumbnailRepos = Array.Empty<string>(),
            OpenVgdbSystemNames = new[] { "Apple II", "Apple IIe" },
            AccentColor = "#43A047",
            IconGlyph = "IIe",
            Extensions = new[] { ".dsk", ".do", ".po", ".nib", ".woz", ".2mg", ".hdv", ".m3u" },
            Hints = new[] { "apple2", "appleii", "apple ii", "apple iie", "apple iic", "applewin" },
            IsHomeComputer = true,
            SupportsDesktopMouse = false,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.74,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtScanlines,
            CoreOptions = new()
            {
                ["applewin_machine"] = "Apple //e (enhanced)"
            }
        },
        new ConsoleSystem
        {
            Id = "apple2gs",
            Name = "Apple IIGS",
            ShortName = "Apple IIGS",
            Manufacturer = "Apple",
            CoreName = "MAME (Apple IIGS)",
            CoreDllName = "mame_libretro.dll",
            CoreDownloadFile = "mame_libretro.dll.zip",
            ThumbnailSystemName = "Apple - IIGS",
            ThumbnailRepos = Array.Empty<string>(),
            OpenVgdbSystemNames = new[] { "Apple IIGS", "Apple IIgs" },
            AccentColor = "#5C6BC0",
            IconGlyph = "IIgs",
            Extensions = new[] { ".2mg", ".woz", ".hdv", ".po", ".dsk", ".do", ".dc42", ".cmd", ".m3u" },
            RequiredBios = new[] { "apple2gs.zip" },
            Hints = new[] { "apple2gs", "apple iigs", "iigs", "gsos" },
            IsHomeComputer = true,
            SupportsDesktopMouse = true,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.74,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtScanlines,
            CoreOptions = new()
            {
                ["mame_boot_from_cli"] = "enabled",
                ["mame_boot_to_osd"] = "disabled",
                ["mame_boot_to_bios"] = "disabled",
                ["mame_read_config"] = "disabled",
                ["mame_write_config"] = "disabled",
                ["mame_softlists_enable"] = "disabled",
                ["mame_softlists_auto_media"] = "disabled",
                ["mame_mouse_enable"] = "enabled"
            }
        },
        new ConsoleSystem
        {
            Id = "vic20",
            Name = "Commodore VIC-20",
            ShortName = "VIC-20",
            Manufacturer = "Commodore",
            CoreName = "VICE xvic",
            CoreDllName = "vice_xvic_libretro.dll",
            CoreDownloadFile = "vice_xvic_libretro.dll.zip",
            ThumbnailSystemName = "Commodore - VIC-20",
            ThumbnailRepos = new[] { "Commodore_-_VIC-20" },
            OpenVgdbSystemNames = new[] { "Commodore VIC-20", "VIC-20" },
            AccentColor = "#C62828",
            IconGlyph = "VIC",
            Extensions = new[] { ".prg", ".d64", ".g64", ".t64", ".tap", ".crt", ".20", ".40", ".60", ".a0", ".b0", ".m3u" },
            Hints = new[] { "vic20", "vic-20", "xvic" },
            IsHomeComputer = true,
            SupportsDesktopMouse = false,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.72,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtScanlines,
            CoreOptions = new()
            {
                ["vice_vic20_memory_expansions"] = "none",
                ["vice_autoloadwarp"] = "enabled",
                ["vice_drive_true_emulation"] = "enabled"
            }
        },
        new ConsoleSystem
        {
            Id = "plus4",
            Name = "Commodore 16 / Plus/4",
            ShortName = "C16 / Plus/4",
            Manufacturer = "Commodore",
            CoreName = "VICE xplus4",
            CoreDllName = "vice_xplus4_libretro.dll",
            CoreDownloadFile = "vice_xplus4_libretro.dll.zip",
            ThumbnailSystemName = "Commodore - Plus-4",
            ThumbnailRepos = new[] { "Commodore_-_Plus-4" },
            OpenVgdbSystemNames = new[] { "Commodore Plus/4", "Commodore 16" },
            AccentColor = "#546E7A",
            IconGlyph = "+4",
            Extensions = new[] { ".prg", ".d64", ".g64", ".t64", ".tap", ".crt", ".p00", ".m3u" },
            Hints = new[] { "plus4", "plus/4", "c16", "c116", "xplus4" },
            IsHomeComputer = true,
            SupportsDesktopMouse = false,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.72,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtScanlines,
            CoreOptions = new()
            {
                ["vice_autoloadwarp"] = "enabled",
                ["vice_drive_true_emulation"] = "enabled"
            }
        },
        new ConsoleSystem
        {
            Id = "atari800",
            Name = "Atari 800 / XL / XE",
            ShortName = "Atari 8-bit",
            Manufacturer = "Atari",
            CoreName = "Atari800",
            CoreDllName = "atari800_libretro.dll",
            CoreDownloadFile = "atari800_libretro.dll.zip",
            ThumbnailSystemName = "Atari - 8-bit Family",
            ThumbnailRepos = new[] { "Atari_-_8-bit_Family" },
            OpenVgdbSystemNames = new[] { "Atari 8-bit", "Atari 800", "Atari XL" },
            AccentColor = "#D84315",
            IconGlyph = "800",
            Extensions = new[] { ".atr", ".xfd", ".xex", ".car", ".cas", ".atx", ".dcm", ".m3u" },
            RequiredBios = new[] { "atarixl.rom", "ataribas.rom" },
            Hints = new[] { "atari800", "atari 800", "800xl", "130xe", "atari 8-bit" },
            IsHomeComputer = true,
            SupportsDesktopMouse = false,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.74,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtScanlines,
            CoreOptions = new()
            {
                ["atari800_system"] = "800XL (64K)",
                ["atari800_internalbasic"] = "enabled"
            }
        },
        new ConsoleSystem
        {
            Id = "x68000",
            Name = "Sharp X68000",
            ShortName = "X68000",
            Manufacturer = "Sharp",
            CoreName = "PX68k",
            CoreDllName = "px68k_libretro.dll",
            CoreDownloadFile = "px68k_libretro.dll.zip",
            ThumbnailSystemName = "Sharp - X68000",
            ThumbnailRepos = new[] { "Sharp_-_X68000" },
            OpenVgdbSystemNames = new[] { "Sharp X68000", "X68000" },
            AccentColor = "#37474F",
            IconGlyph = "X68K",
            Extensions = new[] { ".dim", ".hdf", ".hdm", ".2hd", ".xdf", ".d88", ".88d", ".m3u" },
            RequiredBios = new[] { @"keropi\iplrom.dat", @"keropi\cgrom.dat" },
            Hints = new[] { "x68000", "x68k", "px68k", "sharp x68000" },
            IsHomeComputer = true,
            SupportsDesktopMouse = true,
            AspectRatio = 4.0 / 3.0,
            BoxAspectRatio = 0.74,
            ControllerStyle = "atari",
            DefaultVideoFilter = VideoFilterMode.CrtScanlines,
            CoreOptions = new()
            {
                ["px68k_cpuspeed"] = "10Mhz",
                ["px68k_ramsize"] = "2MB"
            }
        }
    };

    public static ConsoleSystem? GetById(string id) =>
        AllSystems.FirstOrDefault(s => s.Id == id);

    public static ConsoleSystem? DetectByExtension(string ext) => DetectExt(ext, "");

    private static readonly string[] ColorVectorRomPrefixes =
    {
        "starwars", "esb", "mhavoc", "tempest", "gravitar", "bwidow", "spacduel",
        "quantum", "bradley", "tomahawk", "spacfury", "startrek", "tacscan",
        "zektor", "elim2", "elim4", "aztarac", "cchasm", "boxingb", "demon",
        "qb3", "solarq", "wotw", "alphaone"
    };

    private static readonly string[] MonoVectorRomPrefixes =
    {
        "asteroid", "astdelux", "llander", "bzone", "redbaron", "armora",
        "barrier", "ripoff", "spacewar", "speedfrk", "starcas", "sundance",
        "tailg", "warrior", "omegrace", "starhawk", "deltrace", "lunarba"
    };

    private static readonly string[] ColorVectorTitleKeywords =
    {
        "star wars", "empire strikes back", "major havoc", "tempest", "gravitar",
        "black widow", "space duel", "quantum", "space fury", "star trek",
        "tac/scan", "tac scan", "zektor", "eliminator", "aztarac", "cosmic chasm",
        "boxing bugs", "solar quest", "war of the worlds"
    };

    private static readonly string[] MonoVectorTitleKeywords =
    {
        "asteroids", "lunar lander", "battlezone", "battle zone", "red baron",
        "armor attack", "star castle", "omega race", "starhawk", "space wars",
        "tail gunner", "speed freak", "sundance", "rip off", "delta race"
    };

    public static ArcadeVectorKind DetectArcadeVectorKind(string? romPath, string? title)
    {
        string shortName = !string.IsNullOrEmpty(romPath)
            ? Path.GetFileNameWithoutExtension(romPath).ToLowerInvariant()
            : "";

        if (!string.IsNullOrEmpty(shortName))
        {
            foreach (var p in ColorVectorRomPrefixes)
            {
                if (shortName.Equals(p, StringComparison.Ordinal) ||
                    (shortName.StartsWith(p, StringComparison.Ordinal) && shortName.Length <= p.Length + 3))
                    return ArcadeVectorKind.Color;
            }
            foreach (var p in MonoVectorRomPrefixes)
            {
                if (shortName.Equals(p, StringComparison.Ordinal) ||
                    (shortName.StartsWith(p, StringComparison.Ordinal) && shortName.Length <= p.Length + 3))
                    return ArcadeVectorKind.Monochrome;
            }
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            string norm = title.ToLowerInvariant();
            foreach (var kw in ColorVectorTitleKeywords)
            {
                if (norm.Contains(kw, StringComparison.Ordinal))
                    return ArcadeVectorKind.Color;
            }
            foreach (var kw in MonoVectorTitleKeywords)
            {
                if (norm.Contains(kw, StringComparison.Ordinal))
                    return ArcadeVectorKind.Monochrome;
            }
        }

        return ArcadeVectorKind.None;
    }

    private static readonly (string StemPrefix, string TitleSub)[] KnownTrackballArcadeTitles =
    {
        ("marble",   "marble madness"),
        ("centiped", "centipede"),
        ("milliped", "millipede"),
        ("missile",  "missile command"),
        ("ccastles", "crystal castles"),
        ("tempest",  "tempest"),
        ("arkanoid", "arkanoid"),
        ("tron",     "tron"),
        ("quantum",  "quantum"),
        ("reactor",  "reactor"),
        ("cabal",    "cabal"),
        ("cameltry", "cameltry"),
        ("syvalion", "syvalion"),
        ("ghox",     "ghox"),
        ("plumpop",  "plum pop"),
        ("puzzloop", "puzz loop"),
        ("sprint",   "sprint"),
        ("superoff", "off road"),
        ("offroad",  "off road"),
        ("indyheat", "indy heat"),
        ("polepos",  "pole position"),
        ("wcbowl",   "world class bowling"),
        ("gtg",      "golden tee"),
        ("kicker",   "kicker"),
        ("sinistar", "sinistar")
    };

    private static readonly (string StemPrefix, string TitleSub)[] KnownAnalogFlightArcadeTitles =
    {
        ("starwars", "star wars"),
        ("esb",      "empire strikes back"),
        ("firefox",  "firefox"),
        ("aburner",  "after burner"),
        ("sharrier", "space harrier"),
        ("outrun",   "out run"),
        ("hangon",   "hang-on"),
        ("shangon",  "super hang-on"),
        ("paperboy", "paperboy"),
        ("spyhunt",  "spy hunter"),
        ("opwolf",   "operation wolf"),
        ("othunder", "operation thunderbolt"),
        ("term2",    "terminator 2"),
        ("roadblst", "roadblasters"),
        ("apb",      "all points bulletin"),
        ("harddriv", "hard drivin"),
        ("gloc",     "g-loc"),
        ("nstriker", "night striker"),
        ("gforce",   "galaxy force"),
        ("thndrbld", "thunder blade"),
        ("chasehq",  "chase h.q"),
        ("pdrift",   "power drift"),
        ("stunrun",  "s.t.u.n. runner"),
        ("steeltal", "steel talons"),
        ("hydra",    "hydra")
    };

    public static bool IsLikelyAnalogFlightGame(string romPath, string title)
    {
        string stem = System.IO.Path.GetFileNameWithoutExtension(romPath ?? "").ToLowerInvariant();
        string normTitle = (title ?? "").ToLowerInvariant();
        foreach (var (prefix, titleSub) in KnownAnalogFlightArcadeTitles)
        {
            if ((!string.IsNullOrEmpty(stem) && stem.StartsWith(prefix, StringComparison.Ordinal)) ||
                normTitle.Contains(titleSub, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public static bool IsLikelyTrackballGame(string romPath, string title)
    {
        string stem = System.IO.Path.GetFileNameWithoutExtension(romPath ?? "").ToLowerInvariant();
        string normTitle = (title ?? "").ToLowerInvariant();
        foreach (var (prefix, titleSub) in KnownTrackballArcadeTitles)
        {
            if ((!string.IsNullOrEmpty(stem) && stem.StartsWith(prefix, StringComparison.Ordinal)) ||
                normTitle.Contains(titleSub, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}
