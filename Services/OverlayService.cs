using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

public record OverlayFetchResult(string? LocalImagePath, string? SourceName, bool InstalledMameArtwork = false);

/// <summary>
/// Discovers, downloads, and caches game overlays (Vectrex colored screen films,
/// Arcade MAME artwork / bezels, Odyssey2 / custom PNG overlays) on demand.
/// </summary>
public class OverlayService
{
    private static readonly HttpClient _http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private readonly string _overlaysDir;
    private readonly string _treesDir;
    private readonly string _biosDir;

    private readonly ConcurrentDictionary<string, List<string>> _treeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _treeLocks = new(StringComparer.OrdinalIgnoreCase);
    private bool _githubApiRateLimited;

    public OverlayService(string baseDataDir, string systemBiosDir)
    {
        _overlaysDir = Path.Combine(baseDataDir, "Overlays");
        _treesDir = Path.Combine(baseDataDir, "Cache", "trees");
        _biosDir = systemBiosDir;
        Directory.CreateDirectory(_overlaysDir);
        Directory.CreateDirectory(_treesDir);

        if (!_http.DefaultRequestHeaders.UserAgent.ToString().Contains("OpenEmuWin"))
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenEmuWin/1.0 (+https://github.com/gimoz71/OpenEmuWin)");
    }

    private static readonly Dictionary<string, string> DuimonSystemPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["atari2600"] = "Logo/Atari_2600/2600.png",
        ["atari5200"] = "Logo/Atari_5200/5200.png",
        ["atari7800"] = "Logo/Atari_7800/7800.png",
        ["intellivision"] = "Logo/Mattel_Intellivision/Intellivision.png",
        ["colecovision"] = "Logo/ColecoVision/ColecoVision.png",
        ["odyssey2"] = "Logo/Magnavox_Odyssey_2/Odyssey2.png",
        ["nes"] = "Logo/Nintendo_NES/NES.png",
        ["fds"] = "Logo/Nintendo_Famicom/Famicom.png",
        ["snes"] = "Logo/Nintendo_SNES/SNES.png",
        ["genesis"] = "Logo/SEGA_Genesis/Genesis.png",
        ["sms"] = "Logo/SEGA_Master_System/SMS.png",
        ["n64"] = "Logo/Nintendo_N64/N64.png",
        ["psx"] = "Logo/SONY_Playstation/Playstation.png",
        ["saturn"] = "Logo/SEGA_Saturn/Saturn.png",
        ["dc"] = "Logo/SEGA_Dreamcast/Dreamcast.png",
        ["gc"] = "Logo/Nintendo_Gamecube/Gamecube.png",
        ["pce"] = "Logo/NEC_PC_Engine/PC_Engine.png",
        ["pcfx"] = "Logo/NEC_PC-FX/PC-FX.png",
        ["3do"] = "Logo/Panasonic_3DO/3DO.png",
        ["jaguar"] = "Logo/Atari_Jaguar/Jaguar.png",
        ["amiga"] = "Logo/Amiga_A500_Plus/A500_Monitor.png",
        ["c64"] = "Logo/Commodore_64C/64C_Monitor.png",
        ["atarist"] = "Logo/Atari_ST/Atari_ST_Monitor.png",
        ["msx"] = "Logo/MSX/MSX.png",
        ["msx2"] = "Logo/MSX2/MSX2.png",
        ["zxspectrum"] = "Logo/Sinclair_ZX_Spectrum/ZX_Spectrum_Monitor.png",
        ["zxspectrum_p2"] = "Logo/Sinclair_ZX_Spectrum_+2/Spectrum2_Monitor.png",
        ["zxspectrum_p3"] = "Logo/Sinclair_ZX_Spectrum_+3/Spectrum3_Monitor.png",
        ["amstradcpc"] = "Logo/Amstrad_CPC/CPC6128_Monitor.png",
        ["amstradcpc_464"] = "Logo/Amstrad_CPC/CPC464_Monitor.png",
        ["apple2"] = "Logo/Apple_IIe/Apple_IIe_Monitor.png",
        ["apple2_orig"] = "Logo/Apple_II/Apple_II.png",
        ["apple2_mono"] = "Logo/Apple_IIe/Apple_IIe_Monochrome_Monitor.png",
        ["apple2gs"] = "Logo/Apple_IIgs/Apple_IIgs_Monitor.png",
        ["apple2gs_woz"] = "Logo/Apple_IIgs_Woz/Apple_IIgs_Woz.png",
        ["atari800"] = "Logo/Atari_800/Atari_800_Monitor.png",
        ["atari800_xe"] = "Logo/Atari_XE/Atari_XE_Monitor.png",
        ["x68000"] = "Logo/Sharp_x68000/x68000_Monitor.png",
        ["x68000_expert"] = "Logo/Sharp_x68000/x68000_Expert_Monitor.png",
        ["dos"] = "Logo/DOSBox/DOSBox_Monitor.png",
        ["dos_xt"] = "Logo/IBM_5150/5153.png",
        ["gb"] = "Logo/Nintendo_Game_Boy/Gameboy_DMG01.png",
        ["gba"] = "Logo/Nintendo_GBA/GBA.png",
        ["gg"] = "Logo/SEGA_Game_Gear/Game_Gear.png",
        ["lynx"] = "Logo/Atari_Lynx/Lynx.png",
        ["ngp"] = "Logo/Neo_Geo_Pocket_Color/NGPC.png",
        ["wswan"] = "Logo/Bandai_WonderSwan_Color/WSC.png",
        ["nds"] = "Logo/Nintendo_NDS/NDS.png",
        ["psp"] = "Logo/SONY_PSP/PSP.png",
        ["virtualboy"] = "Logo/Nintendo_Virtual_Boy/Virtual_Boy.png",
        ["vectrex"] = "Logo/GCE_Vectrex_Zoomed/Mega.png",

        // Shared TV variants selectable from HUD
        ["Duimon_TV_Wood"] = "Logo/TV/TV7_Wood.png",
        ["Duimon_TV_Retro"] = "Logo/TV/TV2.png",
        ["Duimon_TV_Modern"] = "Logo/TV/TV3.png"
    };

    // High-resolution external system bezels hosted outside Duimon's repo (TheNamec 4K & OpenEmuWin custom)
    private static readonly Dictionary<string, string> ExternalSystemBezelUrls = new(StringComparer.OrdinalIgnoreCase)
    {
        ["c64_breadbin"] = "https://raw.githubusercontent.com/TheNamec/megabezel-commodore-pack/master/res/thenamec/scenes/Commodore_C64-Breadbin/assets/overlay_curved_day.png",
        ["vic20"] = "https://raw.githubusercontent.com/TheNamec/megabezel-commodore-pack/master/res/thenamec/scenes/Commodore_VIC20-Mark2/assets/overlay_curved_day.png",
        ["plus4"] = "https://raw.githubusercontent.com/TheNamec/megabezel-commodore-pack/master/res/thenamec/scenes/Commodore_C16/assets/overlay_curved_day.png",
        ["amiga_a1000"] = "https://raw.githubusercontent.com/TheNamec/megabezel-commodore-pack/master/res/thenamec/scenes/Commodore_Amiga1000/assets/overlay_curved_day.png",
        ["amiga_a600"] = "https://raw.githubusercontent.com/TheNamec/megabezel-commodore-pack/master/res/thenamec/scenes/Commodore_Amiga600/assets/overlay_curved_day.png",
        ["amiga_a1200"] = "https://raw.githubusercontent.com/TheNamec/megabezel-commodore-pack/master/res/thenamec/scenes/Commodore_Amiga1200/assets/overlay_curved_day.png",
        ["amiga_cd32"] = "https://raw.githubusercontent.com/TheNamec/megabezel-commodore-pack/master/res/thenamec/scenes/Commodore_AmigaCD32/assets/overlay_curved_day.png",
        ["amiga_a4000"] = "https://raw.githubusercontent.com/gimoz71/OpenEmuWin/main/Assets/Custom/Bezels/amiga_a4000.png",
        ["dos_300gl"] = "https://raw.githubusercontent.com/gimoz71/OpenEmuWin/main/Assets/Custom/Bezels/dos_300gl.png",
        ["apple2_iic"] = "https://raw.githubusercontent.com/gimoz71/OpenEmuWin/main/Assets/Custom/Bezels/apple_iic.png"
    };

    public string? FindCachedSystemDuimonBezel(ConsoleSystem? system, string? overrideKey = null)
    {
        string? lookup = ResolveDuimonLookupKey(system, overrideKey);
        if (lookup == null) return null;

        string dir = Path.Combine(_overlaysDir, "_system");
        string path = Path.Combine(dir, $"{DataTaxonomyService.SanitizePortableName(lookup, "bezel", 48)}.png");
        return File.Exists(path) ? path : null;
    }

    public async Task<string?> EnsureSystemDuimonBezelAsync(
        ConsoleSystem? system,
        string? overrideKey = null,
        CancellationToken ct = default)
    {
        string? lookup = ResolveDuimonLookupKey(system, overrideKey);
        if (lookup == null)
            return null;

        string dir = Path.Combine(_overlaysDir, "_system");
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, $"{DataTaxonomyService.SanitizePortableName(lookup, "bezel", 48)}.png");
        if (File.Exists(target))
            return target;

        string? url = null;
        if (ExternalSystemBezelUrls.TryGetValue(lookup, out string? extUrl))
            url = extUrl;
        else if (DuimonSystemPaths.TryGetValue(lookup, out string? relPath))
            url = $"https://raw.githubusercontent.com/Duimon/Retroarch-Overlays/master/{relPath}";

        return url != null && await DownloadPngAsync(url, target, ct) ? target : null;
    }

    private static string? ResolveDuimonLookupKey(ConsoleSystem? system, string? overrideKey)
    {
        if (!string.IsNullOrWhiteSpace(overrideKey) &&
            !string.Equals(overrideKey, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            if (DuimonSystemPaths.ContainsKey(overrideKey) ||
                ExternalSystemBezelUrls.ContainsKey(overrideKey))
                return overrideKey;
            if (string.Equals(overrideKey, "Duimon_System", StringComparison.OrdinalIgnoreCase) &&
                system != null && (DuimonSystemPaths.ContainsKey(system.Id) || ExternalSystemBezelUrls.ContainsKey(system.Id)))
                return system.Id;
            return null;
        }

        if (system != null && (DuimonSystemPaths.ContainsKey(system.Id) || ExternalSystemBezelUrls.ContainsKey(system.Id)))
            return system.Id;

        return null;
    }

    public string GetSystemOverlayDir(string systemId)
    {
        string dir = Path.Combine(_overlaysDir, systemId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string? FindCachedOverlay(GameEntry game, AppSettings? settings = null)
    {
        if (settings?.GameCustomOverlays != null &&
            settings.GameCustomOverlays.TryGetValue(game.Id, out var customPath) &&
            !string.IsNullOrWhiteSpace(customPath) &&
            File.Exists(customPath))
            return customPath;

        string sysDir = GetSystemOverlayDir(game.SystemId);
        string portableName = DataTaxonomyService.SanitizePortableName(game.Title, game.Id);
        string byTitle = Path.Combine(sysDir, $"{portableName}.png");
        if (File.Exists(byTitle)) return byTitle;

        string byId = Path.Combine(sysDir, $"{game.Id}.png");
        if (File.Exists(byId)) return byId;

        string romBase = Path.GetFileNameWithoutExtension(game.RomPath);
        if (!string.IsNullOrWhiteSpace(romBase))
        {
            string byRom = Path.Combine(sysDir, $"{romBase}.png");
            if (File.Exists(byRom)) return byRom;
        }
        return null;
    }

    /// <summary>
    /// Resolves the <see cref="BezelLayout"/> for a game (custom PNG, cached PNG, or MAME <c>.lay</c> artwork).
    /// Returns null if no overlay exists or if an auto-fetched cabinet bezel mismatches the game's TATE orientation.
    /// </summary>
    public BezelLayout? ResolveBezelLayout(
        GameEntry game,
        AppSettings? settings = null,
        bool? isVerticalGame = null)
    {
        if (settings?.GameCustomOverlays != null &&
            settings.GameCustomOverlays.TryGetValue(game.Id, out var customPath) &&
            !string.IsNullOrWhiteSpace(customPath) &&
            File.Exists(customPath))
        {
            return BezelLayoutParser.LoadForImage(customPath, forceScreenFilm: false, sourceName: "Custom");
        }

        string? cached = FindCachedOverlay(game, settings);
        if (cached != null)
        {
            NormalizedRect? known = string.Equals(game.SystemId, "vectrex", StringComparison.OrdinalIgnoreCase)
                ? BezelLayoutParser.GceVectrexZoomedScreenRect
                : null;
            var layout = BezelLayoutParser.LoadForImage(cached, forceScreenFilm: false, sourceName: "Cache", knownScreenRect: known);
            if (layout != null &&
                isVerticalGame.HasValue &&
                layout.Kind == BezelKind.CabinetBezel &&
                layout.IsVerticalScreen != isVerticalGame.Value)
            {
                return null;
            }
            if (layout != null)
                return layout;
        }

        if (string.Equals(game.SystemId, "arcade", StringComparison.OrdinalIgnoreCase))
        {
            string cleanRom = Path.GetFileNameWithoutExtension(game.RomPath).Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(cleanRom))
            {
                string overlaysMameDir = Path.Combine(GetSystemOverlayDir("arcade"), "mame", cleanRom);
                string arcadeBiosDir = DataTaxonomyService.GetSystemBiosDir(_biosDir, "arcade", create: false);
                string biosMameDir = Path.Combine(arcadeBiosDir, "mame", "artwork", cleanRom);
                string biosM2003Dir = Path.Combine(arcadeBiosDir, "mame2003-plus", "artwork", cleanRom);

                // For raster games, migrate any MAME artwork out of BIOS\arcade\...\artwork
                // into Overlays\arcade\mame\<rom> so MAME cores never render it into the game framebuffer.
                if (isVerticalGame.HasValue || Directory.Exists(biosMameDir))
                {
                    MigrateMameDirToOverlays(biosMameDir, overlaysMameDir);
                    MigrateMameDirToOverlays(biosM2003Dir, overlaysMameDir);
                }

                foreach (string artDir in new[] { overlaysMameDir, biosMameDir, biosM2003Dir })
                {
                    var layout = BezelLayoutParser.TryLoadFromMameArtworkDir(artDir, "MAME Artwork");
                    if (layout != null)
                    {
                        if (isVerticalGame.HasValue &&
                            layout.Kind == BezelKind.CabinetBezel &&
                            layout.IsVerticalScreen != isVerticalGame.Value)
                        {
                            continue;
                        }
                        return layout;
                    }
                }
            }
        }

        return null;
    }

    public async Task<OverlayFetchResult> EnsureOverlayForGameAsync(
        GameEntry game,
        ConsoleSystem system,
        bool forceRefresh = false,
        CancellationToken ct = default,
        bool? isVerticalGame = null)
    {
        string? existing = FindCachedOverlay(game);
        if (!forceRefresh)
        {
            var resolved = ResolveBezelLayout(game, null, isVerticalGame);
            if (resolved != null)
                return new OverlayFetchResult(resolved.ImagePath, resolved.SourceName ?? "Cache");
        }

        string romBase = Path.GetFileNameWithoutExtension(game.RomPath);
        string sysDir = GetSystemOverlayDir(system.Id);
        string targetPng = DataTaxonomyService.AllocateUniqueFilePath(sysDir, game.Title, ".png", currentOwnedPath: existing);

        if (system.Id == "vectrex")
        {
            var res = await FetchVectrexOverlayAsync(game, romBase, targetPng, ct);
            if (res.LocalImagePath != null)
                return res;
        }
        else if (system.Id == "arcade")
        {
            string cleanRom = romBase.Trim().ToLowerInvariant();
            string overlaysMameDir = Path.Combine(sysDir, "mame", cleanRom);
            if (await TryInstallMameArtworkAsync(romBase, overlaysMameDir, ct))
            {
                var mameLayout = BezelLayoutParser.TryLoadFromMameArtworkDir(overlaysMameDir, "MAME Artwork");
                if (mameLayout != null &&
                    (!isVerticalGame.HasValue || mameLayout.Kind != BezelKind.CabinetBezel || mameLayout.IsVerticalScreen == isVerticalGame.Value))
                {
                    return new OverlayFetchResult(mameLayout.ImagePath, "MAME Artwork", InstalledMameArtwork: true);
                }
            }

            string? bp = await TryFetchTheBezelProjectMameAsync(romBase, targetPng, ct);
            if (bp != null)
            {
                var bpLayout = BezelLayoutParser.LoadForImage(bp, forceScreenFilm: false, sourceName: "The Bezel Project");
                if (bpLayout != null &&
                    isVerticalGame.HasValue &&
                    bpLayout.Kind == BezelKind.CabinetBezel &&
                    bpLayout.IsVerticalScreen != isVerticalGame.Value)
                {
                    try { File.Delete(bp); } catch { }
                    return new OverlayFetchResult(null, null);
                }
                return new OverlayFetchResult(bp, "The Bezel Project");
            }
        }
        else
        {
            string? duimonPath = await EnsureSystemDuimonBezelAsync(system, null, ct);
            if (duimonPath != null)
                return new OverlayFetchResult(duimonPath, "Duimon 4K");
        }

        return new OverlayFetchResult(null, null);
    }

    public string SetCustomOverlay(GameEntry game, string sourceImagePath, AppSettings settings)
    {
        string sysDir = GetSystemOverlayDir(game.SystemId);
        string ext = Path.GetExtension(sourceImagePath);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
        string? existing = settings.GameCustomOverlays.TryGetValue(game.Id, out var prev) ? prev : null;
        string target = DataTaxonomyService.AllocateUniqueFilePath(sysDir, game.Title, ext, suffix: "_custom", currentOwnedPath: existing);
        File.Copy(sourceImagePath, target, overwrite: true);
        settings.GameCustomOverlays[game.Id] = target;
        settings.GameOverlayOverrides[game.Id] = true;
        return target;
    }

    // -------------------------------------------------------------------------
    // Vectrex: Duimon Vectrex_Overlays -> fallback raphkoster/vectrex-overlays
    // -------------------------------------------------------------------------

    private async Task<OverlayFetchResult> FetchVectrexOverlayAsync(
        GameEntry game,
        string romBase,
        string targetPng,
        CancellationToken ct)
    {
        var candidates = BuildTitleCandidates(game.Title, romBase);

        // 0. Duimon 4K GCE Vectrex Zoomed (console bezel zoomed for large play area + colored screen film)
        var gceFiles = await GetCachedRepoDirFilesAsync(
            "duimon_gce_vectrex_zoomed",
            "https://api.github.com/repos/Duimon/Retroarch-Overlays/contents/Logo/GCE_Vectrex_Zoomed",
            ct);
        var gceNonNight = gceFiles.Where(f => !f.Contains("_Night", StringComparison.OrdinalIgnoreCase)).ToList();
        string? gceHit = FindBestFileMatch(gceNonNight, candidates);
        if (gceHit != null)
        {
            string url = $"https://raw.githubusercontent.com/Duimon/Retroarch-Overlays/master/Logo/GCE_Vectrex_Zoomed/{Uri.EscapeDataString(gceHit)}";
            if (await DownloadPngAsync(url, targetPng, ct))
                return new OverlayFetchResult(targetPng, "Duimon GCE Vectrex");
        }

        // 1. Duimon Vectrex_Overlays (exact 3:4 screen-cropped tinted overlays)
        var duimonFiles = await GetCachedRepoDirFilesAsync(
            "duimon_vectrex_overlays",
            "https://api.github.com/repos/Duimon/Duimon-Mega-Bezel/contents/Graphics/GCE_Vectrex/Vectrex_Overlays",
            ct);
        string? duimonHit = FindBestFileMatch(duimonFiles, candidates);
        if (duimonHit != null)
        {
            string url = $"https://raw.githubusercontent.com/Duimon/Duimon-Mega-Bezel/main/Graphics/GCE_Vectrex/Vectrex_Overlays/{Uri.EscapeDataString(duimonHit)}";
            if (await DownloadPngAsync(url, targetPng, ct))
                return new OverlayFetchResult(targetPng, "Duimon Vectrex");
        }

        // 2. raphkoster/vectrex-overlays
        var rkFiles = await GetCachedRepoDirFilesAsync(
            "raphkoster_vectrex_overlays",
            "https://api.github.com/repos/raphkoster/vectrex-overlays/contents",
            ct);
        string? rkHit = FindBestFileMatch(rkFiles, candidates);
        if (rkHit != null)
        {
            string url = $"https://raw.githubusercontent.com/raphkoster/vectrex-overlays/main/{Uri.EscapeDataString(rkHit)}";
            if (await DownloadPngAsync(url, targetPng, ct))
                return new OverlayFetchResult(targetPng, "Vectrex Overlays");
        }

        return new OverlayFetchResult(null, null);
    }

    // -------------------------------------------------------------------------
    // Arcade: MAME Artwork (.lay + .png into BIOS\mame\artwork) + BezelProject
    // -------------------------------------------------------------------------

    private static void MigrateMameDirToOverlays(string srcDir, string dstDir)
    {
        if (!Directory.Exists(srcDir)) return;
        try
        {
            Directory.CreateDirectory(dstDir);
            foreach (string file in Directory.EnumerateFiles(srcDir))
            {
                string dst = Path.Combine(dstDir, Path.GetFileName(file));
                if (!File.Exists(dst))
                    File.Move(file, dst);
                else
                    File.Delete(file);
            }
            if (!Directory.EnumerateFileSystemEntries(srcDir).Any())
                Directory.Delete(srcDir, recursive: false);
        }
        catch { }
    }

    private async Task<bool> TryInstallMameArtworkAsync(string romShortName, string targetArtDir, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(romShortName)) return false;
        string cleanRom = romShortName.Trim().ToLowerInvariant();

        if (Directory.Exists(targetArtDir) && File.Exists(Path.Combine(targetArtDir, "default.lay")))
            return true;

        if (_githubApiRateLimited) return false;

        try
        {
            string apiUrl = $"https://api.github.com/repos/estefan3112/MAME-Realistic-Bezel-Artwork/contents/mame/{Uri.EscapeDataString(cleanRom)}";
            using var resp = await _http.GetAsync(apiUrl, ct);
            if (resp.StatusCode == HttpStatusCode.Forbidden || (int)resp.StatusCode == 429)
            {
                _githubApiRateLimited = true;
                return false;
            }
            if (!resp.IsSuccessStatusCode) return false;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;

            Directory.CreateDirectory(targetArtDir);
            int downloaded = 0;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                string? name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                string? dlUrl = item.TryGetProperty("download_url", out var dEl) ? dEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dlUrl)) continue;
                if (!name.EndsWith(".lay", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;

                byte[] bytes = await _http.GetByteArrayAsync(dlUrl, ct);
                if (bytes.Length == 0) continue;
                await File.WriteAllBytesAsync(Path.Combine(targetArtDir, name), bytes, ct);
                downloaded++;
            }
            return downloaded > 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task<string?> TryFetchTheBezelProjectMameAsync(string romShortName, string targetPng, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(romShortName)) return null;
        string cleanRom = romShortName.Trim().ToLowerInvariant();
        string url = $"https://raw.githubusercontent.com/thebezelproject/bezelproject-MAME/master/retroarch/overlay/ArcadeBezels/{Uri.EscapeDataString(cleanRom)}.png";
        return await DownloadPngAsync(url, targetPng, ct) ? targetPng : null;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private async Task<List<string>> GetCachedRepoDirFilesAsync(string cacheKey, string apiUrl, CancellationToken ct)
    {
        if (_treeCache.TryGetValue(cacheKey, out var mem))
            return mem;

        var gate = _treeLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (_treeCache.TryGetValue(cacheKey, out mem))
                return mem;

            string cacheFile = Path.Combine(_treesDir, $"{cacheKey}.txt");
            if (File.Exists(cacheFile) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile)) < TimeSpan.FromDays(30))
            {
                var lines = File.ReadAllLines(cacheFile).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
                if (lines.Count > 0)
                {
                    _treeCache[cacheKey] = lines;
                    return lines;
                }
            }

            if (_githubApiRateLimited)
                return new List<string>();

            using var resp = await _http.GetAsync(apiUrl, ct);
            if (resp.StatusCode == HttpStatusCode.Forbidden || (int)resp.StatusCode == 429)
            {
                _githubApiRateLimited = true;
                return new List<string>();
            }
            if (!resp.IsSuccessStatusCode)
                return new List<string>();

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var list = new List<string>();
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    string? name = el.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(name) && name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                        list.Add(name);
                }
            }

            if (list.Count > 0)
            {
                await File.WriteAllLinesAsync(cacheFile, list, ct);
                _treeCache[cacheKey] = list;
            }
            return list;
        }
        catch
        {
            return new List<string>();
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<bool> DownloadPngAsync(string url, string targetPath, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return false;
            byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length < 200) return false;
            // Verify PNG signature
            if (bytes[0] != 0x89 || bytes[1] != 0x50 || bytes[2] != 0x4E || bytes[3] != 0x47)
                return false;

            string? dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(targetPath, bytes, ct);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<string> BuildTitleCandidates(params string?[] raw)
    {
        var list = new List<string>();
        foreach (var item in raw)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            string stripped = Regex.Replace(item, @"\s*[\(\[][^\)\]]*[\)\]]", " ").Trim();
            if (!string.IsNullOrWhiteSpace(stripped) && !list.Contains(stripped, StringComparer.OrdinalIgnoreCase))
                list.Add(stripped);
            if (!list.Contains(item.Trim(), StringComparer.OrdinalIgnoreCase))
                list.Add(item.Trim());
        }
        return list;
    }

    private static string Normalize(string s)
    {
        string noTags = Regex.Replace(s, @"\s*[\(\[][^\)\]]*[\)\]]", " ");
        return Regex.Replace(noTags.ToLowerInvariant(), @"[^a-z0-9]+", "");
    }

    private static string? FindBestFileMatch(List<string> files, List<string> candidates)
    {
        if (files.Count == 0 || candidates.Count == 0) return null;

        var normFiles = files.Select(f => (File: f, Norm: Normalize(Path.GetFileNameWithoutExtension(f)))).ToList();
        foreach (var cand in candidates)
        {
            string nc = Normalize(cand);
            if (string.IsNullOrEmpty(nc)) continue;

            var exact = normFiles.FirstOrDefault(x => x.Norm == nc);
            if (exact.File != null) return exact.File;
        }

        string? bestFile = null;
        double bestScore = 0;
        foreach (var cand in candidates)
        {
            string nc = Normalize(cand);
            if (nc.Length < 3) continue;
            foreach (var item in normFiles)
            {
                if (item.Norm.Length < 3) continue;
                double score = 0;
                if (item.Norm.Contains(nc) || nc.Contains(item.Norm))
                    score = (double)Math.Min(item.Norm.Length, nc.Length) / Math.Max(item.Norm.Length, nc.Length);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestFile = item.File;
                }
            }
        }
        return bestScore >= 0.68 ? bestFile : null;
    }
}
