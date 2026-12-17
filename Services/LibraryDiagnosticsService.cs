using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenEmuWin.Core;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

public enum DiagnosticSeverity
{
    Ok,
    Warning,
    Error
}

public sealed record DiagnosticItem(
    DiagnosticSeverity Severity,
    string Category,
    string Title,
    string Detail);

public sealed record DiagnosticsReport(
    int BiosOkCount,
    int BiosMissingCount,
    int ArcadeGamesChecked,
    int ArcadeIssuesCount,
    int MissingRomCount,
    IReadOnlyList<DiagnosticItem> Items);

/// <summary>
/// Audits BIOS files, Arcade/MAME parent/BIOS archives, installed cores, and ROM file integrity.
/// </summary>
public static class LibraryDiagnosticsService
{
    private static readonly string[] KnownNeoGeoPrefixes =
    {
        "mslug", "kof", "samsho", "garou", "lastblad", "fatfury", "artfight", "aof",
        "rbff", "blazstar", "pulstar", "wjammers", "turfmast", "sengoku", "spinmast",
        "nam1975", "cyberlip", "maglord", "twinspri", "magdrop", "pbobbl", "shocktro",
        "nitd", "preisle2", "breakers", "matrim", "rotd", "svc"
    };

    public static Task<DiagnosticsReport> RunAsync(LibraryService library, CoreManager cores, CancellationToken ct = default)
    {
        var games = library.Games.ToList();
        var enabled = new HashSet<string>(library.Settings.EnabledSystems, StringComparer.OrdinalIgnoreCase);
        var biosDir = library.SystemBiosDir;

        return Task.Run(() =>
        {
            DataTaxonomyService.OrganizeBiosDirectory(biosDir);
            var items = new List<DiagnosticItem>();
            int biosOk = 0, biosMissing = 0, arcadeChecked = 0, arcadeIssues = 0, missingRoms = 0;

            // 1. Console BIOS checks (for systems with games or enabled)
            foreach (var sys in ConsoleSystem.AllSystems.Where(s => s.RequiredBios.Length > 0))
            {
                if (ct.IsCancellationRequested) break;
                bool hasGames = games.Any(g => g.SystemId == sys.Id);
                if (!hasGames && !enabled.Contains(sys.Id)) continue;

                string sysBiosDir = DataTaxonomyService.GetSystemBiosDir(biosDir, sys.Id, create: false);
                foreach (var bios in sys.RequiredBios)
                {
                    if (DataTaxonomyService.BiosFileExists(biosDir, sys.Id, bios))
                    {
                        biosOk++;
                    }
                    else
                    {
                        biosMissing++;
                        items.Add(new DiagnosticItem(
                            hasGames ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                            $"BIOS {sys.ShortName}",
                            $"BIOS mancante: {bios}",
                            $"Richiesto per {sys.Name}. Copia {bios} in {sysBiosDir} (o nella cartella BIOS)."));
                    }
                }
            }

            // 2. Arcade / MAME diagnostics
            var arcadeGames = games.Where(g => g.SystemId == "arcade").ToList();
            if (arcadeGames.Count > 0)
            {
                var arcadeSys = ConsoleSystem.GetById("arcade");
                if (arcadeSys != null)
                {
                    var activeCore = arcadeSys.GetEffectiveCore(library.Settings);
                    if (!cores.IsCoreInstalled(activeCore))
                    {
                        items.Add(new DiagnosticItem(
                            DiagnosticSeverity.Warning,
                            "Core Arcade",
                            $"Core {activeCore.Name} non ancora scaricato",
                            "Verrà scaricato automaticamente al primo avvio di un gioco Arcade."));
                    }
                }

                var arcadeDirs = arcadeGames
                    .Select(g => Path.GetDirectoryName(g.RomPath))
                    .Where(d => !string.IsNullOrEmpty(d))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                bool HasSupportArchive(string fileName) =>
                    File.Exists(Path.Combine(biosDir, fileName)) ||
                    arcadeDirs.Any(d => File.Exists(Path.Combine(d!, fileName)));

                bool needsNeoGeo = arcadeGames.Any(g =>
                {
                    string stem = Path.GetFileNameWithoutExtension(g.RomPath).ToLowerInvariant();
                    return KnownNeoGeoPrefixes.Any(p => stem.StartsWith(p, StringComparison.Ordinal));
                });

                if (needsNeoGeo && !HasSupportArchive("neogeo.zip"))
                {
                    arcadeIssues++;
                    items.Add(new DiagnosticItem(
                        DiagnosticSeverity.Error,
                        "Arcade / Neo Geo",
                        "Archivio BIOS neogeo.zip non trovato",
                        "Hai giochi Neo Geo in libreria ma neogeo.zip non è presente né nella cartella ROM Arcade né nella cartella BIOS."));
                }

                foreach (var g in arcadeGames)
                {
                    if (ct.IsCancellationRequested) break;
                    arcadeChecked++;

                    if (!File.Exists(g.RomPath))
                    {
                        arcadeIssues++;
                        missingRoms++;
                        items.Add(new DiagnosticItem(
                            DiagnosticSeverity.Error,
                            "ROM Arcade",
                            $"{g.Title} ({Path.GetFileName(g.RomPath)})",
                            $"File non trovato su disco: {g.RomPath}"));
                        continue;
                    }

                    string ext = Path.GetExtension(g.RomPath).ToLowerInvariant();
                    if (ext == ".zip")
                    {
                        try
                        {
                            using var zip = ZipFile.OpenRead(g.RomPath);
                            if (zip.Entries.Count == 0)
                            {
                                arcadeIssues++;
                                items.Add(new DiagnosticItem(
                                    DiagnosticSeverity.Error,
                                    "Romset Arcade",
                                    $"{g.Title} ({Path.GetFileName(g.RomPath)})",
                                    "Archivio ZIP vuoto o non valido."));
                            }
                        }
                        catch (Exception ex)
                        {
                            arcadeIssues++;
                            items.Add(new DiagnosticItem(
                                DiagnosticSeverity.Error,
                                "Romset Arcade",
                                $"{g.Title} ({Path.GetFileName(g.RomPath)})",
                                $"Archivio ZIP illeggibile o corrotto: {ex.Message}"));
                        }
                    }
                }
            }

            // 3. Missing ROM files for non-arcade systems
            foreach (var g in games.Where(x => x.SystemId != "arcade"))
            {
                if (ct.IsCancellationRequested) break;
                bool exists = File.Exists(g.RomPath) || (!string.IsNullOrEmpty(g.SourceArchive) && File.Exists(g.SourceArchive));
                if (!exists)
                {
                    missingRoms++;
                    items.Add(new DiagnosticItem(
                        DiagnosticSeverity.Error,
                        g.SystemShortName,
                        g.Title,
                        $"File ROM mancante: {g.RomPath}"));
                }
            }

            if (items.Count == 0)
            {
                items.Add(new DiagnosticItem(
                    DiagnosticSeverity.Ok,
                    "Tutto OK",
                    "Nessun problema rilevato",
                    $"Verificati {biosOk} file BIOS, {arcadeChecked} romset Arcade e {games.Count} ROM totali."));
            }

            return new DiagnosticsReport(biosOk, biosMissing, arcadeChecked, arcadeIssues, missingRoms, items);
        }, ct);
    }
}
