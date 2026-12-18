using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OpenEmuWin.Core;
using OpenEmuWin.Models;
using OpenEmuWin.Services;

namespace OpenEmuWin.Views;

public partial class GameInfoWindow : Window
{
    private readonly List<GameEntry> _games;
    private int _currentIndex;
    private GameInfoData? _currentData;
    private CancellationTokenSource? _fetchCts;
    private List<GameInfoScreenshot> _lightboxShots = new();
    private int _lightboxIndex;
    private GamepadUiNavigator? _gamepadNav;

    public event Action<GameEntry>? PlayRequested;
    public event Action<GameEntry, GameInfoData>? InfoUpdated;

    public GameInfoWindow(GameEntry game, GameInfoData? initialData, List<GameEntry>? contextGames = null)
    {
        InitializeComponent();

        _games = contextGames is { Count: > 0 } ? contextGames : new List<GameEntry> { game };
        _currentIndex = _games.FindIndex(g => g.Id == game.Id);
        if (_currentIndex < 0)
        {
            _games.Insert(0, game);
            _currentIndex = 0;
        }

        LoadCurrentGame(initialData);

        Loaded += (_, _) =>
        {
            _gamepadNav = new GamepadUiNavigator(this);
            _gamepadNav.ActionTriggered += OnGamepadAction;
            _gamepadNav.Start();
        };
        Closed += (_, _) => _gamepadNav?.Dispose();
    }

    private void OnGamepadAction(GamepadUiAction action)
    {
        if (LightboxOverlay.Visibility == Visibility.Visible)
        {
            if (action is GamepadUiAction.Left or GamepadUiAction.PrevSection) LightboxPrev_Click(this, new RoutedEventArgs());
            else if (action is GamepadUiAction.Right or GamepadUiAction.NextSection) LightboxNext_Click(this, new RoutedEventArgs());
            else if (action == GamepadUiAction.Confirm) LightboxSetCover_Click(this, new RoutedEventArgs());
            else if (action == GamepadUiAction.Cancel) LightboxOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        switch (action)
        {
            case GamepadUiAction.Up:
                MainScrollViewer.ScrollToVerticalOffset(Math.Max(0, MainScrollViewer.VerticalOffset - 90));
                break;
            case GamepadUiAction.Down:
                MainScrollViewer.ScrollToVerticalOffset(Math.Min(MainScrollViewer.ScrollableHeight, MainScrollViewer.VerticalOffset + 90));
                break;
            case GamepadUiAction.PrevSection:
            case GamepadUiAction.Left:
                PrevGame_Click(this, new RoutedEventArgs());
                break;
            case GamepadUiAction.NextSection:
            case GamepadUiAction.Right:
                NextGame_Click(this, new RoutedEventArgs());
                break;
            case GamepadUiAction.Confirm:
            case GamepadUiAction.Start:
                Play_Click(this, new RoutedEventArgs());
                break;
            case GamepadUiAction.Favorite:
                Fav_Click(this, new RoutedEventArgs());
                break;
            case GamepadUiAction.Info:
                if (_lightboxShots.Count > 0) OpenLightbox(0);
                break;
            case GamepadUiAction.Cancel:
                Close();
                break;
        }
    }

    private GameEntry CurrentGame => _games[_currentIndex];

    private void LoadCurrentGame(GameInfoData? preloaded)
    {
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        _fetchCts = null;

        var game = CurrentGame;
        PrevGameBtn.IsEnabled = _games.Count > 1;
        NextGameBtn.IsEnabled = _games.Count > 1;
        HeaderTitleText.Text = $"{game.Title} — Informazioni gioco";
        Title = $"{game.Title} — Informazioni gioco — OpenEmuWin";

        var data = preloaded ?? App.Library?.GameInfo.GetCached(game);
        RenderImmediate(game, data);

        if (data == null || (string.IsNullOrWhiteSpace(data.Overview) && string.IsNullOrWhiteSpace(data.History) && data.Screenshots.Count == 0))
            _ = FetchForCurrentAsync(forceRefresh: false);
    }

    private async Task FetchForCurrentAsync(bool forceRefresh)
    {
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _fetchCts = cts;
        var ct = cts.Token;

        var targetGame = CurrentGame;
        LoadingBar.Visibility = Visibility.Visible;
        RefreshBtn.IsEnabled = false;
        StatusBannerText.Text = "Ricerca informazioni, storia e screenshot nei database online...";
        StatusBannerText.Visibility = Visibility.Visible;

        try
        {
            var data = await App.Library.GameInfo.FetchGameInfoAsync(targetGame, forceRefresh, ct);
            if (ct.IsCancellationRequested || targetGame.Id != CurrentGame.Id)
                return;

            RenderImmediate(targetGame, data);
            InfoUpdated?.Invoke(targetGame, data);
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!ct.IsCancellationRequested && targetGame.Id == CurrentGame.Id)
            {
                StatusBannerText.Text = "Impossibile contattare alcuni database online (verifica la connessione).";
                StatusBannerText.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            if (ReferenceEquals(_fetchCts, cts))
            {
                LoadingBar.Visibility = Visibility.Collapsed;
                RefreshBtn.IsEnabled = true;
            }
        }
    }

    private void RenderImmediate(GameEntry game, GameInfoData? data)
    {
        _currentData = data;

        HeroCoverImg.Source = game.HasCoverArt ? LoadBitmapSafe(game.CoverArtPath!) : null;

        string title = !string.IsNullOrWhiteSpace(data?.ResolvedTitle) ? data!.ResolvedTitle : game.Title;
        GameTitleText.Text = title;

        string? devPub = !string.IsNullOrWhiteSpace(data?.Developer) && !string.IsNullOrWhiteSpace(data?.Publisher)
            ? (data.Developer.Equals(data.Publisher, StringComparison.OrdinalIgnoreCase)
                ? data.Developer
                : $"{data.Developer} • {data.Publisher}")
            : data?.Developer ?? data?.Publisher;

        DeveloperEyebrowText.Text = devPub ?? "";
        DeveloperEyebrowText.Visibility = string.IsNullOrWhiteSpace(devPub) ? Visibility.Collapsed : Visibility.Visible;

        MetaChipsPanel.Children.Clear();
        AddMetaChip(game.SystemName, Color.FromArgb(45, 30, 120, 240), Color.FromRgb(128, 184, 255));
        if (!string.IsNullOrWhiteSpace(data?.Year))
            AddMetaChip(data.Year!, Color.FromArgb(35, 255, 255, 255), Color.FromRgb(220, 224, 232));
        if (!string.IsNullOrWhiteSpace(data?.Genre))
            AddMetaChip(data.Genre!, Color.FromArgb(40, 42, 184, 130), Color.FromRgb(120, 230, 180));
        if (!string.IsNullOrWhiteSpace(data?.Players))
            AddMetaChip(data.Players!, Color.FromArgb(45, 160, 100, 240), Color.FromRgb(205, 170, 255));

        string crc = !string.IsNullOrWhiteSpace(data?.Crc32) ? data!.Crc32! : game.Crc32;
        string plays = game.PlayCount == 1 ? "Giocato 1 volta" : $"Giocato {game.PlayCount} volte";
        string timePart = game.TotalPlaySeconds > 0 ? $"  •  Tempo: {game.PlayTimeDisplay}" : "";
        LocalStatsText.Text = string.IsNullOrWhiteSpace(crc)
            ? $"{plays}{timePart}  •  Ultimo avvio: {game.LastPlayedDisplay}"
            : $"{plays}{timePart}  •  Ultimo avvio: {game.LastPlayedDisplay}  •  CRC32: {crc}";

        UpdateExtraActionButtons(game);

        string? externalUrl = data?.WikipediaUrl ?? data?.ReferenceUrl;
        if (!string.IsNullOrWhiteSpace(externalUrl))
        {
            WikiBtn.Visibility = Visibility.Visible;
            WikiBtn.ToolTip = Uri.TryCreate(externalUrl, UriKind.Absolute, out var uri)
                ? $"Apri scheda web ({uri.Host})"
                : "Apri scheda web / fonte online";
        }
        else
        {
            WikiBtn.Visibility = Visibility.Collapsed;
        }

        // Screenshots gallery
        var validShots = data?.Screenshots.Where(s => s.Exists).ToList() ?? new List<GameInfoScreenshot>();
        _lightboxShots = validShots;
        ScreenshotsStrip.Children.Clear();

        if (validShots.Count > 0)
        {
            ScreenshotsSection.Visibility = Visibility.Visible;
            for (int i = 0; i < validShots.Count; i++)
            {
                int idx = i;
                var shot = validShots[i];
                var thumbCard = new Border
                {
                    Width = 224,
                    Margin = new Thickness(0, 0, 12, 4),
                    Background = new SolidColorBrush(Color.FromRgb(24, 26, 33)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(50, 55, 68)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(6),
                    Cursor = Cursors.Hand
                };
                var sp = new StackPanel();
                var imgHolder = new Border
                {
                    Height = 132,
                    CornerRadius = new CornerRadius(5),
                    Background = Brushes.Black,
                    ClipToBounds = true
                };
                imgHolder.Child = new Image
                {
                    Source = LoadBitmapSafe(shot.LocalPath),
                    Stretch = Stretch.Uniform
                };
                sp.Children.Add(imgHolder);
                sp.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(shot.Source) ? shot.Label : $"{shot.Label} ({shot.Source})",
                    FontSize = 11,
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 1),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                thumbCard.Child = sp;

                thumbCard.MouseEnter += (_, _) => thumbCard.BorderBrush = (Brush)FindResource("AccentBlueBrush");
                thumbCard.MouseLeave += (_, _) => thumbCard.BorderBrush = new SolidColorBrush(Color.FromRgb(50, 55, 68));
                thumbCard.MouseLeftButtonDown += (_, _) => OpenLightbox(idx);
                ScreenshotsStrip.Children.Add(thumbCard);
            }
        }
        else
        {
            ScreenshotsSection.Visibility = Visibility.Collapsed;
        }

        // Description & History
        StatusBannerText.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(data?.Overview))
        {
            OverviewText.Text = data!.Overview!;
            OverviewText.Foreground = new SolidColorBrush(Color.FromRgb(218, 222, 232));
        }
        else if (data == null)
        {
            OverviewText.Text = "Caricamento descrizione in corso...";
            OverviewText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        }
        else
        {
            OverviewText.Text = "Nessuna descrizione testuale trovata per questo titolo nei database consultati. Puoi riprovare con Aggiorna o consultare i dettagli tecnici qui sopra.";
            OverviewText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        }

        if (!string.IsNullOrWhiteSpace(data?.History))
        {
            HistoryHeading.Visibility = Visibility.Visible;
            HistoryText.Text = data!.History!;
            HistoryText.Visibility = Visibility.Visible;
        }
        else
        {
            HistoryHeading.Visibility = Visibility.Collapsed;
            HistoryText.Text = "";
            HistoryText.Visibility = Visibility.Collapsed;
        }

        SourcesFooterText.Text = data is { Sources.Count: > 0 }
            ? $"Fonti: {string.Join(" • ", data.Sources)}"
            : "Fonti: Libreria locale";

        _ = LoadRetroAchievementsAsync(game);
    }

    private void UpdateExtraActionButtons(GameEntry game)
    {
        FavBtn.Content = game.IsFavorite ? "★" : "☆";
        FavBtn.Foreground = game.IsFavorite
            ? new SolidColorBrush(Color.FromRgb(245, 197, 66))
            : (Brush)FindResource("TextPrimaryBrush");

        string? manual = App.Library.FindOrDiscoverManual(game);
        ManualBtn.Content = !string.IsNullOrEmpty(manual) ? "📖  Apri manuale PDF" : "📖  Associa manuale PDF...";
        ManualBtn.ToolTip = !string.IsNullOrEmpty(manual) ? manual : "Seleziona un file PDF da associare a questo gioco";
    }

    private async Task LoadRetroAchievementsAsync(GameEntry game)
    {
        AchievementsSection.Visibility = Visibility.Collapsed;
        AchievementsListPanel.Children.Clear();

        var s = App.Library.Settings;
        if (!s.RetroAchievementsEnabled ||
            string.IsNullOrWhiteSpace(s.RetroAchievementsUsername) ||
            string.IsNullOrWhiteSpace(s.RetroAchievementsApiKey))
        {
            return;
        }

        try
        {
            var ra = new RetroAchievementsService();
            var summary = await ra.GetGameSummaryAsync(game, s.RetroAchievementsUsername, s.RetroAchievementsApiKey);
            if (summary == null || summary.NumAchievements == 0 || CurrentGame.Id != game.Id)
                return;

            AchievementsSummaryText.Text = $"{summary.NumAwarded} / {summary.NumAchievements} trofei  ({summary.PointsEarned} / {summary.PointsTotal} pt)";
            foreach (var ach in summary.Achievements.Take(12))
            {
                var row = new Border
                {
                    Background = new SolidColorBrush(ach.IsUnlocked ? Color.FromArgb(40, 245, 197, 66) : Color.FromRgb(23, 25, 32)),
                    BorderBrush = new SolidColorBrush(ach.IsUnlocked ? Color.FromArgb(110, 245, 197, 66) : Color.FromRgb(42, 46, 56)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 3, 0, 3)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var ico = new TextBlock
                {
                    Text = ach.IsUnlocked ? "🏆" : "🔒",
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(ico, 0);
                grid.Children.Add(ico);

                var stack = new StackPanel { Margin = new Thickness(6, 0, 8, 0) };
                stack.Children.Add(new TextBlock { Text = ach.Title, FontSize = 12, FontWeight = FontWeights.SemiBold });
                if (!string.IsNullOrWhiteSpace(ach.Description))
                    stack.Children.Add(new TextBlock { Text = ach.Description, FontSize = 11, Foreground = (Brush)FindResource("TextSecondaryBrush"), TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(stack, 1);
                grid.Children.Add(stack);

                var pts = new TextBlock
                {
                    Text = $"{ach.Points} pt",
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(ach.IsUnlocked ? Color.FromRgb(245, 197, 66) : Color.FromRgb(142, 147, 158)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(pts, 2);
                grid.Children.Add(pts);

                row.Child = grid;
                AchievementsListPanel.Children.Add(row);
            }

            AchievementsSection.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private void AddMetaChip(string text, Color bg, Color fg)
    {
        var pill = new Border
        {
            Background = new SolidColorBrush(bg),
            BorderBrush = new SolidColorBrush(Color.FromArgb(80, fg.R, fg.G, fg.B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(0, 0, 7, 6)
        };
        pill.Child = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = new SolidColorBrush(fg)
        };
        MetaChipsPanel.Children.Add(pill);
    }

    private void OpenLightbox(int index)
    {
        if (_lightboxShots.Count == 0) return;
        _lightboxIndex = Math.Clamp(index, 0, _lightboxShots.Count - 1);
        var shot = _lightboxShots[_lightboxIndex];
        LightboxImg.Source = LoadBitmapSafe(shot.LocalPath);
        LightboxCaptionText.Text = string.IsNullOrWhiteSpace(shot.Source)
            ? shot.Label
            : $"{shot.Label}  •  {shot.Source} ({_lightboxIndex + 1}/{_lightboxShots.Count})";
        LightboxOverlay.Visibility = Visibility.Visible;
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        var game = CurrentGame;
        Close();
        PlayRequested?.Invoke(game);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await FetchForCurrentAsync(forceRefresh: true);

    private void OpenWiki_Click(object sender, RoutedEventArgs e)
    {
        string? url = _currentData?.WikipediaUrl ?? _currentData?.ReferenceUrl;
        if (!string.IsNullOrWhiteSpace(url))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void Fav_Click(object sender, RoutedEventArgs e)
    {
        var game = CurrentGame;
        game.IsFavorite = !game.IsFavorite;
        App.Library.Save();
        UpdateExtraActionButtons(game);
    }

    private void Manual_Click(object sender, RoutedEventArgs e)
    {
        var game = CurrentGame;
        string? manual = App.Library.FindOrDiscoverManual(game);
        if (!string.IsNullOrEmpty(manual))
        {
            Process.Start(new ProcessStartInfo(manual) { UseShellExecute = true });
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = $"Seleziona manuale PDF per {game.Title}",
            Filter = "Documenti PDF|*.pdf"
        };
        if (dlg.ShowDialog(this) == true)
        {
            App.Library.AttachManual(game, dlg.FileName);
            UpdateExtraActionButtons(game);
        }
    }

    private void PrevGame_Click(object sender, RoutedEventArgs e)
    {
        if (_games.Count <= 1) return;
        _currentIndex = (_currentIndex - 1 + _games.Count) % _games.Count;
        LoadCurrentGame(null);
    }

    private void NextGame_Click(object sender, RoutedEventArgs e)
    {
        if (_games.Count <= 1) return;
        _currentIndex = (_currentIndex + 1) % _games.Count;
        LoadCurrentGame(null);
    }

    private void LightboxPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxShots.Count <= 1) return;
        OpenLightbox((_lightboxIndex - 1 + _lightboxShots.Count) % _lightboxShots.Count);
    }

    private void LightboxNext_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxShots.Count <= 1) return;
        OpenLightbox((_lightboxIndex + 1) % _lightboxShots.Count);
    }

    private void LightboxClose_Click(object sender, RoutedEventArgs e) => LightboxOverlay.Visibility = Visibility.Collapsed;
    private void LightboxBackdrop_Click(object sender, MouseButtonEventArgs e) => LightboxOverlay.Visibility = Visibility.Collapsed;
    private void LightboxCard_StopPropagation(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void HeroCover_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => ChangeCover_Click(sender, e);

    private void ChangeCover_Click(object sender, RoutedEventArgs e)
    {
        var game = CurrentGame;
        var picker = new CoverPickerWindow(game) { Owner = this };
        if (picker.ShowDialog() == true && picker.CoverChanged)
        {
            HeroCoverImg.Source = game.HasCoverArt ? LoadBitmapSafe(game.CoverArtPath!) : null;
        }
    }

    private void LightboxSetCover_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxShots.Count == 0 || _lightboxIndex < 0 || _lightboxIndex >= _lightboxShots.Count)
            return;
        var shot = _lightboxShots[_lightboxIndex];
        if (string.IsNullOrWhiteSpace(shot.LocalPath) || !File.Exists(shot.LocalPath))
            return;

        var game = CurrentGame;
        App.Library.SetCustomBoxArtAndNotify(game, shot.LocalPath);
        HeroCoverImg.Source = game.HasCoverArt ? LoadBitmapSafe(game.CoverArtPath!) : null;
        LightboxCaptionText.Text = $"✓ Impostata come copertina — {shot.Label}";
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (LightboxOverlay.Visibility == Visibility.Visible || MainScrollViewer.ScrollableHeight <= 0)
            return;

        Point pos = e.GetPosition(MainScrollViewer);
        if (pos.X < 0 || pos.Y < 0 || pos.X > MainScrollViewer.ActualWidth || pos.Y > MainScrollViewer.ActualHeight)
            return;

        double nextOffset = Math.Clamp(
            MainScrollViewer.VerticalOffset - e.Delta * 0.65,
            0.0,
            MainScrollViewer.ScrollableHeight);
        MainScrollViewer.ScrollToVerticalOffset(nextOffset);
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (LightboxOverlay.Visibility == Visibility.Visible)
                LightboxOverlay.Visibility = Visibility.Collapsed;
            else
                Close();
            e.Handled = true;
            return;
        }

        if (LightboxOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Left) { LightboxPrev_Click(sender, new RoutedEventArgs()); e.Handled = true; }
            else if (e.Key == Key.Right) { LightboxNext_Click(sender, new RoutedEventArgs()); e.Handled = true; }
            return;
        }

        if (e.Key == Key.Left) { PrevGame_Click(sender, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.Right) { NextGame_Click(sender, new RoutedEventArgs()); e.Handled = true; }
    }

    protected override void OnClosed(EventArgs e)
    {
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        base.OnClosed(e);
    }

    private static BitmapImage? LoadBitmapSafe(string path)
    {
        try
        {
            using var imgStream = new MemoryStream(File.ReadAllBytes(path));
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = imgStream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
