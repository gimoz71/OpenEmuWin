using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

public sealed record RetroAchievementItem(
    int Id,
    string Title,
    string Description,
    int Points,
    bool IsUnlocked,
    DateTime? DateEarned);

public sealed record RetroAchievementsGameSummary(
    int GameId,
    string Title,
    int NumAwarded,
    int NumAchievements,
    int PointsEarned,
    int PointsTotal,
    IReadOnlyList<RetroAchievementItem> Achievements);

/// <summary>
/// Optional RetroAchievements.org Web API integration (user profile check, MD5 game ID lookup,
/// and per-game achievement progress). Requires user's RetroAchievements username & Web API Key.
/// </summary>
public sealed class RetroAchievementsService
{
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };

    static RetroAchievementsService()
    {
        if (!_http.DefaultRequestHeaders.UserAgent.ToString().Contains("OpenEmuWin"))
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenEmuWin/1.0");
    }

    public async Task<(bool Ok, string Message)> TestCredentialsAsync(string username, string apiKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(apiKey))
            return (false, "Inserisci sia Username che Web API Key.");

        try
        {
            string url = $"https://retroachievements.org/API/API_GetUserProfile.php?z={Uri.EscapeDataString(username.Trim())}&y={Uri.EscapeDataString(apiKey.Trim())}&u={Uri.EscapeDataString(username.Trim())}";
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
                return (false, $"Errore HTTP {(int)resp.StatusCode} da RetroAchievements.");

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("User", out var u))
            {
                int pts = doc.RootElement.TryGetProperty("TotalPoints", out var p) && p.TryGetInt32(out int v) ? v : 0;
                return (true, $"Connesso come {u.GetString()} ({pts} punti).");
            }
            return (false, "Credenziali non valide.");
        }
        catch (Exception ex)
        {
            return (false, $"Connessione fallita: {ex.Message}");
        }
    }

    public async Task<RetroAchievementsGameSummary?> GetGameSummaryAsync(
        GameEntry game,
        string username,
        string apiKey,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(apiKey))
            return null;

        int? gameId = game.RetroAchievementsGameId;
        if (!gameId.HasValue || gameId.Value <= 0)
        {
            string? md5 = await Task.Run(() => ComputeRetroAchievementsMd5(game), ct);
            if (string.IsNullOrEmpty(md5))
                return null;

            gameId = await LookupGameIdByMd5Async(md5, ct);
            if (!gameId.HasValue || gameId.Value <= 0)
                return null;

            game.RetroAchievementsGameId = gameId;
        }

        string url = $"https://retroachievements.org/API/API_GetGameInfoAndUserProgress.php" +
                     $"?z={Uri.EscapeDataString(username.Trim())}&y={Uri.EscapeDataString(apiKey.Trim())}&g={gameId.Value}&u={Uri.EscapeDataString(username.Trim())}";

        using var resp = await _http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
            return null;

        var json = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string title = root.TryGetProperty("Title", out var tProp) ? (tProp.GetString() ?? game.Title) : game.Title;
        int numAwarded = root.TryGetProperty("NumAwardedToUser", out var naProp) && naProp.TryGetInt32(out int na) ? na : 0;
        int numAchievements = root.TryGetProperty("NumAchievements", out var totProp) && totProp.TryGetInt32(out int tot) ? tot : 0;

        var items = new List<RetroAchievementItem>();
        int ptsEarned = 0, ptsTotal = 0;

        if (root.TryGetProperty("Achievements", out var achObj) && achObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in achObj.EnumerateObject())
            {
                var el = prop.Value;
                int id = el.TryGetProperty("ID", out var idP) && idP.TryGetInt32(out int aid) ? aid : 0;
                string aTitle = el.TryGetProperty("Title", out var atP) ? (atP.GetString() ?? "") : "";
                string aDesc = el.TryGetProperty("Description", out var adP) ? (adP.GetString() ?? "") : "";
                int pts = el.TryGetProperty("Points", out var ptP) && ptP.TryGetInt32(out int ap) ? ap : 0;
                DateTime? earned = null;
                if (el.TryGetProperty("DateEarned", out var deP) && deP.ValueKind == JsonValueKind.String &&
                    DateTime.TryParse(deP.GetString(), out var dt))
                {
                    earned = dt;
                }
                bool unlocked = earned.HasValue;
                ptsTotal += pts;
                if (unlocked) ptsEarned += pts;
                items.Add(new RetroAchievementItem(id, aTitle, aDesc, pts, unlocked, earned));
            }
        }

        items.Sort((a, b) =>
        {
            int c = b.IsUnlocked.CompareTo(a.IsUnlocked);
            return c != 0 ? c : b.Points.CompareTo(a.Points);
        });

        return new RetroAchievementsGameSummary(gameId.Value, title, numAwarded, numAchievements, ptsEarned, ptsTotal, items);
    }

    private static async Task<int?> LookupGameIdByMd5Async(string md5, CancellationToken ct)
    {
        try
        {
            string url = $"https://retroachievements.org/dorequest.php?r=gameid&m={md5}";
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("GameID", out var gid) && gid.TryGetInt32(out int id) && id > 0)
                return id;
        }
        catch { }
        return null;
    }

    private static string? ComputeRetroAchievementsMd5(GameEntry game)
    {
        try
        {
            if (string.IsNullOrEmpty(game.RomPath) || !File.Exists(game.RomPath))
                return null;

            var fi = new FileInfo(game.RomPath);
            if (fi.Length == 0 || fi.Length > 64 * 1024 * 1024) // skip huge disc ISOs
                return null;

            using var fs = File.OpenRead(game.RomPath);
            // RetroAchievements skips the 16-byte iNES header for .nes ROMs
            if (game.SystemId == "nes" && fi.Length > 16)
            {
                Span<byte> hdr = stackalloc byte[4];
                if (fs.Read(hdr) == 4 && hdr[0] == 'N' && hdr[1] == 'E' && hdr[2] == 'S' && hdr[3] == 0x1A)
                    fs.Position = 16;
                else
                    fs.Position = 0;
            }

            using var md5 = MD5.Create();
            byte[] hash = md5.ComputeHash(fs);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }
}
