using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

public sealed class GameVariantGroup
{
    public string GroupKey { get; init; } = "";
    public GameEntry Primary { get; init; } = null!;
    public IReadOnlyList<GameEntry> Variants { get; init; } = Array.Empty<GameEntry>();
    public bool HasVariants => Variants.Count > 1;
    public string PrimaryRegionLabel { get; init; } = "";
}

/// <summary>
/// Groups regional variants, revisions, and duplicate ROM entries (Parent / Clone)
/// while keeping multi-disc / side distinctions intact.
/// </summary>
public static partial class GameVariantService
{
    [GeneratedRegex(@"\s*[\(\[]([^\)\]]+)[\)\]]", RegexOptions.Compiled)]
    private static partial Regex BracketTagRegex();

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.Compiled)]
    private static partial Regex NonAlphaNumRegex();

    [GeneratedRegex(@"^(?:rev\.?\s*[a-z0-9]+|v\d+(?:\.\d+)*|beta.*|proto.*|demo.*|sample.*|alt.*|unl|pirate|hack.*|bad|overdump|!|b\d+|h\d+|a\d+|t\d+|f\d+|o\d+|p\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DumpOrRevisionTagRegex();

    [GeneratedRegex(@"^(?:disc|disk|cd|side|tape|part)\s*[0-9a-z]+", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex MediaPartTagRegex();

    [GeneratedRegex(@"^(?:europe|eur|eu|pal|usa|us|ntsc-u|ntsc|japan|jpn|jp|ntsc-j|world|italy|ita|france|fra|germany|ger|spain|spa|uk|australia|aus|korea|kor|brazil|bra|china|chn|asia|en|fr|de|es|it|nl|sv|no|da|fi|pt|pl|ru|ja|ko|zh)(?:[\s,/+-]+(?:europe|eur|eu|pal|usa|us|ntsc-u|japan|jpn|jp|world|italy|ita|france|fra|germany|ger|spain|spa|uk|australia|aus|korea|kor|brazil|bra|china|chn|asia|en|fr|de|es|it|nl|sv|no|da|fi|pt|pl|ru|ja|ko|zh))*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex RegionOrLangTagRegex();

    [GeneratedRegex(@"\b(?:side|disk|disc|part)\s*[0-9a-z]\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex InlineMediaPartRegex();

    public static (string BaseKey, string RegionLabel, int RegionRank, int QualityPenalty) Analyze(
        GameEntry game,
        string? regionPriority = "eu_us_jp")
    {
        string raw = game.Title ?? "";
        var keptTags = new List<string>();
        var displayTags = new List<string>();
        int bestRegionRank = 50;
        int qualityPenalty = 0;

        string stripped = BracketTagRegex().Replace(raw, match =>
        {
            string inner = match.Groups[1].Value.Trim();
            if (string.IsNullOrEmpty(inner)) return " ";

            // Keep multi-disc/side tags in the group key so Disc 1 and Disc 2 don't collide
            if (MediaPartTagRegex().IsMatch(inner))
            {
                keptTags.Add(inner.ToLowerInvariant());
                return " " + inner + " ";
            }

            if (RegionOrLangTagRegex().IsMatch(inner))
            {
                string label = NormalizeRegionLabel(inner);
                int rank = ComputeRegionRank(inner, regionPriority);
                if (rank < bestRegionRank) bestRegionRank = rank;
                if (!string.IsNullOrEmpty(label) && !displayTags.Contains(label, StringComparer.OrdinalIgnoreCase))
                    displayTags.Add(label);
                return " ";
            }

            if (DumpOrRevisionTagRegex().IsMatch(inner))
            {
                string lower = inner.ToLowerInvariant();
                if (lower.Contains("beta") || lower.Contains("proto") || lower.Contains("demo") || lower.Contains("sample"))
                    qualityPenalty += 30;
                else if (lower.Contains("bad") || lower.StartsWith('b'))
                    qualityPenalty += 50;
                else if (lower.Contains("hack") || lower.Contains("pirate") || lower.Contains("unl"))
                    qualityPenalty += 25;
                else if (lower == "!")
                    qualityPenalty -= 5; // Verified good dump
                else if (lower.StartsWith("rev") || lower.StartsWith('v'))
                    qualityPenalty -= 2; // Prefer newer revision slightly

                if (lower != "!")
                    displayTags.Add(inner);
                return " ";
            }

            // Unknown parenthetical (e.g. publisher, subtitle) — keep in key to avoid false merges
            return " " + inner + " ";
        });

        // Normalize inline trailing revision/version tokens like "v1.1" or "Rev A"
        stripped = Regex.Replace(stripped, @"\s+", " ").Trim();
        string norm = NonAlphaNumRegex().Replace(stripped.ToLowerInvariant(), "").Trim();
        if (string.IsNullOrEmpty(norm))
            norm = NonAlphaNumRegex().Replace(raw.ToLowerInvariant(), "").Trim();

        // Keep inline side/disk markers distinct if present
        string key = $"{game.SystemId}::{norm}";
        if (keptTags.Count > 0)
            key += "::" + string.Join("|", keptTags);

        string regionLabel = displayTags.Count > 0 ? string.Join(" · ", displayTags) : "Std";
        return (key, regionLabel, bestRegionRank, qualityPenalty);
    }

    public static string GetVariantLabel(GameEntry game, string? regionPriority = "eu_us_jp")
    {
        var (_, label, _, _) = Analyze(game, regionPriority);
        if (!string.Equals(label, "Std", StringComparison.Ordinal))
            return label;
        string file = System.IO.Path.GetFileNameWithoutExtension(game.RomPath ?? "");
        return string.IsNullOrWhiteSpace(file) ? game.Title : file;
    }

    public static List<GameVariantGroup> GroupGames(
        IEnumerable<GameEntry> games,
        string? regionPriority = "eu_us_jp")
    {
        var buckets = new Dictionary<string, List<(GameEntry Game, string Label, int Rank, int Penalty)>>(StringComparer.Ordinal);
        var order = new List<string>();

        foreach (var g in games)
        {
            var info = Analyze(g, regionPriority);
            if (!buckets.TryGetValue(info.BaseKey, out var list))
            {
                list = new List<(GameEntry, string, int, int)>();
                buckets[info.BaseKey] = list;
                order.Add(info.BaseKey);
            }
            list.Add((g, info.RegionLabel, info.RegionRank, info.QualityPenalty));
        }

        var result = new List<GameVariantGroup>(order.Count);
        foreach (var key in order)
        {
            var items = buckets[key]
                .OrderBy(x => x.Game.LastPlayed.HasValue ? 0 : 1)
                .ThenBy(x => x.Game.IsFavorite ? 0 : 1)
                .ThenBy(x => x.Game.HasCoverArt ? 0 : 1)
                .ThenBy(x => x.Penalty)
                .ThenBy(x => x.Rank)
                .ThenBy(x => x.Game.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            result.Add(new GameVariantGroup
            {
                GroupKey = key,
                Primary = items[0].Game,
                PrimaryRegionLabel = items[0].Label,
                Variants = items.Select(x => x.Game).ToList()
            });
        }

        return result;
    }

    public static Dictionary<string, GameVariantGroup> BuildLookup(
        IEnumerable<GameEntry> allGames,
        string? regionPriority = "eu_us_jp")
    {
        var groups = GroupGames(allGames, regionPriority);
        var map = new Dictionary<string, GameVariantGroup>(StringComparer.Ordinal);
        foreach (var grp in groups)
        {
            foreach (var v in grp.Variants)
                map[v.Id] = grp;
        }
        return map;
    }

    private static int ComputeRegionRank(string tag, string? priority)
    {
        string lower = tag.ToLowerInvariant();
        bool isWorld = lower.Contains("world");
        bool isEu = lower.Contains("europe") || lower.Contains("eur") || lower.Contains("pal") || lower.Contains("italy") || lower.Contains("ita");
        bool isUs = lower.Contains("usa") || lower.Contains("ntsc-u") || Regex.IsMatch(lower, @"\bus\b");
        bool isJp = lower.Contains("japan") || lower.Contains("jpn") || lower.Contains("ntsc-j") || Regex.IsMatch(lower, @"\bjp\b");

        if (isWorld) return 0;
        return priority switch
        {
            "us_eu_jp" => isUs ? 1 : isEu ? 2 : isJp ? 3 : 20,
            "jp_us_eu" => isJp ? 1 : isUs ? 2 : isEu ? 3 : 20,
            _ => isEu ? 1 : isUs ? 2 : isJp ? 3 : 20
        };
    }

    private static string NormalizeRegionLabel(string tag)
    {
        string lower = tag.ToLowerInvariant();
        if (lower.Contains("world")) return "World";
        if (lower.Contains("italy") || lower == "ita") return "ITA";
        if (lower.Contains("europe") || lower == "eur" || lower == "eu" || lower == "pal") return "EU";
        if (lower.Contains("usa") || lower == "us" || lower == "ntsc-u") return "US";
        if (lower.Contains("japan") || lower == "jpn" || lower == "jp" || lower == "ntsc-j") return "JP";
        if (lower.Contains("france") || lower == "fra") return "FR";
        if (lower.Contains("germany") || lower == "ger") return "DE";
        if (lower.Contains("spain") || lower == "spa") return "ES";
        if (lower.Contains("uk")) return "UK";
        return tag.Length <= 10 ? tag : tag[..10];
    }
}
