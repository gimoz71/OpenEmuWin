using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OpenEmuWin.Models;

public class GameEntry : INotifyPropertyChanged
{
    private string _title = "";
    private string? _coverArtPath;
    private DateTime? _lastPlayed;
    private int _playCount;
    private long _totalPlaySeconds;
    private bool _isFavorite;
    private bool _isCompleted;
    private string? _manualPath;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SystemId { get; set; } = "";
    public string RomPath { get; set; } = "";
    public string Crc32 { get; set; } = "";
    public string? SourceArchive { get; set; }
    public bool CoverFetchAttempted { get; set; }
    public string? CoverSource { get; set; }
    public bool HasCanonicalTitle { get; set; }
    public DateTime DateAdded { get; set; } = DateTime.Now;
    public List<string> CollectionIds { get; set; } = new();

    public string Title
    {
        get => _title;
        set { _title = value; OnPropertyChanged(); }
    }

    public string? CoverArtPath
    {
        get => _coverArtPath;
        set { _coverArtPath = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasCoverArt)); }
    }

    public bool HasCoverArt => !string.IsNullOrEmpty(CoverArtPath) && System.IO.File.Exists(CoverArtPath);

    public DateTime? LastPlayed
    {
        get => _lastPlayed;
        set { _lastPlayed = value; OnPropertyChanged(); OnPropertyChanged(nameof(LastPlayedDisplay)); }
    }

    public string LastPlayedDisplay => LastPlayed.HasValue ? LastPlayed.Value.ToString("dd/MM/yyyy HH:mm") : "Mai giocato";

    public int PlayCount
    {
        get => _playCount;
        set { _playCount = value; OnPropertyChanged(); }
    }

    public long TotalPlaySeconds
    {
        get => _totalPlaySeconds;
        set { _totalPlaySeconds = value; OnPropertyChanged(); OnPropertyChanged(nameof(PlayTimeDisplay)); }
    }

    public string PlayTimeDisplay => FormatPlayDuration(_totalPlaySeconds);

    public string? ManualPath
    {
        get => _manualPath;
        set { _manualPath = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasManual)); }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasManual => !string.IsNullOrEmpty(ManualPath) && System.IO.File.Exists(ManualPath);

    public int? RetroAchievementsGameId { get; set; }

    public bool IsFavorite
    {
        get => _isFavorite;
        set { _isFavorite = value; OnPropertyChanged(); }
    }

    public bool IsCompleted
    {
        get => _isCompleted;
        set { _isCompleted = value; OnPropertyChanged(); }
    }

    public static string FormatPlayDuration(long seconds)
    {
        if (seconds <= 0) return "-";
        if (seconds < 60) return "< 1m";
        long mins = seconds / 60;
        if (mins < 60) return $"{mins}m";
        long hours = mins / 60;
        long remMins = mins % 60;
        return $"{hours}h {remMins:D2}m";
    }

    public string SystemName => ConsoleSystem.GetById(SystemId)?.Name ?? SystemId;
    public string SystemShortName => ConsoleSystem.GetById(SystemId)?.ShortName ?? SystemId.ToUpperInvariant();
    public string SystemAccent => ConsoleSystem.GetById(SystemId)?.AccentColor ?? "#2B7DE9";

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class SaveStateEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string GameTitle { get; set; } = "";
    public string SystemId { get; set; } = "";
    public string Name { get; set; } = "Salvataggio rapido";
    public string StatePath { get; set; } = "";
    public string? ThumbnailPath { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string CreatedAtDisplay => CreatedAt.ToString("dd/MM/yyyy HH:mm");
    public string SystemShortName => ConsoleSystem.GetById(SystemId)?.ShortName ?? SystemId;
}

public class ScreenshotEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GameId { get; set; } = "";
    public string GameTitle { get; set; } = "";
    public string SystemId { get; set; } = "";
    public string ImagePath { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string CreatedAtDisplay => CreatedAt.ToString("dd/MM/yyyy HH:mm");
}

public class CollectionEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
}

