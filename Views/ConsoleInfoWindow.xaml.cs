using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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
    private readonly HashSet<string> _autoFetchAttempted = new(StringComparer.OrdinalIgnoreCase);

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

        bool needsFetch = cached == null || !cached.HasPhoto || string.IsNullOrWhiteSpace(cached.History);
        if (needsFetch && _autoFetchAttempted.Add(sys.Id))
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
        ApplyHeroSpotlight(sys);

        ManufacturerEyebrowText.Text = !string.IsNullOrWhiteSpace(spec.Manufacturer)
            ? spec.Manufacturer
            : sys.Manufacturer;

        ConsoleTitleText.Text = !string.IsNullOrWhiteSpace(spec.FullName)
            ? spec.FullName
            : sys.Name;

        // Meta chips (clean single row; sales & lifecycle shown right below in Timeline)
        MetaChipsPanel.Children.Clear();
        if (!string.IsNullOrWhiteSpace(spec.Generation))
            AddMetaChip(spec.Generation, Color.FromArgb(46, 46, 146, 255), Color.FromRgb(125, 190, 255));
        if (!string.IsNullOrWhiteSpace(spec.ReleaseYear) && spec.ReleaseYear != "N/D")
            AddMetaChip(spec.ReleaseYear, Color.FromArgb(45, 76, 195, 138), Color.FromRgb(130, 224, 175));
        if (!string.IsNullOrWhiteSpace(spec.FormFactor))
            AddMetaChip(spec.FormFactor, Color.FromArgb(45, 160, 145, 255), Color.FromRgb(192, 182, 255));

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

        // Populate Technical Specs (Proposal C: 2-view compact card)
        PopulateSpecsViews(sys, spec, core);

        // Populate Media Gallery (Real photo + Controller diagram)
        _galleryItems.Clear();
        if (photoBmp != null)
            _galleryItems.Add(new GalleryMediaItem("Foto console originale", "Wikipedia / Commons", photoBmp));
        if (controllerBmp != null)
            _galleryItems.Add(new GalleryMediaItem($"Controller {sys.ShortName}", "Diagramma OpenEmu", controllerBmp));

        MediaGalleryStrip.Children.Clear();
        if (_galleryItems.Count > 0)
        {
            var accentRgb = ParseAccentColor(sys.AccentColor);
            var thumbSpotBrush = CreateGallerySpotBrush(accentRgb);

            MediaGallerySection.Visibility = Visibility.Visible;
            for (int i = 0; i < _galleryItems.Count; i++)
            {
                int idx = i;
                var item = _galleryItems[i];
                var card = new Border
                {
                    Width = 236,
                    Margin = new Thickness(0, 0, 12, 4),
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8),
                    Cursor = Cursors.Hand
                };
                var sp = new StackPanel();
                var img = new Image
                {
                    Source = item.Image,
                    Height = 136,
                    Stretch = Stretch.Uniform,
                    Effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        BlurRadius = 14,
                        ShadowDepth = 4,
                        Opacity = 0.55,
                        Color = Colors.Black
                    }
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                var imgFrame = new Border
                {
                    Height = 144,
                    CornerRadius = new CornerRadius(8),
                    Background = thumbSpotBrush,
                    Padding = new Thickness(6, 4, 6, 4),
                    Child = img
                };
                sp.Children.Add(imgFrame);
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

                var hoverBg = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
                hoverBg.Freeze();
                card.MouseEnter += (_, _) => card.Background = hoverBg;
                card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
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

    private void ApplyHeroSpotlight(ConsoleSystem sys)
    {
        if (HeroSpotOuter == null || HeroSpotInner == null) return;

        Color accent = ParseAccentColor(sys.AccentColor);
        // Gentle luminance lift so darker brand accents (e.g. Saturn blue, PS1 slate) read smoothly on #141518
        byte r = (byte)Math.Min(255, accent.R + (255 - accent.R) * 0.16);
        byte g = (byte)Math.Min(255, accent.G + (255 - accent.G) * 0.16);
        byte b = (byte)Math.Min(255, accent.B + (255 - accent.B) * 0.16);

        // Calibrated Variant 2A (Radius 2.0x, Brightness 75%): wide soft-focus accent aura + subtle neutral inner lift
        var outerBrush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        outerBrush.GradientStops.Add(new GradientStop(Color.FromArgb(34, r, g, b), 0.0));
        outerBrush.GradientStops.Add(new GradientStop(Color.FromArgb(12, r, g, b), 0.44));
        outerBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, r, g, b), 0.84));
        outerBrush.Freeze();
        HeroSpotOuter.Fill = outerBrush;

        var innerBrush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        innerBrush.GradientStops.Add(new GradientStop(Color.FromArgb(17, 235, 242, 255), 0.0));
        innerBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 235, 242, 255), 0.74));
        innerBrush.Freeze();
        HeroSpotInner.Fill = innerBrush;
    }

    private static RadialGradientBrush CreateGallerySpotBrush(Color accent)
    {
        byte r = (byte)Math.Min(255, accent.R + (255 - accent.R) * 0.16);
        byte g = (byte)Math.Min(255, accent.G + (255 - accent.G) * 0.16);
        byte b = (byte)Math.Min(255, accent.B + (255 - accent.B) * 0.16);

        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.55,
            RadiusY = 0.55
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(20, 235, 242, 255), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(14, r, g, b), 0.46));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, r, g, b), 0.85));
        brush.Freeze();
        return brush;
    }

    private static Color ParseAccentColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                if (ColorConverter.ConvertFromString(hex) is Color c)
                    return c;
            }
            catch { }
        }
        return Color.FromRgb(46, 146, 255);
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

    private void SpecViewTab_Changed(object sender, RoutedEventArgs e)
    {
        if (SpecReadyPanel == null || SpecHardwarePanel == null) return;
        bool ready = SpecTabReadyBtn.IsChecked == true;
        SpecReadyPanel.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        SpecHardwarePanel.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PopulateSpecsViews(ConsoleSystem sys, ConsoleHardwareSpec spec, EmulatorCoreInfo core)
    {
        // --- VIEW 1: Pronto a giocare ---
        var (yearsRange, beforePct, spanPct, afterPct) = BuildTimelineInfo(spec.ReleaseYear, spec.DiscontinuedYear);
        SpecTimelineYearsText.Text = yearsRange;
        SpecTimelineBeforeCol.Width = new GridLength(beforePct, GridUnitType.Star);
        SpecTimelineSpanCol.Width = new GridLength(spanPct, GridUnitType.Star);
        SpecTimelineAfterCol.Width = new GridLength(afterPct, GridUnitType.Star);
        SpecTimelineContainer.ToolTip = $"Periodo attivo: {yearsRange} (scala storica 1970 – Oggi)";

        var timelineSubParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(spec.UnitsSold) && spec.UnitsSold != "N/D")
            timelineSubParts.Add(spec.UnitsSold);
        if (!string.IsNullOrWhiteSpace(spec.FormFactor))
            timelineSubParts.Add(spec.FormFactor);
        SpecTimelineSubText.Text = timelineSubParts.Count > 0 ? string.Join("  •  ", timelineSubParts) : spec.Manufacturer;

        // Quick hardware identity pills
        QuickHardwarePillsPanel.Children.Clear();
        foreach (string pillText in BuildQuickHardwarePills(sys, spec))
        {
            var pill = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(33, 37, 49)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(48, 54, 71)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 6, 6)
            };
            pill.Child = new TextBlock
            {
                Text = pillText,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = new SolidColorBrush(Color.FromRgb(220, 224, 234))
            };
            QuickHardwarePillsPanel.Children.Add(pill);
        }

        // Core active status
        bool coreInstalled = App.Cores != null && App.Cores.IsCoreInstalled(core);
        SpecCoreNameText.Text = core.Name;
        SpecCoreStatusText.Text = coreInstalled ? "● Installato" : "○ Download automatico al 1° avvio";
        SpecCoreStatusText.Foreground = coreInstalled
            ? new SolidColorBrush(Color.FromRgb(76, 195, 138))
            : new SolidColorBrush(Color.FromRgb(154, 161, 178));
        SpecCoreDllText.Text = $"({core.DllName})";

        // ROM format pills + BIOS status badge
        SpecFormatsAndBiosPanel.Children.Clear();
        SpecFormatsAndBiosPanel.Children.Add(new TextBlock
        {
            Text = "Formati ROM:",
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 4)
        });

        foreach (string ext in sys.Extensions.Take(8))
        {
            var extPill = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(34, 38, 49)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(50, 56, 72)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 5, 4),
                VerticalAlignment = VerticalAlignment.Center
            };
            extPill.Child = new TextBlock
            {
                Text = ext,
                FontSize = 11,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(Color.FromRgb(201, 209, 226))
            };
            SpecFormatsAndBiosPanel.Children.Add(extPill);
        }

        // BIOS semantic badge
        bool hasReqBios = sys.RequiredBios.Length > 0;
        bool allBiosPresent = hasReqBios && App.Library != null &&
                              sys.RequiredBios.All(b => App.Library.BiosFileExists(sys.Id, b));

        string biosBadgeText;
        Color biosBg, biosBorder, biosFg;
        if (!hasReqBios)
        {
            biosBadgeText = string.Equals(sys.Id, "arcade", StringComparison.OrdinalIgnoreCase)
                ? "✓ Nessun BIOS obbligatorio (neogeo.zip opz.)"
                : "✓ Nessun BIOS obbligatorio";
            biosBg = Color.FromArgb(36, 76, 195, 138);
            biosBorder = Color.FromArgb(90, 76, 195, 138);
            biosFg = Color.FromRgb(130, 224, 175);
        }
        else if (allBiosPresent)
        {
            biosBadgeText = $"● BIOS presente ({string.Join(", ", sys.RequiredBios.Take(2))}{(sys.RequiredBios.Length > 2 ? "…" : "")})";
            biosBg = Color.FromArgb(36, 76, 195, 138);
            biosBorder = Color.FromArgb(90, 76, 195, 138);
            biosFg = Color.FromRgb(130, 224, 175);
        }
        else
        {
            biosBadgeText = $"⚠ BIOS richiesto: {string.Join(", ", sys.RequiredBios.Take(2))}{(sys.RequiredBios.Length > 2 ? "…" : "")}";
            biosBg = Color.FromArgb(42, 245, 197, 66);
            biosBorder = Color.FromArgb(105, 245, 197, 66);
            biosFg = Color.FromRgb(245, 206, 102);
        }

        var biosPill = new Border
        {
            Background = new SolidColorBrush(biosBg),
            BorderBrush = new SolidColorBrush(biosBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(6, 0, 0, 4),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = hasReqBios ? $"File BIOS richiesti: {string.Join(", ", sys.RequiredBios)}" : "Questa console non richiede file BIOS esterni."
        };
        biosPill.Child = new TextBlock
        {
            Text = biosBadgeText,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(biosFg)
        };
        SpecFormatsAndBiosPanel.Children.Add(biosPill);

        // --- VIEW 2: Dettagli Hardware ---
        SpecCpuText.Text = string.IsNullOrWhiteSpace(spec.Cpu) ? "N/D" : spec.Cpu;
        SpecGpuText.Text = string.IsNullOrWhiteSpace(spec.Gpu) ? "N/D" : spec.Gpu;
        SpecMemoryText.Text = string.IsNullOrWhiteSpace(spec.Memory) ? "N/D" : spec.Memory;
        SpecAudioText.Text = string.IsNullOrWhiteSpace(spec.Audio) ? "N/D" : spec.Audio;
        SpecMediaDetailText.Text = string.IsNullOrWhiteSpace(spec.Media) ? "N/D" : spec.Media;

        var anagraphics = new List<string>();
        if (!string.IsNullOrWhiteSpace(spec.Manufacturer)) anagraphics.Add($"Produttore: {spec.Manufacturer}");
        if (!string.IsNullOrWhiteSpace(spec.ReleaseYear) && spec.ReleaseYear != "N/D") anagraphics.Add($"Uscita: {spec.ReleaseYear}");
        if (!string.IsNullOrWhiteSpace(spec.DiscontinuedYear) && spec.DiscontinuedYear != "N/D") anagraphics.Add($"Fine prod.: {spec.DiscontinuedYear}");
        SpecAnagraphicsDetailText.Text = string.Join("  •  ", anagraphics);
    }

    private static (string label, double beforePct, double spanPct, double afterPct) BuildTimelineInfo(string? releaseYear, string? discontinuedYear)
    {
        const double axisStart = 1970.0;
        const double axisEnd = 2025.0;
        const double axisRange = axisEnd - axisStart; // 55 years

        var startMatch = Regex.Match(releaseYear ?? "", @"\b(19|20)\d{2}\b");
        var endMatches = Regex.Matches(discontinuedYear ?? "", @"\b(19|20)\d{2}\b");
        bool ongoing = (discontinuedYear ?? "").Contains("attività", StringComparison.OrdinalIgnoreCase)
                    || (releaseYear ?? "").Contains("oggi", StringComparison.OrdinalIgnoreCase);

        if (startMatch.Success)
        {
            int start = int.Parse(startMatch.Value);
            int end;
            string label;

            if (ongoing)
            {
                end = (int)axisEnd;
                label = $"{start} — Oggi";
            }
            else if (endMatches.Count > 0)
            {
                end = Math.Max(start, int.Parse(endMatches[^1].Value));
                int span = Math.Max(1, end - start);
                label = $"{start} — {end} ({span} {(span == 1 ? "anno" : "anni")})";
            }
            else
            {
                end = Math.Min((int)axisEnd, start + 6);
                label = $"Dal {start}";
            }

            double clampedStart = Math.Clamp(start, axisStart, axisEnd - 2);
            double clampedEnd = Math.Clamp(end, clampedStart + 1, axisEnd);

            double before = (clampedStart - axisStart) / axisRange * 100.0;
            double spanPct = Math.Max(4.5, (clampedEnd - clampedStart) / axisRange * 100.0);
            if (before + spanPct > 100.0)
                before = Math.Max(0.0, 100.0 - spanPct);
            double after = Math.Max(0.001, 100.0 - before - spanPct);

            return (label, Math.Max(0.001, before), spanPct, after);
        }

        string fallback = !string.IsNullOrWhiteSpace(releaseYear) ? releaseYear : "N/D";
        return (fallback, 0.001, 100.0, 0.001);
    }

    private static List<string> BuildQuickHardwarePills(ConsoleSystem sys, ConsoleHardwareSpec spec)
    {
        var pills = new List<string>();

        // 1. Generation / bit era
        if (!string.IsNullOrWhiteSpace(spec.Generation))
        {
            var paren = Regex.Match(spec.Generation, @"\(([^)]+)\)");
            if (paren.Success && paren.Groups[1].Value.Length <= 22)
                pills.Add(paren.Groups[1].Value);
            else if (spec.Generation.Length <= 24)
                pills.Add(spec.Generation);
            else
                pills.Add(spec.Generation[..22].TrimEnd() + "…");
        }

        // 2. CPU clock speed (or Arcade JAMMA)
        if (!string.IsNullOrWhiteSpace(spec.Cpu))
        {
            var freq = Regex.Match(spec.Cpu, @"\d+(?:[.,]\d+)?\s*(?:MHz|GHz|kHz)", RegexOptions.IgnoreCase);
            if (freq.Success)
                pills.Add($"CPU {freq.Value}");
            else if (string.Equals(sys.Id, "arcade", StringComparison.OrdinalIgnoreCase))
                pills.Add("Schede JAMMA");
        }

        // 3. Native display
        string displayPill = sys.IsVectorDisplay
            ? "Monitor Vector CRT"
            : sys.DefaultVideoFilter switch
            {
                VideoFilterMode.LcdGrid => "LCD Portatile",
                VideoFilterMode.LedVisor => "Visore LED",
                VideoFilterMode.CrtArcade => "CRT Arcade PVM",
                VideoFilterMode.CrtRfAntenna => "TV CRT (Antenna RF)",
                VideoFilterMode.SmoothBilinear => "480p / TV CRT",
                VideoFilterMode.Bicubic => "Bicubico HD",
                _ => "TV CRT"
            };
        pills.Add(displayPill);

        // 4. Short physical media
        string mediaLower = (spec.Media ?? "").ToLowerInvariant();
        string mediaPill = mediaLower switch
        {
            var m when m.Contains("umd") => "UMD",
            var m when m.Contains("mini-dvd") || m.Contains("optical disc") => "Mini-DVD",
            var m when m.Contains("cd-rom") || m.Contains("cd") => "CD-ROM",
            var m when m.Contains("hucard") => "HuCard",
            var m when m.Contains("floppy") || m.Contains("quick disk") => "Quick Disk",
            var m when m.Contains("pcb") || m.Contains("multi-rom") => "PCB / ROM Set",
            var m when m.Contains("game card") || m.Contains("scheda") => "Game Card",
            var m when m.Contains("cartucc") => "Cartucce ROM",
            _ => ""
        };
        if (!string.IsNullOrWhiteSpace(mediaPill))
            pills.Add(mediaPill);

        return pills;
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
