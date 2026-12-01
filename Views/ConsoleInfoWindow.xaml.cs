using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenEmuWin.Models;
using OpenEmuWin.Services;

namespace OpenEmuWin.Views;

public partial class ConsoleInfoWindow : Window
{
    private sealed record GalleryMediaItem(string Label, string Source, BitmapImage Image);

    private readonly List<ConsoleSystem> _consoles;
    private int _currentIndex;
    private ConsoleInfoData? _currentData;
    private CancellationTokenSource? _fetchCts;
    private List<GalleryMediaItem> _galleryItems = new();
    private int _lightboxIndex;

    public event Action<string>? SelectConsoleRequested;
    public event Action<string>? OpenControlsRequested;

    public ConsoleInfoWindow(ConsoleSystem system, List<ConsoleSystem>? contextConsoles = null)
    {
        InitializeComponent();

        _consoles = contextConsoles is { Count: > 0 }
            ? contextConsoles
            : ConsoleSystem.AllSystems.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        _currentIndex = _consoles.FindIndex(c => c.Id == system.Id);
        if (_currentIndex < 0)
        {
            _consoles.Insert(0, system);
            _currentIndex = 0;
        }

        LoadCurrentConsole();
    }

    private ConsoleSystem CurrentConsole => _consoles[_currentIndex];

    public void SelectConsole(ConsoleSystem system)
    {
        int idx = _consoles.FindIndex(c => c.Id == system.Id);
        if (idx < 0)
        {
            _consoles.Insert(0, system);
            idx = 0;
        }
        _currentIndex = idx;
        LightboxOverlay.Visibility = Visibility.Collapsed;
        LoadCurrentConsole();
        MainScrollViewer.ScrollToTop();
    }

    private void LoadCurrentConsole()
    {
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        _fetchCts = null;

        var sys = CurrentConsole;
        PrevConsoleBtn.IsEnabled = _consoles.Count > 1;
        NextConsoleBtn.IsEnabled = _consoles.Count > 1;

        HeaderIconImg.Source = sys.LoadIconBitmap();
        HeaderTitleText.Text = $"{sys.Name} — Scheda console";
        Title = $"{sys.Name} — Scheda console — OpenEmuWin";

        var cached = App.Library?.ConsoleInfo.GetCached(sys.Id);
        RenderImmediate(sys, cached);

        if (cached == null || (!cached.HasPhoto && string.IsNullOrWhiteSpace(cached.History)))
            _ = FetchForCurrentAsync(forceRefresh: false);
    }

    private async Task FetchForCurrentAsync(bool forceRefresh)
    {
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _fetchCts = cts;
        var ct = cts.Token;

        var targetSys = CurrentConsole;
        LoadingBar.Visibility = Visibility.Visible;
        RefreshBtn.IsEnabled = false;
        StatusBannerText.Text = "Caricamento foto hardware e storia da Wikipedia...";
        StatusBannerText.Visibility = Visibility.Visible;

        try
        {
            var data = await App.Library.ConsoleInfo.FetchConsoleInfoAsync(targetSys, forceRefresh, ct);
            if (ct.IsCancellationRequested || targetSys.Id != CurrentConsole.Id)
                return;

            RenderImmediate(targetSys, data);
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!ct.IsCancellationRequested && targetSys.Id == CurrentConsole.Id)
            {
                StatusBannerText.Text = "Modalità offline: vengono mostrate le specifiche hardware locali.";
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

    private void RenderImmediate(ConsoleSystem sys, ConsoleInfoData? data)
    {
        _currentData = data;
        var spec = App.Library.ConsoleInfo.GetSpec(sys);

        BitmapImage? photoBmp = data?.HasPhoto == true ? LoadBitmapFromFileSafe(data.PhotoLocalPath!) : null;
        BitmapImage? controllerBmp = LoadControllerBitmapSafe(sys.Id);
        BitmapImage? iconBmp = sys.LoadIconBitmap();

        HeroPhotoImg.Source = photoBmp ?? controllerBmp ?? iconBmp;

        ManufacturerEyebrowText.Text = !string.IsNullOrWhiteSpace(spec.Manufacturer)
            ? spec.Manufacturer
            : sys.Manufacturer;

        ConsoleTitleText.Text = !string.IsNullOrWhiteSpace(spec.FullName)
            ? spec.FullName
            : sys.Name;

        // Meta chips
        MetaChipsPanel.Children.Clear();
        if (!string.IsNullOrWhiteSpace(spec.Generation))
            AddMetaChip(spec.Generation, Color.FromArgb(46, 46, 146, 255), Color.FromRgb(125, 190, 255));
        if (!string.IsNullOrWhiteSpace(spec.ReleaseYear) && spec.ReleaseYear != "N/D")
            AddMetaChip(spec.ReleaseYear, Color.FromArgb(45, 76, 195, 138), Color.FromRgb(130, 224, 175));
        if (!string.IsNullOrWhiteSpace(spec.FormFactor))
            AddMetaChip(spec.FormFactor, Color.FromArgb(45, 160, 145, 255), Color.FromRgb(192, 182, 255));
        if (!string.IsNullOrWhiteSpace(spec.UnitsSold) && spec.UnitsSold != "N/D")
            AddMetaChip($"Vendite: {spec.UnitsSold}", Color.FromArgb(42, 245, 197, 66), Color.FromRgb(245, 206, 102));

        // Local library & emulation summary
        int gameCount = App.Library?.Games.Count(g => g.SystemId == sys.Id) ?? 0;
        string gamesPart = gameCount == 1 ? "1 gioco in libreria" : $"{gameCount} giochi in libreria";
        var core = sys.GetEffectiveCore(App.Library?.Settings);
        LocalStatsText.Text = $"{gamesPart}  •  Core attivo: {core.Name}  •  {sys.NativeDisplayLabel}";

        // Web link button
        string wikiUrl = !string.IsNullOrWhiteSpace(data?.WikipediaUrl)
            ? data!.WikipediaUrl!
            : ConsoleInfoService.GetFallbackWikipediaUrl(spec);
        WikiBtn.Tag = wikiUrl;
        WikiBtn.ToolTip = Uri.TryCreate(wikiUrl, UriKind.Absolute, out var uri)
            ? $"Apri scheda web ({uri.Host})"
            : "Apri voce su Wikipedia";

        // Populate Technical Specs Grid
        SpecsGrid.Children.Clear();
        AddSpecCell("Produttore", spec.Manufacturer);
        AddSpecCell("Anno di uscita", spec.ReleaseYear);
        AddSpecCell("Generazione", spec.Generation);
        AddSpecCell("Fine produzione", spec.DiscontinuedYear);
        AddSpecCell("Processore (CPU)", spec.Cpu);
        AddSpecCell("Grafica / Video (GPU)", spec.Gpu);
        AddSpecCell("Memoria (RAM / VRAM)", spec.Memory);
        AddSpecCell("Audio", spec.Audio);
        AddSpecCell("Supporto / Media", spec.Media);
        AddSpecCell("Unità vendute", spec.UnitsSold);
        AddSpecCell("Core Libretro attivo", $"{core.Name} ({core.DllName})");
        string biosText = sys.RequiredBios.Length > 0
            ? $"BIOS: {string.Join(", ", sys.RequiredBios)}"
            : "Nessun BIOS obbligatorio";
        string extText = string.Join(" ", sys.Extensions.Take(6));
        AddSpecCell("Formati ROM & BIOS", $"{extText}  •  {biosText}");

        // Populate Media Gallery (Real photo + Controller diagram)
        _galleryItems.Clear();
        if (photoBmp != null)
            _galleryItems.Add(new GalleryMediaItem("Foto console originale", "Wikipedia / Commons", photoBmp));
        if (controllerBmp != null)
            _galleryItems.Add(new GalleryMediaItem($"Controller {sys.ShortName}", "Diagramma OpenEmu", controllerBmp));

        MediaGalleryStrip.Children.Clear();
        if (_galleryItems.Count > 0)
        {
            MediaGallerySection.Visibility = Visibility.Visible;
            for (int i = 0; i < _galleryItems.Count; i++)
            {
                int idx = i;
                var item = _galleryItems[i];
                var card = new Border
                {
                    Width = 236,
                    Margin = new Thickness(0, 0, 12, 4),
                    Background = new SolidColorBrush(Color.FromRgb(24, 26, 33)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(50, 55, 68)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8),
                    Cursor = Cursors.Hand
                };
                var sp = new StackPanel();
                var holder = new Border
                {
                    Height = 136,
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(Color.FromRgb(18, 20, 26)),
                    Padding = new Thickness(6),
                    ClipToBounds = true
                };
                holder.Child = new Image
                {
                    Source = item.Image,
                    Stretch = Stretch.Uniform
                };
                RenderOptions.SetBitmapScalingMode(holder.Child, BitmapScalingMode.HighQuality);
                sp.Children.Add(holder);
                sp.Children.Add(new TextBlock
                {
                    Text = $"{item.Label} ({item.Source})",
                    FontSize = 11,
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 1),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                card.Child = sp;

                card.MouseEnter += (_, _) => card.BorderBrush = (Brush)FindResource("AccentBlueBrush");
                card.MouseLeave += (_, _) => card.BorderBrush = new SolidColorBrush(Color.FromRgb(50, 55, 68));
                card.MouseLeftButtonDown += (_, _) => OpenLightbox(idx);
                MediaGalleryStrip.Children.Add(card);
            }
        }
        else
        {
            MediaGallerySection.Visibility = Visibility.Collapsed;
        }

        // Overview + Notable Games + Wikipedia History
        StatusBannerText.Visibility = Visibility.Collapsed;

        string overviewText = !string.IsNullOrWhiteSpace(data?.Overview)
            ? data!.Overview!
            : spec.Summary;
        OverviewText.Text = !string.IsNullOrWhiteSpace(overviewText)
            ? overviewText
            : $"{sys.Name} è supportata in OpenEmuWin tramite il core {core.Name}.";

        if (!string.IsNullOrWhiteSpace(spec.NotableGames))
        {
            NotableGamesText.Text = spec.NotableGames;
            NotableGamesBorder.Visibility = Visibility.Visible;
        }
        else
        {
            NotableGamesBorder.Visibility = Visibility.Collapsed;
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
            : "Fonti: Scheda tecnica OpenEmuWin";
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

    private void AddSpecCell(string label, string? value)
    {
        var cell = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(22, 24, 31)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(40, 44, 54)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(11, 8, 11, 8),
            Margin = new Thickness(0, 0, 8, 8)
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = label.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextMutedBrush")
        });
        sp.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(value) ? "N/D" : value,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(220, 224, 234)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0)
        });
        cell.Child = sp;
        SpecsGrid.Children.Add(cell);
    }

    private void OpenLightbox(int index)
    {
        if (_galleryItems.Count == 0) return;
        _lightboxIndex = Math.Clamp(index, 0, _galleryItems.Count - 1);
        var item = _galleryItems[_lightboxIndex];
        LightboxImg.Source = item.Image;
        LightboxCaptionText.Text = $"{item.Label}  •  {item.Source} ({_lightboxIndex + 1}/{_galleryItems.Count})";
        LightboxPrevBtn.IsEnabled = _galleryItems.Count > 1;
        LightboxNextBtn.IsEnabled = _galleryItems.Count > 1;
        LightboxOverlay.Visibility = Visibility.Visible;
    }

    private void HeroPhoto_Click(object sender, MouseButtonEventArgs e)
    {
        if (_galleryItems.Count > 0)
            OpenLightbox(0);
    }

    private void ShowGames_Click(object sender, RoutedEventArgs e)
    {
        SelectConsoleRequested?.Invoke(CurrentConsole.Id);
        Owner?.Activate();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await FetchForCurrentAsync(forceRefresh: true);

    private void Controls_Click(object sender, RoutedEventArgs e) => OpenControlsRequested?.Invoke(CurrentConsole.Id);

    private void OpenWiki_Click(object sender, RoutedEventArgs e)
    {
        if (WikiBtn.Tag is string url && !string.IsNullOrWhiteSpace(url))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void PrevConsole_Click(object sender, RoutedEventArgs e)
    {
        if (_consoles.Count <= 1) return;
        _currentIndex = (_currentIndex - 1 + _consoles.Count) % _consoles.Count;
        LoadCurrentConsole();
        MainScrollViewer.ScrollToTop();
    }

    private void NextConsole_Click(object sender, RoutedEventArgs e)
    {
        if (_consoles.Count <= 1) return;
        _currentIndex = (_currentIndex + 1) % _consoles.Count;
        LoadCurrentConsole();
        MainScrollViewer.ScrollToTop();
    }

    private void LightboxPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_galleryItems.Count <= 1) return;
        OpenLightbox((_lightboxIndex - 1 + _galleryItems.Count) % _galleryItems.Count);
    }

    private void LightboxNext_Click(object sender, RoutedEventArgs e)
    {
        if (_galleryItems.Count <= 1) return;
        OpenLightbox((_lightboxIndex + 1) % _galleryItems.Count);
    }

    private void LightboxClose_Click(object sender, RoutedEventArgs e) => LightboxOverlay.Visibility = Visibility.Collapsed;
    private void LightboxBackdrop_Click(object sender, MouseButtonEventArgs e) => LightboxOverlay.Visibility = Visibility.Collapsed;
    private void LightboxCard_StopPropagation(object sender, MouseButtonEventArgs e) => e.Handled = true;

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

        if (e.Key == Key.Left) { PrevConsole_Click(sender, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.Right) { NextConsole_Click(sender, new RoutedEventArgs()); e.Handled = true; }
    }

    protected override void OnClosed(EventArgs e)
    {
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        base.OnClosed(e);
    }

    private static BitmapImage? LoadBitmapFromFileSafe(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapImage? LoadControllerBitmapSafe(string systemId)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/OpenEmuWin;component/Assets/ConsoleControllers/{systemId}.png", UriKind.Absolute);
            var bmp = new BitmapImage(uri);
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
