using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;

namespace OpenEmuWin.Models;

/// <summary>
/// Curated technical & historical metadata for a console / arcade system.
/// </summary>
public sealed record ConsoleHardwareSpec
{
    public string SystemId { get; init; } = "";
    public string FullName { get; init; } = "";
    public string Manufacturer { get; init; } = "";
    public string Generation { get; init; } = "";
    public string ReleaseYear { get; init; } = "";
    public string DiscontinuedYear { get; init; } = "";
    public string UnitsSold { get; init; } = "";
    public string FormFactor { get; init; } = "";
    public string Cpu { get; init; } = "";
    public string Gpu { get; init; } = "";
    public string Memory { get; init; } = "";
    public string Audio { get; init; } = "";
    public string Media { get; init; } = "";
    public string Summary { get; init; } = "";
    public string NotableGames { get; init; } = "";
    public string WikiTitleIt { get; init; } = "";
    public string WikiTitleEn { get; init; } = "";
    public string CommonsPhotoFile { get; init; } = "";
}

/// <summary>
/// Cached online historical/media enrichment for a console system stored under Cache\ConsoleInfo\.
/// </summary>
public class ConsoleInfoData
{
    public int CacheVersion { get; set; } = 1;
    public string SystemId { get; set; } = "";
    public DateTime FetchedAtUtc { get; set; }

    public string? Overview { get; set; }
    public string? History { get; set; }
    public string? WikipediaUrl { get; set; }
    public string? PhotoLocalPath { get; set; }
    public List<string> Sources { get; set; } = new();

    [JsonIgnore]
    public bool HasPhoto => !string.IsNullOrWhiteSpace(PhotoLocalPath) && File.Exists(PhotoLocalPath);
}
