using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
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

public partial class CoverPickerWindow : Window
{
    private readonly GameEntry _game;
    private CancellationTokenSource? _searchCts;
    private bool _applying;
    private GamepadUiNavigator? _gamepadNav;
    private readonly List<(int Order, Border Card, CoverCandidate Candidate)> _renderedCards = new();
    private int _selectedIndex = -1;
    private bool _isLoaded;

    public bool CoverChanged { get; private set; }

    public CoverPickerWindow(GameEntry game)
    {
        _game = game;
        InitializeComponent();

        var sys = ConsoleSystem.GetById(game.SystemId);
        TitleHeaderText.Text = $"Scegli copertina — {game.Title}";
        SubtitleText.Text = $"{sys?.Name ?? game.SystemId} • Clicca su un'anteprima per applicarla subito";
        QueryBox.Text = BoxArtService.CleanSearchQuery(game.Title);

        Loaded += async (_, _) =>
        {
            _isLoaded = true;
            _gamepadNav = new GamepadUiNavigator(this);
            _gamepadNav.ActionTriggered += OnGamepadAction;
            _gamepadNav.Start();
            await RunSearchAsync(customQuery: null);
        };
        Closed += (_, _) =>
        {
            _gamepadNav?.Dispose();
            _searchCts?.Cancel();
        };
    }

    private async void OnGamepadAction(GamepadUiAction action)
    {
        if (action == GamepadUiAction.Cancel)
        {
            Close();
            return;
        }
        if (_renderedCards.Count == 0) return;

        if (action is GamepadUiAction.Left or GamepadUiAction.Right or GamepadUiAction.Up or GamepadUiAction.Down)
        {
            int cols = Math.Max(1, (int)Math.Floor(Math.Max(190, ResultsPanel.ActualWidth) / 190.0));
            int delta = action switch
            {
                GamepadUiAction.Left => -1,
                GamepadUiAction.Right => 1,
                GamepadUiAction.Up => -cols,
                GamepadUiAction.Down => cols,
                _ => 0
            };
            int next = _selectedIndex < 0 ? 0 : Math.Clamp(_selectedIndex + delta, 0, _renderedCards.Count - 1);
            SelectCardIndex(next);
        }
        else if (action is GamepadUiAction.Confirm or GamepadUiAction.Start)
        {
            if (_selectedIndex < 0) SelectCardIndex(0);
            if (_selectedIndex >= 0 && _selectedIndex < _renderedCards.Count)
                await ApplyCandidateAsync(_renderedCards[_selectedIndex].Candidate);
        }
    }

    private void SelectCardIndex(int index)
    {
        _selectedIndex = index;
        for (int i = 0; i < _renderedCards.Count; i++)
        {
            bool sel = i == index;
            _renderedCards[i].Card.BorderBrush = new SolidColorBrush(sel
                ? Color.FromRgb(58, 138, 255)
                : Color.FromRgb(50, 54, 68));
            _renderedCards[i].Card.BorderThickness = new Thickness(sel ? 2 : 1);
        }
        if (index >= 0 && index < _renderedCards.Count)
            _renderedCards[index].Card.BringIntoView();
    }

    private async void FilterSystem_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded) return;
        string q = QueryBox.Text.Trim();
        await RunSearchAsync(string.IsNullOrWhiteSpace(q) ? null : q);
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        string q = QueryBox.Text.Trim();
        await RunSearchAsync(string.IsNullOrWhiteSpace(q) ? null : q);
    }

    private async void QueryBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            string q = QueryBox.Text.Trim();
            await RunSearchAsync(string.IsNullOrWhiteSpace(q) ? null : q);
        }
    }

    private async Task RunSearchAsync(string? customQuery)
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        ResultsPanel.Children.Clear();
        _renderedCards.Clear();
        _previewBytesByUrl.Clear();
        _selectedIndex = -1;
        EmptyStateText.Text = "Ricerca copertine su database e Web in corso...";
        EmptyStateText.Visibility = Visibility.Visible;
        LoadingBar.Visibility = Visibility.Visible;
        SearchBtn.IsEnabled = false;
        StatusText.Text = "Ricerca in corso...";

        bool filterBySystem = FilterSystemCheck.IsChecked != false;

        try
        {
            App.Library.SyncBoxArtSettings();
            var candidates = await App.Library.BoxArt.SearchCoverCandidatesAsync(_game, customQuery, ct, filterBySystem);
            if (ct.IsCancellationRequested) return;

            if (candidates.Count == 0)
            {
                EmptyStateText.Text = "Nessuna copertina trovata. Prova a disattivare 'Solo console', usare un titolo più breve oppure scegliere un file locale.";
                StatusText.Text = "0 risultati";
                return;
            }

            StatusText.Text = $"Caricamento anteprime ({candidates.Count} candidate)...";
            int loaded = 0;
            using var gate = new SemaphoreSlim(8);

            var tasks = new List<Task>();
            for (int idx = 0; idx < candidates.Count; idx++)
            {
                int order = idx;
                var cand = candidates[idx];
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        var preview = await DownloadPreviewBitmapAsync(cand, ct);
                        if (preview == null || ct.IsCancellationRequested) return;
                        _previewBytesByUrl[cand.Url] = preview.Value.Bytes;

                        int cur = Interlocked.Increment(ref loaded);
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            if (ct.IsCancellationRequested) return;
                            EmptyStateText.Visibility = Visibility.Collapsed;
                            var card = BuildCandidateCard(cand, preview.Value.Bitmap);

                            // Insert in priority order so curated covers & top web matches stay at top
                            int insertAt = 0;
                            while (insertAt < _renderedCards.Count && _renderedCards[insertAt].Order < order)
                                insertAt++;

                            _renderedCards.Insert(insertAt, (order, card, cand));
                            ResultsPanel.Children.Insert(insertAt, card);
                            if (_selectedIndex < 0)
                                SelectCardIndex(0);
                            else if (insertAt <= _selectedIndex)
                                _selectedIndex++;

                            StatusText.Text = $"{cur} copertine pronte — clicca per applicare";
                        });
                    }
                    catch { }
                    finally
                    {
                        gate.Release();
                    }
                }, ct));
            }

            await Task.WhenAll(tasks);
            if (!ct.IsCancellationRequested && loaded == 0)
            {
                EmptyStateText.Text = "Nessuna immagine valida scaricabile trovata. Prova a modificare la ricerca o disattivare 'Solo console'.";
                EmptyStateText.Visibility = Visibility.Visible;
                StatusText.Text = "0 immagini valide";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText.Text = $"Errore ricerca: {ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                LoadingBar.Visibility = Visibility.Collapsed;
                SearchBtn.IsEnabled = true;
            }
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _previewBytesByUrl = new(StringComparer.OrdinalIgnoreCase);

    private static async Task<(BitmapImage Bitmap, byte[] Bytes)?> DownloadPreviewBitmapAsync(CoverCandidate cand, CancellationToken ct)
    {
        try
        {
            string primaryPreview = !string.IsNullOrWhiteSpace(cand.PreviewUrl) ? cand.PreviewUrl : cand.Url;
            byte[]? bytes = await App.Library.BoxArt.DownloadImageBytesWithFallbackAsync(primaryPreview, cand.FallbackUrl, ct);
            if (bytes == null && !string.Equals(primaryPreview, cand.Url, StringComparison.OrdinalIgnoreCase))
                bytes = await App.Library.BoxArt.DownloadImageBytesWithFallbackAsync(cand.Url, cand.FallbackUrl, ct);
            if (bytes == null || bytes.Length < 800 || BoxArtService.DetectValidImageExtension(bytes) == null)
                return null;

            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 300;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            if (bmp.PixelWidth < 80 || bmp.PixelHeight < 80) return null;
            return (bmp, bytes);
        }
        catch
        {
            return null;
        }
    }

    private Border BuildCandidateCard(CoverCandidate cand, BitmapImage bmp)
    {
        var card = new Border
        {
            Width = 178,
            Margin = new Thickness(0, 0, 12, 14),
            Background = new SolidColorBrush(Color.FromRgb(27, 29, 36)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(50, 54, 68)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Cursor = Cursors.Hand
        };

        var stack = new StackPanel();
        var imgHost = new Border
        {
            Height = 196,
            Background = new SolidColorBrush(Color.FromRgb(18, 20, 25)),
            CornerRadius = new CornerRadius(5),
            ClipToBounds = true
        };
        imgHost.Child = new Image
        {
            Source = bmp,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(imgHost.Child, BitmapScalingMode.HighQuality);
        stack.Children.Add(imgHost);

        var badgeRow = new DockPanel { Margin = new Thickness(0, 7, 0, 2) };
        var badge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(48, 70, 145, 255)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        badge.Child = new TextBlock
        {
            Text = cand.SourceLabel,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(135, 195, 255))
        };
        badgeRow.Children.Add(badge);
        stack.Children.Add(badgeRow);

        stack.Children.Add(new TextBlock
        {
            Text = cand.Caption,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(190, 196, 210)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = cand.Caption
        });

        card.Child = stack;

        card.MouseEnter += (_, _) => card.BorderBrush = new SolidColorBrush(Color.FromRgb(58, 138, 255));
        card.MouseLeave += (_, _) => card.BorderBrush = new SolidColorBrush(Color.FromRgb(50, 54, 68));
        card.MouseLeftButtonUp += async (_, _) => await ApplyCandidateAsync(cand);
        return card;
    }

    private async Task ApplyCandidateAsync(CoverCandidate cand)
    {
        if (_applying) return;
        _applying = true;
        LoadingBar.Visibility = Visibility.Visible;
        StatusText.Text = $"Download copertina da {cand.SourceLabel}...";
        try
        {
            _previewBytesByUrl.TryGetValue(cand.Url, out var fallbackBytes);
            bool ok = await App.Library.ApplyCoverFromUrlAsync(_game, cand.Url, cand.SourceLabel, fallbackBytes, fallbackUrl: cand.FallbackUrl);
            if (ok)
            {
                CoverChanged = true;
                DialogResult = true;
                Close();
            }
            else
            {
                StatusText.Text = "Impossibile scaricare questa immagine, prova un'altra anteprima.";
            }
        }
        finally
        {
            _applying = false;
            LoadingBar.Visibility = Visibility.Collapsed;
        }
    }

    private void PickLocalFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Seleziona immagine copertina",
            Filter = "Immagini|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
        };
        if (dlg.ShowDialog(this) == true)
        {
            App.Library.SetCustomBoxArtAndNotify(_game, dlg.FileName);
            CoverChanged = true;
            DialogResult = true;
            Close();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
