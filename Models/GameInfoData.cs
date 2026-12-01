using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;

namespace OpenEmuWin.Models;

public class GameInfoScreenshot
{
    public string Label { get; set; } = "";
    public string LocalPath { get; set; } = "";
    public string Source { get; set; } = "";
    public string? RemoteUrl { get; set; }

    [JsonIgnore]
    public bool Exists => !string.IsNullOrEmpty(LocalPath) && File.Exists(LocalPath);
}

public class GameInfoData
{
    public int CacheVersion { get; set; } = 1;
    public string GameId { get; set; } = "";
    public string ResolvedTitle { get; set; } = "";
    public string SystemId { get; set; } = "";
    public string SystemName { get; set; } = "";
    public string? Year { get; set; }
    public string? ReleaseDate { get; set; }
    public string? Developer { get; set; }
    public string? Publisher { get; set; }
    public string? Genre { get; set; }
    public string? Players { get; set; }
    public string? Crc32 { get; set; }
    public string? Overview { get; set; }
    public string? History { get; set; }
    public string? WikipediaUrl { get; set; }
    public string? ReferenceUrl { get; set; }
    public List<string> Sources { get; set; } = new();
    public List<GameInfoScreenshot> Screenshots { get; set; } = new();
    public DateTime FetchedAtUtc { get; set; } = DateTime.UtcNow;
}
