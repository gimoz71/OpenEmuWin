using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace OpenEmuWin.Models;

/// <summary>
/// RetroPad logical button IDs matching libretro.h RETRO_DEVICE_ID_JOYPAD_*
/// </summary>
public enum RetroButton : uint
{
    B = 0,
    Y = 1,
    Select = 2,
    Start = 3,
    Up = 4,
    Down = 5,
    Left = 6,
    Right = 7,
    A = 8,
    X = 9,
    L = 10,
    R = 11,
    L2 = 12,
    R2 = 13,
    L3 = 14,
    R3 = 15,
    LStickUp = 16,
    LStickDown = 17,
    LStickLeft = 18,
    LStickRight = 19,
    RStickUp = 20,
    RStickDown = 21,
    RStickLeft = 22,
    RStickRight = 23
}

public class InputMappingProfile
{
    public Dictionary<RetroButton, Key> KeyboardMap { get; set; } = DefaultKeyboardMap();
    public Dictionary<RetroButton, string> GamepadMap { get; set; } = DefaultGamepadMap();

    public static Dictionary<RetroButton, Key> DefaultKeyboardMap() => new()
    {
        [RetroButton.Up] = Key.Up,
        [RetroButton.Down] = Key.Down,
        [RetroButton.Left] = Key.Left,
        [RetroButton.Right] = Key.Right,
        [RetroButton.A] = Key.X,
        [RetroButton.B] = Key.Z,
        [RetroButton.X] = Key.S,
        [RetroButton.Y] = Key.A,
        [RetroButton.L] = Key.Q,
        [RetroButton.R] = Key.W,
        [RetroButton.L2] = Key.D1,
        [RetroButton.R2] = Key.D2,
        [RetroButton.Start] = Key.Enter,
        [RetroButton.Select] = Key.RightShift,
        [RetroButton.LStickUp] = Key.T,
        [RetroButton.LStickDown] = Key.G,
        [RetroButton.LStickLeft] = Key.F,
        [RetroButton.LStickRight] = Key.H,
        [RetroButton.RStickUp] = Key.I,
        [RetroButton.RStickDown] = Key.K,
        [RetroButton.RStickLeft] = Key.J,
        [RetroButton.RStickRight] = Key.L,
    };

    public static Dictionary<RetroButton, string> DefaultGamepadMapFor(string? systemId)
    {
        var map = DefaultGamepadMap();
        if (string.Equals(systemId, "n64", System.StringComparison.OrdinalIgnoreCase))
        {
            map[RetroButton.Up] = "PovUp";
            map[RetroButton.Down] = "PovDown";
            map[RetroButton.Left] = "PovLeft";
            map[RetroButton.Right] = "PovRight";
            map[RetroButton.B] = "Btn2";
            map[RetroButton.A] = "Btn1";
            map[RetroButton.Y] = "Btn1";
            map[RetroButton.X] = "Btn3";
            map[RetroButton.L] = "Btn4";
            map[RetroButton.R] = "Btn5";
            map[RetroButton.L2] = "Btn6";
            map[RetroButton.R2] = "Btn7";
            map[RetroButton.Select] = "Btn8";
            map[RetroButton.Start] = "Btn12";
            map[RetroButton.LStickUp] = "AxisY-";
            map[RetroButton.LStickDown] = "AxisY+";
            map[RetroButton.LStickLeft] = "AxisX-";
            map[RetroButton.LStickRight] = "AxisX+";
            map[RetroButton.RStickUp] = "Btn9";
            map[RetroButton.RStickDown] = "Btn3";
            map[RetroButton.RStickLeft] = "Btn0";
            map[RetroButton.RStickRight] = "Btn8";
        }
        return map;
    }

    public static Dictionary<RetroButton, string> DefaultGamepadMap() => new()
    {
        [RetroButton.Up] = "AxisY-",
        [RetroButton.Down] = "AxisY+",
        [RetroButton.Left] = "AxisX-",
        [RetroButton.Right] = "AxisX+",
        [RetroButton.B] = "Btn0",
        [RetroButton.A] = "Btn1",
        [RetroButton.Y] = "Btn2",
        [RetroButton.X] = "Btn3",
        [RetroButton.L] = "Btn4",
        [RetroButton.R] = "Btn5",
        [RetroButton.L2] = "Btn6",
        [RetroButton.R2] = "Btn7",
        [RetroButton.Select] = "Btn8",
        [RetroButton.Start] = "Btn9",
        [RetroButton.LStickUp] = "AxisY-",
        [RetroButton.LStickDown] = "AxisY+",
        [RetroButton.LStickLeft] = "AxisX-",
        [RetroButton.LStickRight] = "AxisX+",
        [RetroButton.RStickUp] = "AxisR-",
        [RetroButton.RStickDown] = "AxisR+",
        [RetroButton.RStickLeft] = "AxisZ-",
        [RetroButton.RStickRight] = "AxisZ+",
    };
}

public sealed class CrtGameEffectOverride
{
    public double? CrtBloom { get; set; }
    public double? CrtBloomSpread { get; set; }
    public double? CrtGlassGlare { get; set; }
}

public class AppSettings
{
    public List<string> EnabledSystems { get; set; } = new()
    {
        "nes", "snes", "gba", "gb", "genesis", "sms", "nds", "psx", "arcade", "dos", "amiga", "c64", "scummvm",
        "msx", "zxspectrum", "atarist", "amstradcpc", "apple2", "apple2gs", "vic20", "plus4", "atari800", "x68000"
    };

    public List<string> RomFolders { get; set; } = new();
    public bool ScanOnStartup { get; set; } = true;
    public bool CopyRomsToLibrary { get; set; } = true;
    public List<string> RemovedRomPaths { get; set; } = new();
    public Dictionary<string, string> SelectedCores { get; set; } = new();

    public VideoFilterMode VideoFilter { get; set; } = VideoFilterMode.CrtScanlines;
    public Dictionary<string, VideoFilterMode> SystemVideoFilters { get; set; } = new();
    public const double DefaultVectorBeamWidth = 0.50;
    public const double DefaultVectorGlow = 1.00;
    public const double DefaultVectorFlicker = 0.50;
    public const double DefaultVectorPersistence = 0.68;
    public const double DefaultRfTuning = 0.22;
    public const double DefaultRfNoise = 0.24;
    public const double DefaultRfChromaGhost = 0.35;
    public const double DefaultInterlaceFlicker = 0.65;
    public const double DefaultBezelReflectionIntensity = 0.30;
    public const double DefaultBezelReflectionSoftness = 0.50;
    public const double DefaultBezelReflectionSpread = 1.00;
    public const int DefaultBezelReflectionQuality = 4; // 0=384p, 1=576p, 2=768p, 3=1024p, 4=2048p
    public const double DefaultCrtBloom = 0.05;
    public const double DefaultCrtBloomSpread = 0.50;
    public const double DefaultCrtGlassGlare = 0.20;
    public const double DefaultLedVisorGlow = 0.18;
    public const double DefaultLedVisorSpread = 0.35;
    public double RfTuning { get; set; } = DefaultRfTuning;
    public double RfNoise { get; set; } = DefaultRfNoise;
    public double RfChromaGhost { get; set; } = DefaultRfChromaGhost;
    public double InterlaceFlicker { get; set; } = DefaultInterlaceFlicker;
    public double BezelReflectionIntensity { get; set; } = DefaultBezelReflectionIntensity;
    public double BezelReflectionSoftness { get; set; } = DefaultBezelReflectionSoftness;
    public double BezelReflectionSpread { get; set; } = DefaultBezelReflectionSpread;
    public int BezelReflectionQuality { get; set; } = DefaultBezelReflectionQuality;
    public double CrtBloom { get; set; } = DefaultCrtBloom;
    public double CrtBloomSpread { get; set; } = DefaultCrtBloomSpread;
    public double CrtGlassGlare { get; set; } = DefaultCrtGlassGlare;
    public double LedVisorGlow { get; set; } = DefaultLedVisorGlow;
    public double LedVisorSpread { get; set; } = DefaultLedVisorSpread;
    public Dictionary<string, CrtGameEffectOverride> GameCrtEffectOverrides { get; set; } = new();

    public double GetEffectiveLedVisorGlow(string? gameId)
    {
        if (!string.IsNullOrEmpty(gameId) &&
            GameCrtEffectOverrides != null &&
            GameCrtEffectOverrides.TryGetValue(gameId, out var ov) &&
            ov.CrtBloom.HasValue)
            return Math.Clamp(ov.CrtBloom.Value, 0.0, 1.0);
        return Math.Clamp(LedVisorGlow, 0.0, 1.0);
    }

    public double GetEffectiveLedVisorSpread(string? gameId)
    {
        if (!string.IsNullOrEmpty(gameId) &&
            GameCrtEffectOverrides != null &&
            GameCrtEffectOverrides.TryGetValue(gameId, out var ov) &&
            ov.CrtBloomSpread.HasValue)
            return Math.Clamp(ov.CrtBloomSpread.Value, 0.0, 1.0);
        return Math.Clamp(LedVisorSpread, 0.0, 1.0);
    }

    public double GetEffectiveCrtBloom(string? gameId)
    {
        if (!string.IsNullOrEmpty(gameId) &&
            GameCrtEffectOverrides != null &&
            GameCrtEffectOverrides.TryGetValue(gameId, out var ov) &&
            ov.CrtBloom.HasValue)
            return Math.Clamp(ov.CrtBloom.Value, 0.0, 1.0);
        return Math.Clamp(CrtBloom, 0.0, 1.0);
    }

    public double GetEffectiveCrtBloomSpread(string? gameId)
    {
        if (!string.IsNullOrEmpty(gameId) &&
            GameCrtEffectOverrides != null &&
            GameCrtEffectOverrides.TryGetValue(gameId, out var ov) &&
            ov.CrtBloomSpread.HasValue)
            return Math.Clamp(ov.CrtBloomSpread.Value, 0.0, 1.0);
        return Math.Clamp(CrtBloomSpread, 0.0, 1.0);
    }

    public double GetEffectiveCrtGlassGlare(string? gameId)
    {
        if (!string.IsNullOrEmpty(gameId) &&
            GameCrtEffectOverrides != null &&
            GameCrtEffectOverrides.TryGetValue(gameId, out var ov) &&
            ov.CrtGlassGlare.HasValue)
            return Math.Clamp(ov.CrtGlassGlare.Value, 0.0, 1.0);
        return Math.Clamp(CrtGlassGlare, 0.0, 1.0);
    }

    public bool HasGameCrtOverride(string? gameId)
    {
        return !string.IsNullOrEmpty(gameId) &&
               GameCrtEffectOverrides != null &&
               GameCrtEffectOverrides.TryGetValue(gameId, out var ov) &&
               (ov.CrtBloom.HasValue || ov.CrtBloomSpread.HasValue || ov.CrtGlassGlare.HasValue);
    }

    public void SetGameCrtOverride(string gameId, Action<CrtGameEffectOverride> mutator)
    {
        if (string.IsNullOrEmpty(gameId)) return;
        GameCrtEffectOverrides ??= new();
        if (!GameCrtEffectOverrides.TryGetValue(gameId, out var ov))
        {
            ov = new CrtGameEffectOverride();
            GameCrtEffectOverrides[gameId] = ov;
        }
        mutator(ov);
    }

    public void ClearGameCrtOverride(string gameId)
    {
        if (string.IsNullOrEmpty(gameId) || GameCrtEffectOverrides == null) return;
        GameCrtEffectOverrides.Remove(gameId);
    }
    public bool CaptureFilteredScreenshots { get; set; } = false;
    public bool CrtAudioFilter { get; set; } = false;
    public bool EnableCrtWarmup { get; set; } = true;
    public string GridSortColumn { get; set; } = "title";
    public bool GridSortDesc { get; set; } = false;
    public bool ShowOnlyPopulatedSystems { get; set; } = false;
    public bool GroupGameVariants { get; set; } = true;
    public string LibraryViewMode { get; set; } = "grid";
    public string ShelfTheme { get; set; } = "walnut"; // "walnut" | "hightech"
    public const string DefaultArcadeVectorResolution = "1280x960";

    public static readonly (string Value, string Label)[] ArcadeVectorResolutionChoices =
    {
        ("auto",      "Auto (Risoluzione Display 4:3)"),
        ("1024x768",  "1024 × 768"),
        ("1280x960",  "1280 × 960 (Predefinita)"),
        ("1440x1080", "1440 × 1080 (Full HD 4:3)"),
        ("1600x1200", "1600 × 1200"),
        ("1920x1440", "1920 × 1440 (QHD 2K 4:3)"),
        ("2880x2160", "2880 × 2160 (4K UHD 4:3)")
    };

    public static string ResolveArcadeVectorResolution(string? setting, int screenPhysicalHeight, bool isMame2003Plus = false)
    {
        string raw = string.IsNullOrWhiteSpace(setting) ? DefaultArcadeVectorResolution : setting.Trim().ToLowerInvariant();
        string res = raw switch
        {
            "auto" => screenPhysicalHeight >= 1400 ? "1920x1440"
                    : screenPhysicalHeight >= 1050 ? "1440x1080"
                    : "1280x960",
            "1024x768" or "1280x960" or "1440x1080" or "1600x1200" or "1920x1440" or "2880x2160" => raw,
            _ => DefaultArcadeVectorResolution
        };
        if (isMame2003Plus && res == "2880x2160")
            return "2048x1536";
        return res;
    }

    public VectorDisplayStyle VectorStyle { get; set; } = VectorDisplayStyle.VectorCrtP4;
    public VectorDisplayStyle ArcadeVectorStyle { get; set; } = VectorDisplayStyle.VectorCrtColor;
    public string ArcadeVectorResolution { get; set; } = DefaultArcadeVectorResolution;
    public double VectorBeamWidth { get; set; } = DefaultVectorBeamWidth;
    public double VectorGlow { get; set; } = DefaultVectorGlow;
    public double VectorFlicker { get; set; } = DefaultVectorFlicker;
    public double VectorPersistence { get; set; } = DefaultVectorPersistence;
    public Dictionary<string, bool> GameVectorOverrides { get; set; } = new();
    public Dictionary<string, string> GameVectorResolutionOverrides { get; set; } = new();

    public string GetArcadeVectorResolutionSetting(string? gameId)
    {
        if (!string.IsNullOrEmpty(gameId) &&
            GameVectorResolutionOverrides != null &&
            GameVectorResolutionOverrides.TryGetValue(gameId, out var ov) &&
            !string.IsNullOrWhiteSpace(ov))
            return ov;
        return ArcadeVectorResolution;
    }
    public bool MaintainAspectRatio { get; set; } = true;
    public bool IntegerScaling { get; set; } = false;
    public bool AutoSaveOnExit { get; set; } = true;
    public bool SeparateGameWindow { get; set; } = true;
    public bool StartGamesInFullscreen { get; set; } = false;
    public bool AutoFetchBoxArt { get; set; } = true;
    /// <summary>Preferred cover art region order: "eu_us_jp", "us_eu_jp", or "jp_us_eu".</summary>
    public string CoverRegionPriority { get; set; } = "eu_us_jp";
    /// <summary>Optional SteamGridDB API key for HD vertical grid covers.</summary>
    public string SteamGridDbApiKey { get; set; } = "";
    public double Volume { get; set; } = 0.85;
    public double CoverZoom { get; set; } = 165.0;
    public Dictionary<string, InputMappingProfile> SystemControls { get; set; } = new();
    public Dictionary<string, Dictionary<int, InputMappingProfile>> SystemExtraPortControls { get; set; } = new();
    public Dictionary<string, string> PortDeviceAssignments { get; set; } = new();
    public Dictionary<string, bool> GameTrackballOverrides { get; set; } = new();
    public Dictionary<string, double> GameTrackballSensitivity { get; set; } = new();
    public Dictionary<string, bool> GameInvertYOverrides { get; set; } = new();
    public Dictionary<string, double> GameAnalogGainOverrides { get; set; } = new();
    public Dictionary<string, double> GameAnalogDeadzoneOverrides { get; set; } = new();
    public Dictionary<string, double> GameAnalogAntiDeadzoneOverrides { get; set; } = new();
    public Dictionary<string, double> GameAnalogTrimXOverrides { get; set; } = new();
    public Dictionary<string, double> GameAnalogTrimYOverrides { get; set; } = new();
    public int AnalogZeroOffsetX { get; set; } = 0;
    public int AnalogZeroOffsetY { get; set; } = 0;
    public double DefaultTrackballSensitivity { get; set; } = 1.0;
    public bool TrackballExclusiveCapture { get; set; } = true;
    public bool TrackballMouseClickFire { get; set; } = true;
    public Dictionary<string, bool> GamePsxAnalogOverrides { get; set; } = new();
    public Dictionary<string, string> GameCoreOverrides { get; set; } = new();
    public Dictionary<string, Dictionary<string, string>> SystemHardwareOptions { get; set; } = new();
    public Dictionary<string, Dictionary<string, string>> GameHardwareOptions { get; set; } = new();

    public static bool SupportsHardwareConfig(string? systemId) =>
        systemId is "amiga" or "dos" or "c64" or "msx" or "zxspectrum" or "atarist" or "amstradcpc"
            or "apple2" or "apple2gs" or "vic20" or "plus4" or "atari800" or "x68000";

    public void ApplyHardwareOverrides(string systemId, string? gameId, IDictionary<string, string> target)
    {
        if (SystemHardwareOptions != null && SystemHardwareOptions.TryGetValue(systemId, out var sysOpts))
        {
            foreach (var kv in sysOpts)
            {
                if (!string.IsNullOrEmpty(kv.Value))
                    target[kv.Key] = kv.Value;
            }
        }
        if (!string.IsNullOrEmpty(gameId) && GameHardwareOptions != null && GameHardwareOptions.TryGetValue(gameId, out var gameOpts))
        {
            foreach (var kv in gameOpts)
            {
                if (!string.IsNullOrEmpty(kv.Value))
                    target[kv.Key] = kv.Value;
            }
        }
    }

    // Per-game Overlays (Vectrex films, Arcade artwork/bezels, Odyssey2 / custom PNGs)
    public bool AutoFetchOverlays { get; set; } = true;
    public bool EnableDeviceBezels { get; set; } = true;
    public bool BezelOnlyInFullscreen { get; set; } = false;
    public Dictionary<string, string> GameDeviceBezelOverrides { get; set; } = new();
    public Dictionary<string, bool> GameOverlayOverrides { get; set; } = new();
    public Dictionary<string, double> GameOverlayOpacityOverrides { get; set; } = new();
    public Dictionary<string, string> GameCustomOverlays { get; set; } = new();

    // Optional RetroAchievements Web API integration
    public bool RetroAchievementsEnabled { get; set; } = false;
    public string RetroAchievementsUsername { get; set; } = "";
    public string RetroAchievementsApiKey { get; set; } = "";

    public VideoFilterMode GetVideoFilterFor(ConsoleSystem? system)
    {
        if (system == null) return VideoFilter;
        if (SystemVideoFilters != null && SystemVideoFilters.TryGetValue(system.Id, out var mode))
            return mode;
        return system.DefaultVideoFilter;
    }

    public void SetVideoFilterFor(string systemId, VideoFilterMode mode)
    {
        SystemVideoFilters ??= new();
        SystemVideoFilters[systemId] = mode;
    }

    public InputMappingProfile GetControlsFor(string systemId, int port = 0)
    {
        if (port <= 0)
        {
            if (!SystemControls.TryGetValue(systemId, out var profile))
            {
                profile = new InputMappingProfile();
                SystemControls[systemId] = profile;
            }
            EnsureProfileMaps(profile, systemId);
            return profile;
        }

        SystemExtraPortControls ??= new();
        if (!SystemExtraPortControls.TryGetValue(systemId, out var portDict))
        {
            portDict = new Dictionary<int, InputMappingProfile>();
            SystemExtraPortControls[systemId] = portDict;
        }
        if (!portDict.TryGetValue(port, out var extra))
        {
            extra = new InputMappingProfile();
            portDict[port] = extra;
        }
        EnsureProfileMaps(extra, systemId);
        return extra;
    }

    private static void EnsureProfileMaps(InputMappingProfile profile, string? systemId = null)
    {
        if (profile.KeyboardMap == null || profile.KeyboardMap.Count == 0)
            profile.KeyboardMap = InputMappingProfile.DefaultKeyboardMap();
        else
        {
            foreach (var kv in InputMappingProfile.DefaultKeyboardMap())
                if ((uint)kv.Key >= 16 && !profile.KeyboardMap.ContainsKey(kv.Key))
                    profile.KeyboardMap[kv.Key] = kv.Value;
        }
        if (profile.GamepadMap == null || profile.GamepadMap.Count == 0)
            profile.GamepadMap = InputMappingProfile.DefaultGamepadMapFor(systemId);
        else
        {
            foreach (var kv in InputMappingProfile.DefaultGamepadMapFor(systemId))
                if ((uint)kv.Key >= 16 && !profile.GamepadMap.ContainsKey(kv.Key))
                    profile.GamepadMap[kv.Key] = kv.Value;
        }
    }

    public string GetPortDevice(string systemId, int port)
    {
        PortDeviceAssignments ??= new();
        return PortDeviceAssignments.TryGetValue($"{systemId}:{port}", out var dev) && !string.IsNullOrWhiteSpace(dev)
            ? dev
            : "auto";
    }

    public void SetPortDevice(string systemId, int port, string deviceId)
    {
        PortDeviceAssignments ??= new();
        PortDeviceAssignments[$"{systemId}:{port}"] = string.IsNullOrWhiteSpace(deviceId) ? "auto" : deviceId;
    }
}
