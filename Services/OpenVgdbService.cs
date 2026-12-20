using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

public record OpenVgdbLookupResult(string? CanonicalTitle, string? CoverUrl);

public record OpenVgdbMetadata(
    string? CanonicalTitle,
    string? CoverUrl,
    string? Description,
    string? Developer,
    string? Publisher,
    string? ReleaseDate,
    string? Genre,
    string? ReferenceUrl);

/// <summary>
/// Queries the official OpenEmu OpenVGDB SQLite database for CRC32, serial, and title matches.
/// Lazily downloads openvgdb.zip (~9 MB) once into Cache\openvgdb.sqlite.
/// </summary>
public class OpenVgdbService
{
    private const string OpenVgdbZipUrl = "https://github.com/OpenVGDB/OpenVGDB/releases/download/v29.0/openvgdb.zip";

    private readonly string _cacheDir;
    private readonly string _sqlitePath;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _initGate = new(1, 1);

    private bool _initAttempted;
    private bool _isAvailable;
    private Dictionary<string, List<int>> _systemIdMap = new(StringComparer.OrdinalIgnoreCase);

    public OpenVgdbService(string cacheDir, HttpClient http)
    {
        _cacheDir = cacheDir;
        _sqlitePath = Path.Combine(cacheDir, "openvgdb.sqlite");
        _http = http;
    }

    public async Task<bool> EnsureInitializedAsync(CancellationToken ct = default)
    {
        if (_initAttempted) return _isAvailable;

        await _initGate.WaitAsync(ct);
        try
        {
            if (_initAttempted) return _isAvailable;
            _initAttempted = true;

            if (!File.Exists(_sqlitePath) || new FileInfo(_sqlitePath).Length < 1_000_000)
            {
                await DownloadAndExtractAsync(ct);
            }

            if (File.Exists(_sqlitePath))
            {
                LoadSystemIds();
                _isAvailable = true;
            }
        }
        catch
        {
            _isAvailable = false;
        }
        finally
        {
            _initGate.Release();
        }

        return _isAvailable;
    }

    private async Task DownloadAndExtractAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_cacheDir);
        string tmpZip = Path.Combine(_cacheDir, "openvgdb.zip.tmp");
        try
        {
            using var resp = await _http.GetAsync(OpenVgdbZipUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return;

            await using (var remote = await resp.Content.ReadAsStreamAsync(ct))
            await using (var local = File.Create(tmpZip))
            {
                await remote.CopyToAsync(local, ct);
            }

            using var archive = ZipFile.OpenRead(tmpZip);
            var sqliteEntry = archive.Entries.FirstOrDefault(e =>
                e.Name.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) ||
                e.Name.EndsWith(".db", StringComparison.OrdinalIgnoreCase));

            sqliteEntry?.ExtractToFile(_sqlitePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    private void LoadSystemIds()
    {
        using var conn = OpenReadOnlyConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT systemID, systemName, systemShortName FROM SYSTEMS";
        using var reader = cmd.ExecuteReader();

        var dbSystems = new List<(int id, string name, string shortName)>();
        while (reader.Read())
        {
            int id = reader.GetInt32(0);
            string name = reader.IsDBNull(1) ? "" : reader.GetString(1);
            string shortName = reader.IsDBNull(2) ? "" : reader.GetString(2);
            dbSystems.Add((id, name, shortName));
        }

        var map = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var sys in ConsoleSystem.AllSystems)
        {
            var matched = new List<int>();
            foreach (var candidateName in sys.OpenVgdbSystemNames)
            {
                foreach (var db in dbSystems)
                {
                    if (db.name.Equals(candidateName, StringComparison.OrdinalIgnoreCase) ||
                        db.shortName.Equals(candidateName, StringComparison.OrdinalIgnoreCase) ||
                        db.name.Contains(candidateName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!matched.Contains(db.id))
                            matched.Add(db.id);
                    }
                }
            }
            if (matched.Count > 0)
                map[sys.Id] = matched;
        }
        _systemIdMap = map;
    }

    private SqliteConnection OpenReadOnlyConnection()
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = _sqlitePath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString();
        var conn = new SqliteConnection(cs);
        conn.Open();
        return conn;
    }

    public async Task<OpenVgdbLookupResult?> LookupAsync(
        ConsoleSystem system,
        IEnumerable<string> crc32Candidates,
        string? serial,
        IEnumerable<string> titleCandidates,
        CancellationToken ct = default)
    {
        if (!await EnsureInitializedAsync(ct))
            return null;

        try
        {
            using var conn = OpenReadOnlyConnection();

            // 1. Exact CRC32 lookup
            foreach (var crc in crc32Candidates.Where(c => !string.IsNullOrWhiteSpace(c) && c != "00000000").Distinct())
            {
                var hit = QueryByColumn(conn, "UPPER(r.romHashCRC) = @val", crc.ToUpperInvariant(), null);
                if (hit != null) return hit;
            }

            // 2. Exact Serial lookup (NDS / PSP / PS1)
            if (!string.IsNullOrWhiteSpace(serial))
            {
                var hit = QueryByColumn(conn, "UPPER(r.romSerial) = @val", serial.ToUpperInvariant(), null);
                if (hit != null) return hit;
            }

            // 3. Title lookup scoped to systemID when available
            _systemIdMap.TryGetValue(system.Id, out var sysIds);
            foreach (var rawTitle in titleCandidates.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct())
            {
                var clean = Regex.Replace(rawTitle, @"\s*[\(\[].*?[\)\]]", "").Trim();
                if (clean.Length < 2) continue;

                var hit = QueryByTitle(conn, clean, sysIds);
                if (hit != null) return hit;
            }
        }
        catch
        {
            // Keep cover pipeline resilient if SQLite query fails
        }

        return null;
    }

    public async Task<OpenVgdbMetadata?> LookupMetadataAsync(
        ConsoleSystem system,
        IEnumerable<string> crc32Candidates,
        string? serial,
        IEnumerable<string> titleCandidates,
        CancellationToken ct = default)
    {
        if (!await EnsureInitializedAsync(ct))
            return null;

        try
        {
            using var conn = OpenReadOnlyConnection();

            foreach (var crc in crc32Candidates.Where(c => !string.IsNullOrWhiteSpace(c) && c != "00000000").Distinct())
            {
                var hit = QueryMetadataByColumn(conn, "UPPER(r.romHashCRC) = @val", crc.ToUpperInvariant(), null);
                if (hit != null) return hit;
            }

            if (!string.IsNullOrWhiteSpace(serial))
            {
                var hit = QueryMetadataByColumn(conn, "UPPER(r.romSerial) = @val", serial.ToUpperInvariant(), null);
                if (hit != null) return hit;
            }

            // Only perform title lookup when the system exists in OpenVGDB;
            // never fall back to an unscoped cross-platform title search (which mismatches e.g. Amiga "Beach Volley" 1989 with PS1 "Beach Volleyball" 2000).
            if (!_systemIdMap.TryGetValue(system.Id, out var sysIds) || sysIds.Count == 0)
                return null;

            foreach (var rawTitle in titleCandidates.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct())
            {
                var clean = Regex.Replace(rawTitle, @"\s*[\(\[].*?[\)\]]", "").Trim();
                if (clean.Length < 2) continue;

                var hit = QueryMetadataByTitle(conn, clean, sysIds);
                if (hit != null) return hit;
            }
        }
        catch
        {
            // Keep game info pipeline resilient if SQLite schema differs or fails
        }

        return null;
    }

    private static OpenVgdbMetadata? QueryMetadataByColumn(SqliteConnection conn, string whereExpr, string val, List<int>? sysIds)
    {
        using var cmd = conn.CreateCommand();
        string sysClause = sysIds is { Count: > 0 } ? $" AND r.systemID IN ({string.Join(",", sysIds)})" : "";
        cmd.CommandText = $@"
            SELECT rel.releaseTitleName, rel.releaseCoverFront, r.romExtensionlessFileName,
                   rel.releaseDescription, rel.releaseDeveloper, rel.releasePublisher,
                   rel.releaseDate, rel.releaseGenre, rel.releaseReferenceURL
            FROM ROMs r
            JOIN RELEASES rel ON r.romID = rel.romID
            WHERE {whereExpr}{sysClause}
            ORDER BY
                CASE WHEN rel.releaseDescription IS NOT NULL AND length(trim(rel.releaseDescription)) > 10 THEN 0 ELSE 1 END,
                CASE WHEN rel.releaseDeveloper IS NOT NULL AND trim(rel.releaseDeveloper) != '' THEN 0 ELSE 1 END,
                CASE WHEN rel.releaseCoverFront IS NOT NULL AND rel.releaseCoverFront != '' THEN 0 ELSE 1 END
            LIMIT 6";
        cmd.Parameters.AddWithValue("@val", val);
        return ReadBestMetadata(cmd, cleanTitle: null);
    }

    private static OpenVgdbMetadata? QueryMetadataByTitle(SqliteConnection conn, string cleanTitle, List<int>? sysIds)
    {
        using var cmd = conn.CreateCommand();
        string sysClause = sysIds is { Count: > 0 } ? $" AND r.systemID IN ({string.Join(",", sysIds)})" : "";
        cmd.CommandText = $@"
            SELECT rel.releaseTitleName, rel.releaseCoverFront, r.romExtensionlessFileName,
                   rel.releaseDescription, rel.releaseDeveloper, rel.releasePublisher,
                   rel.releaseDate, rel.releaseGenre, rel.releaseReferenceURL
            FROM RELEASES rel
            JOIN ROMs r ON r.romID = rel.romID
            WHERE (UPPER(rel.releaseTitleName) = UPPER(@exact)
                   OR UPPER(rel.releaseTitleName) LIKE UPPER(@prefix))
                  {sysClause}
            ORDER BY
                CASE WHEN UPPER(rel.releaseTitleName) = UPPER(@exact) THEN 0 ELSE 1 END,
                CASE WHEN rel.releaseDescription IS NOT NULL AND length(trim(rel.releaseDescription)) > 10 THEN 0 ELSE 1 END,
                CASE WHEN rel.releaseDeveloper IS NOT NULL AND trim(rel.releaseDeveloper) != '' THEN 0 ELSE 1 END
            LIMIT 8";
        cmd.Parameters.AddWithValue("@exact", cleanTitle);
        cmd.Parameters.AddWithValue("@prefix", cleanTitle + "%");
        return ReadBestMetadata(cmd, cleanTitle);
    }

    private static OpenVgdbMetadata? ReadBestMetadata(SqliteCommand cmd, string? cleanTitle)
    {
        using var reader = cmd.ExecuteReader();
        string? title = null, cover = null, desc = null, dev = null, pub = null, date = null, genre = null, refUrl = null;
        while (reader.Read())
        {
            string? relTitle = reader.IsDBNull(0) ? null : reader.GetString(0)?.Trim();
            string? relCover = reader.IsDBNull(1) ? null : reader.GetString(1)?.Trim();
            string? romName = reader.IsDBNull(2) ? null : reader.GetString(2)?.Trim();
            string? relDesc = reader.IsDBNull(3) ? null : reader.GetString(3)?.Trim();
            string? relDev = reader.IsDBNull(4) ? null : reader.GetString(4)?.Trim();
            string? relPub = reader.IsDBNull(5) ? null : reader.GetString(5)?.Trim();
            string? relDate = reader.IsDBNull(6) ? null : reader.GetString(6)?.Trim();
            string? relGenre = reader.IsDBNull(7) ? null : reader.GetString(7)?.Trim();
            string? relRef = reader.IsDBNull(8) ? null : reader.GetString(8)?.Trim();

            if (cleanTitle != null && !string.IsNullOrEmpty(relTitle) && !IsCloseTitleMatch(cleanTitle, relTitle))
                continue;

            title ??= !string.IsNullOrWhiteSpace(relTitle) ? relTitle : romName;
            if (string.IsNullOrWhiteSpace(cover) && !string.IsNullOrWhiteSpace(relCover)) cover = NormalizeCoverUrl(relCover);
            if (string.IsNullOrWhiteSpace(desc) && !string.IsNullOrWhiteSpace(relDesc)) desc = relDesc;
            if (string.IsNullOrWhiteSpace(dev) && !string.IsNullOrWhiteSpace(relDev)) dev = relDev;
            if (string.IsNullOrWhiteSpace(pub) && !string.IsNullOrWhiteSpace(relPub)) pub = relPub;
            if (string.IsNullOrWhiteSpace(date) && !string.IsNullOrWhiteSpace(relDate)) date = relDate;
            if (string.IsNullOrWhiteSpace(genre) && !string.IsNullOrWhiteSpace(relGenre)) genre = relGenre;
            if (string.IsNullOrWhiteSpace(refUrl) && !string.IsNullOrWhiteSpace(relRef)) refUrl = relRef;

            if (!string.IsNullOrWhiteSpace(desc) && !string.IsNullOrWhiteSpace(dev))
                break;
        }

        if (title == null && desc == null && dev == null && pub == null && date == null && genre == null)
            return null;

        return new OpenVgdbMetadata(title, cover, desc, dev, pub, date, genre, refUrl);
    }

    private static OpenVgdbLookupResult? QueryByColumn(SqliteConnection conn, string whereExpr, string val, List<int>? sysIds)
    {
        using var cmd = conn.CreateCommand();
        string sysClause = sysIds is { Count: > 0 } ? $" AND r.systemID IN ({string.Join(",", sysIds)})" : "";
        cmd.CommandText = $@"
            SELECT rel.releaseTitleName, rel.releaseCoverFront, r.romExtensionlessFileName
            FROM ROMs r
            JOIN RELEASES rel ON r.romID = rel.romID
            WHERE {whereExpr}{sysClause}
            ORDER BY CASE WHEN rel.releaseCoverFront IS NOT NULL AND rel.releaseCoverFront != '' THEN 0 ELSE 1 END
            LIMIT 5";
        cmd.Parameters.AddWithValue("@val", val);

        using var reader = cmd.ExecuteReader();
        string? bestTitle = null;
        string? bestCover = null;
        while (reader.Read())
        {
            string? relTitle = reader.IsDBNull(0) ? null : reader.GetString(0);
            string? cover = reader.IsDBNull(1) ? null : reader.GetString(1);
            string? romName = reader.IsDBNull(2) ? null : reader.GetString(2);

            bestTitle ??= !string.IsNullOrWhiteSpace(romName) ? romName : relTitle;
            if (!string.IsNullOrWhiteSpace(cover))
            {
                bestCover = NormalizeCoverUrl(cover);
                if (!string.IsNullOrWhiteSpace(relTitle)) bestTitle = relTitle;
                break;
            }
        }

        return bestTitle != null || bestCover != null
            ? new OpenVgdbLookupResult(bestTitle, bestCover)
            : null;
    }

    private static OpenVgdbLookupResult? QueryByTitle(SqliteConnection conn, string cleanTitle, List<int>? sysIds)
    {
        using var cmd = conn.CreateCommand();
        string sysClause = sysIds is { Count: > 0 } ? $" AND r.systemID IN ({string.Join(",", sysIds)})" : "";
        cmd.CommandText = $@"
            SELECT rel.releaseTitleName, rel.releaseCoverFront, r.romExtensionlessFileName
            FROM RELEASES rel
            JOIN ROMs r ON r.romID = rel.romID
            WHERE (UPPER(rel.releaseTitleName) = UPPER(@exact)
                   OR UPPER(rel.releaseTitleName) LIKE UPPER(@prefix))
                  {sysClause}
            ORDER BY
                CASE WHEN UPPER(rel.releaseTitleName) = UPPER(@exact) THEN 0 ELSE 1 END,
                CASE WHEN rel.releaseCoverFront IS NOT NULL AND rel.releaseCoverFront != '' THEN 0 ELSE 1 END
            LIMIT 8";
        cmd.Parameters.AddWithValue("@exact", cleanTitle);
        cmd.Parameters.AddWithValue("@prefix", cleanTitle + "%");

        using var reader = cmd.ExecuteReader();
        string? bestTitle = null;
        string? bestCover = null;
        while (reader.Read())
        {
            string? relTitle = reader.IsDBNull(0) ? null : reader.GetString(0);
            string? cover = reader.IsDBNull(1) ? null : reader.GetString(1);
            string? romName = reader.IsDBNull(2) ? null : reader.GetString(2);

            if (relTitle != null && !IsCloseTitleMatch(cleanTitle, relTitle))
                continue;

            bestTitle ??= !string.IsNullOrWhiteSpace(romName) ? romName : relTitle;
            if (!string.IsNullOrWhiteSpace(cover))
            {
                bestCover = NormalizeCoverUrl(cover);
                bestTitle = relTitle ?? bestTitle;
                break;
            }
        }

        return bestTitle != null || bestCover != null
            ? new OpenVgdbLookupResult(bestTitle, bestCover)
            : null;
    }

    /// <summary>
    /// Fast offline bulk metadata lookup (Year, Developer, PlayersHint) from an already-downloaded
    /// openvgdb.sqlite without triggering any network access.
    /// </summary>
    public Dictionary<string, (string? Year, string? Developer, string? PlayersHint)> LookupBulkLightMetadata(
        IEnumerable<GameEntry> games)
    {
        var result = new Dictionary<string, (string? Year, string? Developer, string? PlayersHint)>(StringComparer.Ordinal);
        if (!File.Exists(_sqlitePath) || new FileInfo(_sqlitePath).Length < 1_000_000)
            return result;

        try
        {
            if (_systemIdMap.Count == 0)
                LoadSystemIds();

            var gameList = games.ToList();
            if (gameList.Count == 0) return result;

            // Collect needed OpenVGDB system IDs
            var neededSysIds = new HashSet<int>();
            var sysToVgdbIds = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in gameList)
            {
                if (!sysToVgdbIds.ContainsKey(g.SystemId) && _systemIdMap.TryGetValue(g.SystemId, out var ids) && ids.Count > 0)
                {
                    sysToVgdbIds[g.SystemId] = ids;
                    foreach (var id in ids) neededSysIds.Add(id);
                }
            }

            if (neededSysIds.Count == 0) return result;

            using var conn = OpenReadOnlyConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                SELECT r.systemID, UPPER(IFNULL(r.romHashCRC, '')), rel.releaseTitleName,
                       rel.releaseDate, rel.releaseDeveloper, rel.releaseDescription
                FROM ROMs r
                JOIN RELEASES rel ON r.romID = rel.romID
                WHERE r.systemID IN ({string.Join(",", neededSysIds)})
                  AND ((rel.releaseDate IS NOT NULL AND trim(rel.releaseDate) != '')
                    OR (rel.releaseDeveloper IS NOT NULL AND trim(rel.releaseDeveloper) != ''))";

            var byCrc = new Dictionary<string, (string? Year, string? Dev, string? Players)>(StringComparer.OrdinalIgnoreCase);
            var bySysTitle = new Dictionary<(int, string), (string? Year, string? Dev, string? Players)>();

            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    int sysId = reader.GetInt32(0);
                    string crc = reader.IsDBNull(1) ? "" : reader.GetString(1).Trim();
                    string title = reader.IsDBNull(2) ? "" : reader.GetString(2).Trim();
                    string date = reader.IsDBNull(3) ? "" : reader.GetString(3).Trim();
                    string dev = reader.IsDBNull(4) ? "" : reader.GetString(4).Trim();
                    string desc = reader.IsDBNull(5) ? "" : reader.GetString(5);

                    string? year = null;
                    if (!string.IsNullOrEmpty(date))
                    {
                        var ym = Regex.Match(date, @"\b(19[6-9]\d|20[0-2]\d)\b");
                        if (ym.Success) year = ym.Groups[1].Value;
                    }
                    string? devVal = string.IsNullOrWhiteSpace(dev) ? null : dev;
                    string? playersHint = DetectMultiplayerHint(desc);

                    if (year == null && devVal == null && playersHint == null) continue;

                    if (crc.Length >= 6 && crc != "00000000")
                    {
                        if (!byCrc.TryGetValue(crc, out var cur))
                            byCrc[crc] = (year, devVal, playersHint);
                        else if (cur.Year == null && year != null || cur.Dev == null && devVal != null || cur.Players == null && playersHint != null)
                            byCrc[crc] = (cur.Year ?? year, cur.Dev ?? devVal, cur.Players ?? playersHint);
                    }

                    if (title.Length >= 2)
                    {
                        string norm = NormalizeTitleKey(title);
                        if (norm.Length >= 2)
                        {
                            var key = (sysId, norm);
                            if (!bySysTitle.TryGetValue(key, out var cur))
                                bySysTitle[key] = (year, devVal, playersHint);
                            else if (cur.Year == null && year != null || cur.Dev == null && devVal != null || cur.Players == null && playersHint != null)
                                bySysTitle[key] = (cur.Year ?? year, cur.Dev ?? devVal, cur.Players ?? playersHint);
                        }
                    }
                }
            }

            foreach (var g in gameList)
            {
                string? year = null, dev = null, players = null;
                if (!string.IsNullOrWhiteSpace(g.Crc32) && g.Crc32 != "00000000" &&
                    byCrc.TryGetValue(g.Crc32.Trim().ToUpperInvariant(), out var crcHit))
                {
                    year = crcHit.Year;
                    dev = crcHit.Dev;
                    players = crcHit.Players;
                }

                if ((year == null || dev == null || players == null) &&
                    sysToVgdbIds.TryGetValue(g.SystemId, out var ids))
                {
                    string norm = NormalizeTitleKey(g.Title);
                    if (norm.Length >= 2)
                    {
                        foreach (var id in ids)
                        {
                            if (bySysTitle.TryGetValue((id, norm), out var tHit))
                            {
                                year ??= tHit.Year;
                                dev ??= tHit.Dev;
                                players ??= tHit.Players;
                                if (year != null && dev != null && players != null) break;
                            }
                        }
                    }
                }

                if (year != null || dev != null || players != null)
                    result[g.Id] = (year, dev, players);
            }
        }
        catch
        {
            // Resilient offline fallback
        }

        return result;
    }

    private static string NormalizeTitleKey(string raw)
    {
        string stripped = Regex.Replace(raw ?? "", @"\s*[\(\[][^\)\]]*[\)\]]", " ");
        return Regex.Replace(stripped.ToLowerInvariant(), @"[^a-z0-9]+", "").Trim();
    }

    private static string? DetectMultiplayerHint(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;
        string lower = description.ToLowerInvariant();
        if (lower.Contains("multiplayer") || lower.Contains("multi-player") ||
            lower.Contains("two players") || lower.Contains("two-player") ||
            lower.Contains("2 players") || lower.Contains("2-player") ||
            lower.Contains("four players") || lower.Contains("4 players") ||
            lower.Contains("4-player") || lower.Contains("co-op") ||
            lower.Contains("cooperative") || lower.Contains("head-to-head") ||
            lower.Contains("versus mode") || lower.Contains("split-screen") ||
            lower.Contains("split screen"))
        {
            return "2+";
        }
        return null;
    }

    private static bool IsCloseTitleMatch(string query, string candidate)
    {
        string q = Regex.Replace(query, @"[^a-zA-Z0-9]", "").ToLowerInvariant();
        string c = Regex.Replace(Regex.Replace(candidate, @"\s*[\(\[].*?[\)\]]", ""), @"[^a-zA-Z0-9]", "").ToLowerInvariant();
        if (q.Length == 0 || c.Length == 0) return false;
        if (q == c) return true;
        // Accept subtitle match (e.g. "Donkey Kong 64" vs "Donkey Kong 64: ...") but reject sequel mismatch
        return c.StartsWith(q) && (c.Length - q.Length) <= 18;
    }

    private static string NormalizeCoverUrl(string url)
    {
        // Legacy TheGamesDB URLs stored in OpenVGDB v29 moved to cdn.thegamesdb.net
        if (url.StartsWith("http://thegamesdb.net/banners/", StringComparison.OrdinalIgnoreCase))
            return "https://cdn.thegamesdb.net/images/original/" + url.Substring("http://thegamesdb.net/banners/".Length);
        if (url.StartsWith("https://thegamesdb.net/banners/", StringComparison.OrdinalIgnoreCase))
            return "https://cdn.thegamesdb.net/images/original/" + url.Substring("https://thegamesdb.net/banners/".Length);
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return "https://" + url.Substring("http://".Length);
        return url;
    }
}
