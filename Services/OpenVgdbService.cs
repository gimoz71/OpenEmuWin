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

            _systemIdMap.TryGetValue(system.Id, out var sysIds);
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
