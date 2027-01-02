using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OpenEmuWin.Core;
using OpenEmuWin.Models;
using OpenEmuWin.Services;

namespace OpenEmuWin.Views;

public partial class MainWindow : Window
{
    private string _currentNavMode = "all"; // "all", "savestates", "screenshots", "system:<id>", "collection:<id>"
    private bool _isFullscreen;
    private bool _isScanning;
    private CancellationTokenSource? _scanCts;
    private WindowStyle _prevWindowStyle;
    private ResizeMode _prevResizeMode;
    private readonly Dictionary<string, Process> _runningGameProcesses = new(StringComparer.OrdinalIgnoreCase);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public bool IsGameRunning => GameCanvas.Visibility == Visibility.Visible;
    public bool HasActiveGameWindows => _runningGameProcesses.Values.Any(p => { try { return !p.HasExited; } catch { return false; } });
    private WindowState _prevWindowState;
    private List<GameEntry> _currentDisplayedGames = new();
    private Dictionary<string, GameVariantGroup> _variantLookup = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string? Year, string? Developer, string? Players, DateTime LastWriteUtc)> _metaCache = new(StringComparer.Ordinal);
    private Dictionary<string, (string? Year, string? Developer, string? PlayersHint)>? _openVgdbMetaCache;
    private string _listSortColumn = "title";
    private bool _listSortDescending;

    private sealed class GameListRow
    {
        public GameEntry Game { get; init; } = null!;
        public string CoverStatus { get; init; } = "—";
        public string TitleDisplay { get; init; } = "";
        public string VariantCountDisplay { get; init; } = "";
        public int VariantCount { get; init; } = 1;
        public string SystemName { get; init; } = "";
        public string YearDisplay { get; init; } = "";
        public int YearSort { get; init; }
        public string DeveloperDisplay { get; init; } = "";
        public string CoreDisplay { get; init; } = "";
        public string BiosStatus { get; init; } = "—";
        public string LastPlayedDisplay { get; init; } = "";
        public int PlayCount { get; init; }
        public string PlayTimeDisplay { get; init; } = "";
    }
    private GameEntry? _inspectedGame;
    private GameInfoData? _inspectedGameData;
    private ConsoleInfoWindow? _consoleInfoWindow;
    private CancellationTokenSource? _infoCts;
    private List<GameInfoScreenshot> _lightboxShots = new();
    private int _lightboxIndex;
    private GamepadUiNavigator? _gamepadNav;
    private bool _gamepadInSidebar;
    private RadioButton? _gamepadHighlightedSidebarItem;
    private sealed class GameCardHolder
    {
        public GameEntry Game { get; }
        public GameCardVisuals? Visuals { get; set; }
        public GameCardHolder(GameEntry game) => Game = game;
    }

    private sealed class GameCardVisuals
    {
        public Border ArtBox { get; init; } = null!;
        public ScaleTransform ArtScale { get; init; } = null!;
        public Grid ArtGrid { get; init; } = null!;
        public UIElement InnerGlow { get; init; } = null!;
        public Border PlayOverlay { get; init; } = null!;
        public TranslateTransform ButtonsTransform { get; init; } = null!;
        public Button InfoBtn { get; init; } = null!;
        public TextBlock TitleBlock { get; init; } = null!;
    }

    private double _gridSlotWidth = 170;
    private double _gridSlotHeight = 236;
    private double _gridCardHeight = 278;

    private readonly Dictionary<string, (Border card, Border artBox, ScaleTransform artScale, Grid artGrid, UIElement innerGlow, Border playOverlay, Button infoBtn, TextBlock titleBlock, double slotWidth, double slotHeight)> _cardArtMap = new();

    private static readonly SolidColorBrush CardTitleDefaultBrush = CreateFrozenBrush(Color.FromRgb(232, 235, 242));
    private static readonly SolidColorBrush CardTitleActiveBrush = CreateFrozenBrush(Color.FromRgb(120, 200, 255));
    private static readonly SolidColorBrush ShelfPlaqueTextBrush = CreateFrozenBrush(Color.FromRgb(245, 235, 214));
    private static readonly SolidColorBrush ShelfPlaqueTextActiveBrush = CreateFrozenBrush(Color.FromRgb(255, 224, 152));
    private static readonly SolidColorBrush TechPlaqueTextBrush = CreateFrozenBrush(Color.FromRgb(234, 242, 250));
    private static readonly SolidColorBrush TechPlaqueTextActiveBrush = CreateFrozenBrush(Color.FromRgb(160, 224, 255));
    private static readonly LinearGradientBrush ShelfGlassReflectionMask = CreateFrozenMultiStopLinear(
        new Point(0, 0), new Point(0, 1),
        (0.00, Color.FromArgb(165, 0, 0, 0)),
        (0.35, Color.FromArgb(92, 0, 0, 0)),
        (0.75, Color.FromArgb(30, 0, 0, 0)),
        (1.00, Color.FromArgb(0, 0, 0, 0)));
    private static readonly System.Windows.Media.Effects.BlurEffect ShelfGlassReflectionBlur = CreateFrozenBlur(2.2);

    private static System.Windows.Media.Effects.BlurEffect CreateFrozenBlur(double radius)
    {
        var eff = new System.Windows.Media.Effects.BlurEffect
        {
            Radius = radius,
            KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
        };
        eff.Freeze();
        return eff;
    }
    private static readonly ScaleTransform FlipVerticalTransform = CreateFrozenFlipY();

    private static ScaleTransform CreateFrozenFlipY()
    {
        var t = new ScaleTransform(1, -1);
        t.Freeze();
        return t;
    }
    private static readonly SolidColorBrush ShelfPlaqueBorderBrush = CreateFrozenBrush(Color.FromRgb(154, 122, 78));
    private static readonly SolidColorBrush ShelfPlaqueBorderActiveBrush = CreateFrozenBrush(Color.FromRgb(226, 186, 118));
    private static readonly SolidColorBrush ShelfPlaqueRivetBrush = CreateFrozenBrush(Color.FromRgb(186, 150, 96));
    private static readonly LinearGradientBrush ShelfPlaqueBgBrush = CreateFrozenLinearGradient(Color.FromRgb(94, 71, 44), Color.FromRgb(64, 46, 27));
    private static readonly LinearGradientBrush ShelfCoverSheenBrush = CreateFrozenMultiStopLinear(
        new Point(0, 0), new Point(0, 1),
        (0.00, Color.FromArgb(62, 255, 255, 255)),
        (0.28, Color.FromArgb(18, 255, 255, 255)),
        (1.00, Color.FromArgb(0, 255, 255, 255)));
    private static readonly LinearGradientBrush ShelfCoverBevelBrush = CreateFrozenMultiStopLinear(
        new Point(0, 0), new Point(0, 1),
        (0.00, Color.FromArgb(115, 255, 255, 255)),
        (0.18, Color.FromArgb(36, 255, 255, 255)),
        (0.82, Color.FromArgb(20, 0, 0, 0)),
        (1.00, Color.FromArgb(95, 0, 0, 0)));
    private static readonly LinearGradientBrush ShelfCoverTopLineBrush = CreateFrozenLinearGradient(
        Color.FromArgb(100, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
    private static readonly LinearGradientBrush ShelfCoverContactShadowBrush = CreateFrozenMultiStopLinear(
        new Point(0, 0), new Point(0, 1),
        (0.00, Color.FromArgb(175, 0, 0, 0)),
        (0.55, Color.FromArgb(95, 0, 0, 0)),
        (1.00, Color.FromArgb(0, 0, 0, 0)));
    private static ImageBrush? _walnutBackBrush;
    private static ImageBrush? _metalBackBrush;

    private static Brush GetMetalBackBrush()
    {
        if (_metalBackBrush != null) return _metalBackBrush;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri("pack://application:,,,/Assets/Shelf/metal_back.png", UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();

            var brush = new ImageBrush(bmp)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 512, 512),
                Stretch = Stretch.Fill
            };
            brush.Freeze();
            _metalBackBrush = brush;
            return brush;
        }
        catch
        {
            return CreateFrozenBrush(Color.FromRgb(28, 32, 38));
        }
    }

    private bool IsHighTechShelf => IsShelfViewMode && string.Equals(App.Library?.Settings.ShelfTheme, "hightech", StringComparison.OrdinalIgnoreCase);

    private static LinearGradientBrush CreateFrozenMultiStopLinear(Point start, Point end, params (double offset, Color color)[] stops)
    {
        var gsc = new GradientStopCollection();
        foreach (var (offset, color) in stops)
            gsc.Add(new GradientStop(color, offset));
        var b = new LinearGradientBrush(gsc, start, end);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush CreateFrozenLinearGradient(Color top, Color bottom)
    {
        var b = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        b.Freeze();
        return b;
    }

    private static Brush GetWalnutBackBrush()
    {
        if (_walnutBackBrush != null) return _walnutBackBrush;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri("pack://application:,,,/Assets/Shelf/walnut_back.png", UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();

            var brush = new ImageBrush(bmp)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 512, 512),
                Stretch = Stretch.Fill
            };
            brush.Freeze();
            _walnutBackBrush = brush;
            return brush;
        }
        catch
        {
            return CreateFrozenBrush(Color.FromRgb(56, 36, 23));
        }
    }

    private bool IsShelfViewMode => ShelfViewBtn?.IsChecked == true;

    private static bool IsTextBlockTruncated(TextBlock tb)
    {
        if (string.IsNullOrEmpty(tb.Text) || tb.ActualWidth <= 0) return false;
        var dpi = VisualTreeHelper.GetDpi(tb);
        var formatted = new FormattedText(
            tb.Text,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch),
            tb.FontSize,
            Brushes.Black,
            dpi.PixelsPerDip);
        return formatted.Width > tb.ActualWidth + 0.5;
    }
    private static readonly SolidColorBrush CardSubTitleBrush = CreateFrozenBrush(Color.FromRgb(130, 136, 150));
    private static readonly SolidColorBrush CardFallbackTextBrush = CreateFrozenBrush(Color.FromRgb(230, 234, 242));
    private static readonly SolidColorBrush CardArtBgBrush = CreateFrozenBrush(Color.FromRgb(28, 30, 36));
    private static readonly SolidColorBrush CardPlayOverlayBrush = CreateFrozenBrush(Color.FromArgb(98, 10, 14, 22));
    private static readonly SolidColorBrush CardMulti1BgBrush = CreateFrozenBrush(Color.FromRgb(24, 27, 34));
    private static readonly SolidColorBrush CardMulti1BorderBrush = CreateFrozenBrush(Color.FromRgb(58, 63, 77));
    private static readonly SolidColorBrush CardMulti2BgBrush = CreateFrozenBrush(Color.FromRgb(32, 36, 46));
    private static readonly SolidColorBrush CardMulti2BorderBrush = CreateFrozenBrush(Color.FromRgb(74, 81, 100));
    private static readonly SolidColorBrush CardBadgeBgBrush = CreateFrozenBrush(Color.FromArgb(215, 18, 22, 30));
    private static readonly SolidColorBrush CardBadgeBorderBrush = CreateFrozenBrush(Color.FromArgb(150, 120, 184, 255));
    private static readonly SolidColorBrush CardBadgeFgBrush = CreateFrozenBrush(Color.FromRgb(220, 236, 255));
    private static readonly SolidColorBrush CardCircleWhiteBrush = CreateFrozenBrush(Color.FromRgb(250, 252, 255));
    private static readonly SolidColorBrush CardInfoBorderDefaultBrush = CreateFrozenBrush(Color.FromArgb(95, 255, 255, 255));
    private static readonly SolidColorBrush CardInfoBorderActiveBrush = CreateFrozenBrush(Color.FromRgb(51, 145, 255));
    private static readonly SolidColorBrush CardRemoveMenuFgBrush = CreateFrozenBrush(Color.FromRgb(255, 110, 110));
    private static readonly System.Windows.Media.Effects.DropShadowEffect CardDefaultShadowEffect = CreateFrozenShadow(Colors.Black, 14, 4, 0.55);
    private static readonly System.Windows.Media.Effects.DropShadowEffect CardActiveGlowEffect = CreateFrozenShadow(Color.FromRgb(64, 172, 255), 26, 0, 0.98);
    private static readonly System.Windows.Media.Effects.DropShadowEffect CardCircleShadowEffect = CreateFrozenShadow(Colors.Black, 12, 2, 0.45);
    private static readonly TranslateTransform CardMultiOffset8Transform = CreateFrozenTranslate(8, -8);
    private static readonly TranslateTransform CardMultiOffset4Transform = CreateFrozenTranslate(4, -4);

    private static TranslateTransform CreateFrozenTranslate(double x, double y)
    {
        var t = new TranslateTransform(x, y);
        t.Freeze();
        return t;
    }

    private static System.Windows.Media.Effects.DropShadowEffect CreateFrozenShadow(Color color, double blur, double depth, double opacity)
    {
        var fx = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = color,
            BlurRadius = blur,
            ShadowDepth = depth,
            Opacity = opacity
        };
        fx.Freeze();
        return fx;
    }

    private static readonly IEasingFunction HoverEaseOut = CreateFrozenCubicEase(EasingMode.EaseOut);
    private static readonly IEasingFunction HoverEaseIn = CreateFrozenCubicEase(EasingMode.EaseIn);
    private static readonly LinearGradientBrush InnerGlowTopBrush = CreateEdgeGlowBrush(new Point(0.5, 0), new Point(0.5, 1));
    private static readonly LinearGradientBrush InnerGlowBottomBrush = CreateEdgeGlowBrush(new Point(0.5, 1), new Point(0.5, 0));
    private static readonly LinearGradientBrush InnerGlowLeftBrush = CreateEdgeGlowBrush(new Point(0, 0.5), new Point(1, 0.5));
    private static readonly LinearGradientBrush InnerGlowRightBrush = CreateEdgeGlowBrush(new Point(1, 0.5), new Point(0, 0.5));
    private static readonly SolidColorBrush CardDefaultBorderBrush = CreateFrozenBrush(Color.FromRgb(48, 52, 62));
    private static readonly SolidColorBrush CardHoverBorderBrush = CreateFrozenBrush(Color.FromArgb(170, 51, 145, 255));
    private static readonly SolidColorBrush CardActiveBorderBrush = CreateFrozenBrush(Color.FromRgb(115, 202, 255));

    private static IEasingFunction CreateFrozenCubicEase(EasingMode mode)
    {
        var ease = new CubicEase { EasingMode = mode };
        ease.Freeze();
        return ease;
    }

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush CreateEdgeGlowBrush(Point start, Point end)
    {
        var b = new LinearGradientBrush
        {
            StartPoint = start,
            EndPoint = end,
            GradientStops = new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(92, 46, 146, 255), 0.0),
                new GradientStop(Color.FromArgb(30, 46, 146, 255), 0.38),
                new GradientStop(Color.FromArgb(0, 46, 146, 255), 1.0)
            }
        };
        b.Freeze();
        return b;
    }

    public MainWindow()
    {
        InitializeComponent();

        ZoomSlider.Value = App.Library.Settings.CoverZoom;
        _listSortColumn = string.IsNullOrWhiteSpace(App.Library.Settings.GridSortColumn) ? "title" : App.Library.Settings.GridSortColumn;
        _listSortDescending = App.Library.Settings.GridSortDesc;
        SyncGridSortComboSelection();
        if (PopulatedOnlyBtn != null)
            PopulatedOnlyBtn.IsChecked = App.Library.Settings.ShowOnlyPopulatedSystems;
        if (GroupVariantsBtn != null)
            GroupVariantsBtn.IsChecked = App.Library.Settings.GroupGameVariants;
        if (string.Equals(App.Library.Settings.LibraryViewMode, "list", StringComparison.OrdinalIgnoreCase) && ListViewBtn != null)
            ListViewBtn.IsChecked = true;
        else if (string.Equals(App.Library.Settings.LibraryViewMode, "shelf", StringComparison.OrdinalIgnoreCase) && ShelfViewBtn != null)
            ShelfViewBtn.IsChecked = true;

        GameCanvas.StopRequested += OnGameStopRequested;
        GameCanvas.FullscreenToggleRequested += ToggleFullscreen;
        GameCanvas.OpenControlsRequested += sysId => OpenPreferences("Controls", sysId);
        App.Library.GameArtUpdated += OnGameArtUpdated;
        App.Library.GameMetadataUpdated += OnGameMetadataUpdated;

        Title = GetAppTitle();
        RebuildSidebar();
        RefreshCurrentView();

        Loaded += async (_, _) =>
        {
            _gamepadNav = new GamepadUiNavigator(this, () => !IsGameRunning)
            {
                UseConfirmChordMode = true
            };
            _gamepadNav.ActionTriggered += OnMainWindowGamepadAction;
            _gamepadNav.Start();
            await RunStartupScanAsync();
        };
        Closed += (_, _) => _gamepadNav?.Dispose();
    }

    private async void OnMainWindowGamepadAction(GamepadUiAction action)
    {
        if (IsGameRunning) return;

        // If screenshot Lightbox is open, route D-Pad/bumpers/B directly to Lightbox
        if (ScreenshotLightboxOverlay.Visibility == Visibility.Visible)
        {
            if (action is GamepadUiAction.Left or GamepadUiAction.PrevSection)
            {
                if (_lightboxShots.Count > 1) OpenLightbox((_lightboxIndex - 1 + _lightboxShots.Count) % _lightboxShots.Count);
            }
            else if (action is GamepadUiAction.Right or GamepadUiAction.NextSection)
            {
                if (_lightboxShots.Count > 1) OpenLightbox((_lightboxIndex + 1) % _lightboxShots.Count);
            }
            else if (action is GamepadUiAction.Cancel or GamepadUiAction.Confirm)
            {
                ScreenshotLightboxOverlay.Visibility = Visibility.Collapsed;
            }
            return;
        }

        // Spatial 1-button chord context switch: Hold Action + Left = Sidebar, Hold Action + Right = Games
        if (action == GamepadUiAction.FocusSidebar)
        {
            SetGamepadSidebarFocus(true);
            return;
        }
        if (action == GamepadUiAction.FocusGames)
        {
            SetGamepadSidebarFocus(false);
            if (_currentDisplayedGames.Count > 0)
                SelectGameByGamepadIndex(Math.Max(0, _inspectedGame != null ? _currentDisplayedGames.FindIndex(g => g.Id == _inspectedGame.Id) : 0));
            return;
        }

        // LB / RB: cycle through all Sidebar sections (Consoles, All Games, Favorites, Recent, SaveStates, Screenshots, Collections)
        if (action is GamepadUiAction.PrevSection or GamepadUiAction.NextSection)
        {
            CycleSidebarSection(action == GamepadUiAction.NextSection ? 1 : -1, keepSidebarFocus: _gamepadInSidebar);
            return;
        }

        if (_gamepadInSidebar)
        {
            if (action == GamepadUiAction.Up)
            {
                CycleSidebarSection(-1, keepSidebarFocus: true);
                return;
            }
            if (action == GamepadUiAction.Down)
            {
                CycleSidebarSection(1, keepSidebarFocus: true);
                return;
            }
            if (action is GamepadUiAction.Confirm or GamepadUiAction.Start)
            {
                SetGamepadSidebarFocus(false);
                if (_currentDisplayedGames.Count > 0)
                    SelectGameByGamepadIndex(0);
                return;
            }
            return;
        }

        if (action == GamepadUiAction.Cancel)
        {
            if (GameInfoPanel.Visibility == Visibility.Visible)
                CloseGameInfoPanel();
            return;
        }

        if (_currentDisplayedGames.Count == 0) return;

        int curIdx = _inspectedGame != null
            ? _currentDisplayedGames.FindIndex(g => g.Id == _inspectedGame.Id)
            : -1;

        if (action is GamepadUiAction.Up or GamepadUiAction.Down or GamepadUiAction.Left or GamepadUiAction.Right)
        {
            int nextIdx;
            if (curIdx < 0)
            {
                nextIdx = 0;
            }
            else if (GamesListView.Visibility == Visibility.Visible)
            {
                int delta = action == GamepadUiAction.Down ? 1 : (action == GamepadUiAction.Up ? -1 : 0);
                nextIdx = Math.Clamp(curIdx + delta, 0, _currentDisplayedGames.Count - 1);
            }
            else
            {
                double itemW = GamesWrapPanel.ItemWidth > 10 ? GamesWrapPanel.ItemWidth : 180;
                double panelW = GamesWrapPanel.ActualWidth > 10 ? GamesWrapPanel.ActualWidth : GamesGridScroll.ViewportWidth;
                var pad = GamesWrapPanel.ContentPadding;
                double innerW = Math.Max(0.0, panelW - pad.Left - pad.Right);
                int cols = Controls.ElasticGridPanel.ComputeColumns(innerW, itemW, GamesWrapPanel.MinHorizontalGap);
                int delta = action switch
                {
                    GamepadUiAction.Left => -1,
                    GamepadUiAction.Right => 1,
                    GamepadUiAction.Up => -cols,
                    GamepadUiAction.Down => cols,
                    _ => 0
                };
                nextIdx = Math.Clamp(curIdx + delta, 0, _currentDisplayedGames.Count - 1);
            }

            SelectGameByGamepadIndex(nextIdx);
            return;
        }

        if (curIdx < 0)
        {
            SelectGameByGamepadIndex(0);
            curIdx = 0;
        }

        var selected = _currentDisplayedGames[curIdx];
        if (action is GamepadUiAction.Confirm or GamepadUiAction.Start)
        {
            await LaunchGameAsync(selected);
        }
        else if (action == GamepadUiAction.Info)
        {
            _inspectedGame = selected;
            ExpandGameInfo_Click(this, new RoutedEventArgs());
        }
        else if (action == GamepadUiAction.Favorite)
        {
            ToggleFavorite(selected);
            SelectGameByGamepadIndex(Math.Min(curIdx, Math.Max(0, _currentDisplayedGames.Count - 1)));
        }
    }

    private void SelectGameByGamepadIndex(int index)
    {
        if (index < 0 || index >= _currentDisplayedGames.Count) return;
        var game = _currentDisplayedGames[index];
        _inspectedGame = game;
        UpdateInspectedCardHighlights();

        if (GamesListView.Visibility == Visibility.Visible)
        {
            GamesListView.SelectedIndex = index;
            GamesListView.ScrollIntoView(game);
        }
        else if (index < GamesWrapPanel.Children.Count && GamesWrapPanel.Children[index] is Border cardEl)
        {
            if (cardEl.Tag is GameCardHolder holder && holder.Visuals == null)
            {
                MaterializeGameCard(cardEl, holder, _gridSlotWidth, _gridSlotHeight);
                UpdateInspectedCardHighlights();
            }
            cardEl.BringIntoView();
        }
    }

    private List<RadioButton> GetVisibleSidebarRadios()
    {
        var radios = new List<RadioButton>();
        foreach (var ch in ConsolesSidebarPanel.Children)
            if (ch is RadioButton rb && rb.Visibility == Visibility.Visible) radios.Add(rb);
        foreach (var ch in ComputersSidebarPanel.Children)
            if (ch is RadioButton rb && rb.Visibility == Visibility.Visible) radios.Add(rb);
        if (NavAllGames.Visibility == Visibility.Visible) radios.Add(NavAllGames);
        if (NavFavorites.Visibility == Visibility.Visible) radios.Add(NavFavorites);
        if (NavRecent.Visibility == Visibility.Visible) radios.Add(NavRecent);
        if (NavSaveStates.Visibility == Visibility.Visible) radios.Add(NavSaveStates);
        if (NavScreenshots.Visibility == Visibility.Visible) radios.Add(NavScreenshots);
        foreach (var ch in CollectionsSidebarPanel.Children)
            if (ch is RadioButton rb && rb.Visibility == Visibility.Visible) radios.Add(rb);
        return radios;
    }

    private void SetGamepadSidebarFocus(bool active)
    {
        if (_gamepadHighlightedSidebarItem != null)
        {
            _gamepadHighlightedSidebarItem.ClearValue(Border.BorderBrushProperty);
            _gamepadHighlightedSidebarItem.ClearValue(Border.BorderThicknessProperty);
            _gamepadHighlightedSidebarItem = null;
        }

        _gamepadInSidebar = active;
        if (!active) return;

        var radios = GetVisibleSidebarRadios();
        var current = radios.FirstOrDefault(r => r.IsChecked == true) ?? radios.FirstOrDefault();
        if (current != null)
        {
            current.BorderBrush = new SolidColorBrush(Color.FromRgb(120, 184, 255));
            current.BorderThickness = new Thickness(1.5);
            current.BringIntoView();
            current.Focus();
            _gamepadHighlightedSidebarItem = current;
        }
    }

    private void CycleSidebarSection(int step, bool keepSidebarFocus = false)
    {
        var radios = GetVisibleSidebarRadios();
        if (radios.Count == 0) return;
        int cur = radios.FindIndex(r => r.IsChecked == true);
        int next = cur < 0 ? 0 : (cur + step + radios.Count) % radios.Count;
        radios[next].IsChecked = true;
        radios[next].BringIntoView();
        if (keepSidebarFocus)
            SetGamepadSidebarFocus(true);
        else if (_currentDisplayedGames.Count > 0)
            SelectGameByGamepadIndex(0);
    }

    private void OnGameMetadataUpdated(GameEntry game)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnGameMetadataUpdated(game));
            return;
        }

        if (_cardArtMap.TryGetValue(game.Id, out var slot))
            slot.titleBlock.Text = game.Title;
    }

    private void OnGameArtUpdated(GameEntry game)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnGameArtUpdated(game));
            return;
        }

        if (!string.IsNullOrWhiteSpace(game.CoverArtPath))
            EvictBitmapLruForPath(game.CoverArtPath);

        if (!_cardArtMap.TryGetValue(game.Id, out var slot))
            return;

        slot.titleBlock.Text = game.Title;
        if (!game.HasCoverArt) return;

        var bmp = LoadBitmapSafe(game.CoverArtPath!, 400);
        if (bmp == null) return;

        double aspect = bmp.PixelHeight > 0 ? (double)bmp.PixelWidth / bmp.PixelHeight : 0.72;
        var (boxW, boxH) = FitCoverAspect(aspect, slot.slotWidth, slot.slotHeight);
        slot.artBox.Width = boxW;
        slot.artBox.Height = boxH;

        slot.artGrid.Background = Brushes.Transparent;
        slot.artGrid.Children.Clear();
        var img = new Image
        {
            Source = bmp,
            Stretch = Stretch.Uniform
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        slot.artGrid.Children.Add(img);
        slot.artGrid.Children.Add(slot.innerGlow);
        slot.artGrid.Children.Add(slot.playOverlay);
    }

    private void BeginScanUi(string status)
    {
        _isScanning = true;
        ScanStatusDot.Fill = new SolidColorBrush(Color.FromRgb(59, 130, 246));
        ScanStatusText.Text = status;
        ScanDetailText.Text = "";
        ScanDetailText.Visibility = Visibility.Collapsed;
        ScanProgressBar.IsIndeterminate = true;
        ScanProgressBar.Value = 0;
        ScanProgressBar.Visibility = Visibility.Visible;
        CancelScanBtn.Visibility = Visibility.Visible;
    }

    private void UpdateScanUi(string status, string? detail, double? percent, bool indeterminate)
    {
        if (!_isScanning) return;
        ScanStatusText.Text = status;
        if (!string.IsNullOrWhiteSpace(detail))
        {
            ScanDetailText.Text = detail;
            ScanDetailText.Visibility = Visibility.Visible;
        }
        else
        {
            ScanDetailText.Visibility = Visibility.Collapsed;
        }
        ScanProgressBar.IsIndeterminate = indeterminate;
        if (percent.HasValue)
            ScanProgressBar.Value = Math.Clamp(percent.Value, 0, 100);
    }

    private void EndScanUi(string finalStatus)
    {
        _isScanning = false;
        ScanProgressBar.Visibility = Visibility.Collapsed;
        ScanProgressBar.IsIndeterminate = false;
        ScanDetailText.Visibility = Visibility.Collapsed;
        CancelScanBtn.Visibility = Visibility.Collapsed;
        ScanStatusDot.Fill = new SolidColorBrush(Color.FromRgb(76, 195, 138));
        ScanStatusText.Text = finalStatus;
    }

    public Task RunStartupScanAsync() => RunLibraryScanAsync(App.Library.Settings.ScanOnStartup);

    private async void ScanLibrary_Click(object sender, RoutedEventArgs e) => await RunLibraryScanAsync(true);

    private async void FetchMissingCovers_Click(object sender, RoutedEventArgs e)
    {
        if (_isScanning) return;
        int missingCount = App.Library.Games.Count(g => !g.HasCoverArt);
        if (missingCount == 0)
        {
            ScanStatusText.Text = "Tutte le copertine della libreria sono già presenti";
            return;
        }

        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        bool canceled = false;
        int found = 0;
        int total = missingCount;

        BeginScanUi($"Ricerca {missingCount} copertine mancanti...");
        try
        {
            var artProgress = new Progress<(int done, int total, int found)>(p =>
            {
                double pct = p.total > 0 ? (double)p.done * 100.0 / p.total : 0;
                UpdateScanUi($"Copertine mancanti: {p.done}/{p.total} ({p.found} trovate)", null, pct, p.total <= 0);
            });
            var res = await Task.Run(() => App.Library.FetchMissingBoxArtAsync(true, artProgress, ct), ct);
            found = res.found;
            total = res.total;
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        finally
        {
            if (ct.IsCancellationRequested) canceled = true;
            _scanCts?.Dispose();
            _scanCts = null;

            string msg = canceled
                ? $"Aggiornamento copertine interrotto ({found} trovate)"
                : $"Copertine aggiornate: {found}/{total} trovate";
            EndScanUi(msg);
            RefreshCurrentView();
        }
    }

    private void CancelScan_Click(object sender, RoutedEventArgs e)
    {
        _scanCts?.Cancel();
        ScanStatusText.Text = "Interruzione...";
    }

    public async Task RunLibraryScanAsync(bool includeFolderScan)
    {
        if (_isScanning) return;

        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        int added = 0;
        int removedMissing = 0;
        bool canceled = false;
        string? errorMsg = null;

        BeginScanUi(includeFolderScan ? "Scansione cartelle ROM..." : "Aggiornamento libreria...");
        try
        {
            // 1) Reconcile DB with disk: drop entries whose ROM files no longer exist
            UpdateScanUi("Verifica file della libreria...", null, null, true);
            var cleanup = await App.Library.CleanupLibraryAsync(includeOfflineVolumes: false, ct);
            removedMissing = cleanup.TotalRemoved;
            if (removedMissing > 0)
            {
                RebuildSidebar();
                RefreshCurrentView();
            }

            var mdGroup = await App.Library.DetectAndGroupMultiDiscAsync(ct);
            if (mdGroup.GroupsCreated > 0)
            {
                RebuildSidebar();
                RefreshCurrentView();
            }

            if (includeFolderScan)
            {
                var scanProgress = new Progress<ScanProgress>(p =>
                {
                    if (p.IsIndeterminate || p.Total <= 0)
                    {
                        UpdateScanUi(p.Phase, p.CurrentItem, null, true);
                    }
                    else
                    {
                        double pct = (double)p.Done * 100.0 / p.Total;
                        string addedPart = p.Added > 0 ? $" • +{p.Added}" : "";
                        UpdateScanUi($"{p.Phase}: {p.Done}/{p.Total}{addedPart}", p.CurrentItem, pct, false);
                    }
                });

                added = await Task.Run(() => App.Library.ScanFoldersAsync(scanProgress, ct), ct);
                if (added > 0)
                {
                    RebuildSidebar();
                    RefreshCurrentView();
                }
            }

            if (!ct.IsCancellationRequested)
            {
                var titleProgress = new Progress<(int done, int total)>(p =>
                {
                    double pct = p.total > 0 ? (double)p.done * 100.0 / p.total : 0;
                    UpdateScanUi($"Aggiornamento titoli: {p.done}/{p.total}", null, pct, p.total <= 0);
                });
                int updatedTitles = await Task.Run(() => App.Library.ResolveMissingTitlesAsync(titleProgress, ct), ct);
                if (updatedTitles > 0)
                    RefreshCurrentView();
            }

            if (!ct.IsCancellationRequested && App.Library.Settings.AutoFetchBoxArt)
            {
                var artProgress = new Progress<(int done, int total, int found)>(p =>
                {
                    double pct = p.total > 0 ? (double)p.done * 100.0 / p.total : 0;
                    UpdateScanUi($"Copertine: {p.done}/{p.total} ({p.found} trovate)", null, pct, p.total <= 0);
                });
                await Task.Run(() => App.Library.FetchMissingBoxArtAsync(false, artProgress, ct), ct);
            }
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        catch (Exception ex)
        {
            errorMsg = ex.Message;
        }
        finally
        {
            if (ct.IsCancellationRequested) canceled = true;
            _scanCts?.Dispose();
            _scanCts = null;

            string removedPart = removedMissing > 0 ? $" • rimossi {removedMissing} non più presenti" : "";
            string finalStatus;
            if (errorMsg != null)
                finalStatus = $"Errore scansione: {errorMsg}";
            else if (canceled)
                finalStatus = "Scansione interrotta";
            else if (added > 0)
                finalStatus = $"Trovati {added} nuovi giochi • {App.Library.Games.Count} totali{removedPart}";
            else if (App.Library.Games.Count > 0)
                finalStatus = $"Libreria pronta • {App.Library.Games.Count} giochi{removedPart}";
            else
                finalStatus = "Libreria pronta" + removedPart;

            EndScanUi(finalStatus);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _scanCts?.Cancel();
        GameCanvas.StopGame();
        App.Library.Save();
        base.OnClosed(e);
    }

    private void RebuildSidebar()
    {
        ConsolesSidebarPanel.Children.Clear();
        ComputersSidebarPanel.Children.Clear();

        foreach (var sys in ConsoleSystem.AllSystems.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (!App.Library.Settings.EnabledSystems.Contains(sys.Id))
                continue;

            int count = App.Library.Games.Count(g => g.SystemId == sys.Id);
            if (App.Library.Settings.ShowOnlyPopulatedSystems &&
                count == 0 &&
                _currentNavMode != $"system:{sys.Id}")
                continue;

            var rb = new RadioButton
            {
                GroupName = "SidebarNav",
                Style = (Style)FindResource("SidebarItemStyle"),
                Tag = $"system:{sys.Id}",
                IsChecked = _currentNavMode == $"system:{sys.Id}"
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            UIElement iconEl;
            var iconBmp = sys.LoadIconBitmap();
            if (iconBmp != null)
            {
                var img = new Image
                {
                    Source = iconBmp,
                    Width = 18,
                    Height = 18,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                iconEl = img;
            }
            else
            {
                var badge = new Border
                {
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(sys.AccentColor)),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(4, 1, 4, 1),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center
                };
                badge.Child = new TextBlock
                {
                    Text = sys.IconGlyph,
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White
                };
                iconEl = badge;
            }

            var nameText = new TextBlock
            {
                Text = sys.Name,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var infoBtn = new Button
            {
                Width = 19,
                Height = 19,
                Margin = new Thickness(4, 0, 0, 0),
                Style = (Style)FindResource("GhostIconButtonStyle"),
                Content = CreateSidebarConsoleInfoIcon(),
                ToolTip = $"Caratteristiche e storia di {sys.Name}",
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = rb.IsChecked == true ? Visibility.Visible : Visibility.Collapsed,
                Opacity = rb.IsChecked == true ? 0.80 : 1.0
            };
            infoBtn.Click += (_, args) =>
            {
                args.Handled = true;
                OpenConsoleInfoWindow(sys);
            };
            infoBtn.MouseEnter += (_, _) =>
            {
                infoBtn.Opacity = 1.0;
                infoBtn.Foreground = Brushes.White;
            };
            infoBtn.MouseLeave += (_, _) =>
            {
                infoBtn.ClearValue(Button.ForegroundProperty);
                if (!rb.IsMouseOver && rb.IsChecked == true)
                    infoBtn.Opacity = 0.80;
            };

            void UpdateInfoBtnState()
            {
                if (rb.IsMouseOver)
                {
                    infoBtn.Visibility = Visibility.Visible;
                    infoBtn.Opacity = 1.0;
                }
                else if (rb.IsChecked == true)
                {
                    infoBtn.Visibility = Visibility.Visible;
                    infoBtn.Opacity = 0.80;
                }
                else
                {
                    infoBtn.Visibility = Visibility.Collapsed;
                }
            }

            rb.MouseEnter += (_, _) => UpdateInfoBtnState();
            rb.MouseLeave += (_, _) => UpdateInfoBtnState();
            rb.Checked += (_, _) => UpdateInfoBtnState();
            rb.Unchecked += (_, _) => UpdateInfoBtnState();

            var sysContextMenu = new ContextMenu();
            var sysInfoItem = new MenuItem { Header = $"ℹ  Caratteristiche e storia di {sys.Name}..." };
            sysInfoItem.Click += (_, _) => OpenConsoleInfoWindow(sys);
            sysContextMenu.Items.Add(sysInfoItem);
            rb.ContextMenu = sysContextMenu;

            var countText = new TextBlock
            {
                Text = count > 0 ? count.ToString() : "",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(135, 142, 156)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 2, 0)
            };

            Grid.SetColumn(iconEl, 0);
            Grid.SetColumn(nameText, 1);
            Grid.SetColumn(infoBtn, 2);
            Grid.SetColumn(countText, 3);
            row.Children.Add(iconEl);
            row.Children.Add(nameText);
            row.Children.Add(infoBtn);
            row.Children.Add(countText);

            rb.Content = row;
            rb.Checked += NavLibraryItem_Checked;
            if (sys.IsHomeComputer)
                ComputersSidebarPanel.Children.Add(rb);
            else
                ConsolesSidebarPanel.Children.Add(rb);
        }

        bool hasComputers = ComputersSidebarPanel.Children.Count > 0;
        SidebarDeviceTabBorder.Visibility = hasComputers ? Visibility.Visible : Visibility.Collapsed;
        if (!hasComputers && TabConsolesBtn.IsChecked != true)
            TabConsolesBtn.IsChecked = true;

        _variantLookup = GameVariantService.BuildLookup(App.Library.Games, App.Library.Settings.CoverRegionPriority);
        RebuildSmartCollectionsSidebar();

        CollectionsSidebarPanel.Children.Clear();
        foreach (var col in App.Library.Collections)
        {
            var rb = new RadioButton
            {
                GroupName = "SidebarNav",
                Style = (Style)FindResource("SidebarItemStyle"),
                Tag = $"collection:{col.Id}",
                IsChecked = _currentNavMode == $"collection:{col.Id}"
            };

            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = "★", Foreground = new SolidColorBrush(Color.FromRgb(245, 197, 66)), Width = 22 });
            sp.Children.Add(new TextBlock { Text = col.Name });
            rb.Content = sp;
            rb.Checked += NavLibraryItem_Checked;

            var cm = new ContextMenu();
            var ren = new MenuItem { Header = "Rinomina collezione..." };
            ren.Click += (_, _) => PromptRenameCollection(col);
            cm.Items.Add(ren);
            var del = new MenuItem { Header = "Elimina collezione" };
            del.Click += (_, _) =>
            {
                App.Library.RemoveCollection(col);
                if (_currentNavMode == $"collection:{col.Id}")
                {
                    _currentNavMode = "all";
                    NavAllGames.IsChecked = true;
                }
                RebuildSidebar();
                RefreshCurrentView();
            };
            cm.Items.Add(del);
            rb.ContextMenu = cm;

            CollectionsSidebarPanel.Children.Add(rb);
        }
    }

    private void SidebarDeviceTab_Changed(object sender, RoutedEventArgs e)
    {
        if (ConsolesSidebarPanel == null || ComputersSidebarPanel == null) return;
        bool showComputers = TabComputersBtn.IsChecked == true;
        ConsolesSidebarPanel.Visibility = showComputers ? Visibility.Collapsed : Visibility.Visible;
        ComputersSidebarPanel.Visibility = showComputers ? Visibility.Visible : Visibility.Collapsed;
        SystemsScrollViewer?.ScrollToTop();
    }

    private void NavLibraryItem_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            _currentNavMode = tag;
            if (tag.StartsWith("system:", StringComparison.Ordinal))
            {
                var sys = ConsoleSystem.GetById(tag.Substring("system:".Length));
                if (sys != null)
                {
                    if (sys.IsHomeComputer && TabComputersBtn != null && TabComputersBtn.IsChecked != true)
                        TabComputersBtn.IsChecked = true;
                    else if (!sys.IsHomeComputer && TabConsolesBtn != null && TabConsolesBtn.IsChecked != true)
                        TabConsolesBtn.IsChecked = true;
                }
            }
            if (tag is "savestates" or "screenshots")
                App.Library.ReloadExternalChanges();
            RefreshCurrentView();
        }
    }

    private void RefreshCurrentView()
    {
        if (GamesGridScroll == null) return;

        GamesGridScroll.Visibility = Visibility.Collapsed;
        GamesListView.Visibility = Visibility.Collapsed;
        SaveStatesScroll.Visibility = Visibility.Collapsed;
        ScreenshotsScroll.Visibility = Visibility.Collapsed;
        EmptyStatePanel.Visibility = Visibility.Collapsed;
        HeaderConsoleInfoBtn.Visibility = Visibility.Collapsed;
        BootEmptyBtn.Visibility = Visibility.Collapsed;
        HardwareConfigBtn.Visibility = Visibility.Collapsed;
        EmptyBootBtn.Visibility = Visibility.Collapsed;

        string query = SearchBox?.Text?.Trim() ?? "";

        if (_currentNavMode == "savestates")
        {
            CloseGameInfoPanel();
            HeaderTitleText.Text = "Stati Salvati";
            var items = App.Library.SaveStates
                .Where(s => string.IsNullOrEmpty(query) ||
                            s.GameTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            s.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            HeaderCountText.Text = $"{items.Count} salvataggi";

            if (items.Count == 0)
            {
                ShowEmptyState("Nessuno stato salvato", "Premi F5 o usa il pulsante Salva nell'HUD durante una partita.");
            }
            else
            {
                SaveStatesScroll.Visibility = Visibility.Visible;
                RenderSaveStates(items);
            }
            return;
        }

        if (_currentNavMode == "screenshots")
        {
            CloseGameInfoPanel();
            HeaderTitleText.Text = "Screenshot";
            var items = App.Library.Screenshots
                .Where(s => string.IsNullOrEmpty(query) ||
                            s.GameTitle.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            HeaderCountText.Text = $"{items.Count} immagini";

            if (items.Count == 0)
            {
                ShowEmptyState("Nessuno screenshot", "Premi F12 o usa l'icona fotocamera nell'HUD durante il gioco.");
            }
            else
            {
                ScreenshotsScroll.Visibility = Visibility.Visible;
                RenderScreenshots(items);
            }
            return;
        }

        // Games view (All, specific console, or collection)
        IEnumerable<GameEntry> games = App.Library.Games;

        if (_currentNavMode == "favorites")
        {
            HeaderConsoleInfoBtn.Visibility = Visibility.Collapsed;
            HeaderTitleText.Text = "Preferiti";
            games = games.Where(g => g.IsFavorite);
        }
        else if (_currentNavMode == "recent")
        {
            HeaderConsoleInfoBtn.Visibility = Visibility.Collapsed;
            HeaderTitleText.Text = "Giocati di recente";
            games = games.Where(g => g.LastPlayed.HasValue);
        }
        else if (_currentNavMode.StartsWith("system:"))
        {
            string sysId = _currentNavMode.Substring("system:".Length);
            var sys = ConsoleSystem.GetById(sysId);
            HeaderTitleText.Text = sys?.Name ?? sysId;
            if (sys != null)
            {
                HeaderConsoleInfoBtn.Tag = sys.Id;
                HeaderConsoleInfoBtn.ToolTip = $"Caratteristiche e storia di {sys.Name}";
                HeaderConsoleInfoBtn.Visibility = Visibility.Visible;
                var bootVis = sys.IsHomeComputer ? Visibility.Visible : Visibility.Collapsed;
                BootEmptyBtn.Tag = sys.Id;
                BootEmptyBtn.Visibility = bootVis;
                EmptyBootBtn.Tag = sys.Id;
                EmptyBootBtn.Visibility = bootVis;
                bool supportsHw = AppSettings.SupportsHardwareConfig(sys.Id);
                HardwareConfigBtn.Tag = sys.Id;
                HardwareConfigBtn.Visibility = supportsHw ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                HeaderConsoleInfoBtn.Visibility = Visibility.Collapsed;
            }
            games = games.Where(g => g.SystemId == sysId);
        }
        else if (_currentNavMode.StartsWith("smart:", StringComparison.Ordinal))
        {
            HeaderConsoleInfoBtn.Visibility = Visibility.Collapsed;
            string smartId = _currentNavMode.Substring("smart:".Length);
            HeaderTitleText.Text = GetSmartCollectionTitle(smartId);
            games = FilterBySmartCollection(games, smartId);
        }
        else if (_currentNavMode.StartsWith("collection:"))
        {
            HeaderConsoleInfoBtn.Visibility = Visibility.Collapsed;
            string colId = _currentNavMode.Substring("collection:".Length);
            var col = App.Library.Collections.FirstOrDefault(c => c.Id == colId);
            HeaderTitleText.Text = col?.Name ?? "Collezione";
            games = games.Where(g => g.CollectionIds.Contains(colId));
        }
        else
        {
            HeaderConsoleInfoBtn.Visibility = Visibility.Collapsed;
            HeaderTitleText.Text = "Tutti i Giochi";
        }

        if (!string.IsNullOrEmpty(query))
        {
            games = games.Where(g =>
                g.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                g.SystemName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        _variantLookup = GameVariantService.BuildLookup(App.Library.Games, App.Library.Settings.CoverRegionPriority);

        bool groupVariants = App.Library.Settings.GroupGameVariants && _currentNavMode != "recent";
        IEnumerable<GameEntry> displayedSource = games;
        int totalRawCount = 0;
        if (groupVariants)
        {
            var rawList = games.ToList();
            totalRawCount = rawList.Count;
            displayedSource = GameVariantService.GroupGames(rawList, App.Library.Settings.CoverRegionPriority)
                .Select(grp => grp.Primary);
        }

        bool recentDefault = _currentNavMode == "recent" && _listSortColumn == "title" && !_listSortDescending;
        List<GameEntry> list = recentDefault
            ? displayedSource.OrderByDescending(g => g.LastPlayed).ToList()
            : SortGames(displayedSource, _listSortColumn, _listSortDescending);

        _currentDisplayedGames = list;
        if (groupVariants && totalRawCount > list.Count)
            HeaderCountText.Text = $"{list.Count} giochi ({totalRawCount} ROM)";
        else
            HeaderCountText.Text = list.Count == 1 ? "1 gioco" : $"{list.Count} giochi";
        UpdateListSortHeaders();

        if (list.Count == 0)
        {
            CloseGameInfoPanel();
            if (_currentNavMode == "favorites")
                ShowEmptyState("Nessun gioco nei Preferiti", "Clicca con il tasto destro su un gioco o usa il pulsante ☆ nella scheda dettagli per aggiungerlo ai Preferiti.");
            else if (_currentNavMode == "recent")
                ShowEmptyState("Nessun gioco avviato di recente", "Avvia un gioco dalla libreria per vederlo qui.");
            else if (_currentNavMode.StartsWith("smart:", StringComparison.Ordinal))
                ShowEmptyState("Nessun gioco corrisponde al filtro", "Questa collezione intelligente si aggiorna automaticamente in base alla libreria e ai metadati scaricati.");
            else
                ShowEmptyState("Trascina qui le tue ROM",
                    "Supporta 32 console (cartucce, CD/DVD, Arcade/MAME) e archivi .zip / .7z.\nOpenEmuWin scarica automaticamente copertine e core.");
            return;
        }

        if (ListViewBtn.IsChecked == true)
        {
            GamesListView.Visibility = Visibility.Visible;
            var rows = list.Select(BuildGameListRow).ToList();
            rows = SortGameListRows(rows, _listSortColumn, _listSortDescending, recentDefault);
            GamesListView.ItemsSource = rows;
        }
        else
        {
            GamesGridScroll.Visibility = Visibility.Visible;
            RenderGameCards(list);
        }
    }

    private void ShowEmptyState(string title, string subtitle)
    {
        EmptyTitleText.Text = title;
        EmptySubText.Text = subtitle;
        EmptyStatePanel.Visibility = Visibility.Visible;
    }

    private List<GameEntry> SortGames(IEnumerable<GameEntry> games, string column, bool desc) => (column, desc) switch
    {
        ("system", false) => games.OrderBy(g => g.SystemName, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Title).ToList(),
        ("system", true) => games.OrderByDescending(g => g.SystemName, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Title).ToList(),
        ("year", false) => games.OrderBy(g => { int y = ParseYear(GetCachedMetaSummary(g).Year); return y == 0 ? 9999 : y; }).ThenBy(g => g.Title).ToList(),
        ("year", true) => games.OrderByDescending(g => ParseYear(GetCachedMetaSummary(g).Year)).ThenBy(g => g.Title).ToList(),
        ("lastplayed", false) => games.OrderBy(g => g.LastPlayed ?? DateTime.MinValue).ThenBy(g => g.Title).ToList(),
        ("lastplayed", true) => games.OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue).ThenBy(g => g.Title).ToList(),
        ("playcount", false) => games.OrderBy(g => g.PlayCount).ThenBy(g => g.Title).ToList(),
        ("playcount", true) => games.OrderByDescending(g => g.PlayCount).ThenBy(g => g.Title).ToList(),
        ("playtime", false) => games.OrderBy(g => g.TotalPlaySeconds).ThenBy(g => g.Title).ToList(),
        ("playtime", true) => games.OrderByDescending(g => g.TotalPlaySeconds).ThenBy(g => g.Title).ToList(),
        ("title", true) => games.OrderByDescending(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
        _ => games.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList()
    };

    private static List<GameListRow> SortGameListRows(List<GameListRow> rows, string column, bool desc, bool recentDefault)
    {
        if (recentDefault) return rows;
        return (column, desc) switch
        {
            ("cover", false) => rows.OrderByDescending(r => r.Game.HasCoverArt).ThenBy(r => r.TitleDisplay).ToList(),
            ("cover", true) => rows.OrderBy(r => r.Game.HasCoverArt).ThenBy(r => r.TitleDisplay).ToList(),
            ("variants", false) => rows.OrderBy(r => r.VariantCount).ThenBy(r => r.TitleDisplay).ToList(),
            ("variants", true) => rows.OrderByDescending(r => r.VariantCount).ThenBy(r => r.TitleDisplay).ToList(),
            ("year", false) => rows.OrderBy(r => r.YearSort == 0 ? 9999 : r.YearSort).ThenBy(r => r.TitleDisplay).ToList(),
            ("year", true) => rows.OrderByDescending(r => r.YearSort).ThenBy(r => r.TitleDisplay).ToList(),
            ("developer", false) => rows.OrderBy(r => string.IsNullOrEmpty(r.DeveloperDisplay) ? "zzz" : r.DeveloperDisplay, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.TitleDisplay).ToList(),
            ("developer", true) => rows.OrderByDescending(r => r.DeveloperDisplay, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.TitleDisplay).ToList(),
            ("core", false) => rows.OrderBy(r => r.CoreDisplay, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.TitleDisplay).ToList(),
            ("core", true) => rows.OrderByDescending(r => r.CoreDisplay, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.TitleDisplay).ToList(),
            ("bios", false) => rows.OrderBy(r => r.BiosStatus, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.TitleDisplay).ToList(),
            ("bios", true) => rows.OrderByDescending(r => r.BiosStatus, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.TitleDisplay).ToList(),
            _ => rows
        };
    }

    private GameListRow BuildGameListRow(GameEntry g)
    {
        var meta = GetCachedMetaSummary(g);
        var sys = ConsoleSystem.GetById(g.SystemId);
        string coreName = "—";
        if (sys != null)
        {
            if (App.Library.Settings.GameCoreOverrides.TryGetValue(g.Id, out var ov) && !string.IsNullOrWhiteSpace(ov))
                coreName = sys.AvailableCores.FirstOrDefault(c => string.Equals(c.Id, ov, StringComparison.OrdinalIgnoreCase))?.Name ?? ov;
            else
                coreName = sys.GetEffectiveCore(App.Library.Settings).Name;
        }

        string biosStatus = "—";
        if (sys?.RequiredBios is { Length: > 0 } reqBios)
        {
            bool allPresent = reqBios.All(b => App.Library.BiosFileExists(sys.Id, b));
            biosStatus = allPresent ? "OK" : "Manca";
        }

        int varCount = _variantLookup.TryGetValue(g.Id, out var grp) ? grp.Variants.Count : 1;
        string title = (g.IsCompleted ? "✓ " : "") + g.Title;
        int yearNum = ParseYear(meta.Year);

        return new GameListRow
        {
            Game = g,
            CoverStatus = g.HasCoverArt ? "✓" : "—",
            TitleDisplay = title,
            VariantCount = varCount,
            VariantCountDisplay = varCount > 1 ? $"{varCount}" : "",
            SystemName = g.SystemName,
            YearDisplay = yearNum > 0 ? yearNum.ToString() : "",
            YearSort = yearNum,
            DeveloperDisplay = meta.Developer ?? "",
            CoreDisplay = coreName,
            BiosStatus = biosStatus,
            LastPlayedDisplay = g.LastPlayedDisplay,
            PlayCount = g.PlayCount,
            PlayTimeDisplay = g.PlayTimeDisplay
        };
    }

    private (string? Year, string? Developer, string? Players) GetCachedMetaSummary(GameEntry game)
    {
        string? year = null, dev = null, players = null;

        string path = Path.Combine(App.Library.BaseDataDir, "Cache", "GameInfo", $"{game.Id}.json");
        if (File.Exists(path))
        {
            DateTime mtime = File.GetLastWriteTimeUtc(path);
            if (_metaCache.TryGetValue(game.Id, out var hit) && hit.LastWriteUtc == mtime)
            {
                year = hit.Year;
                dev = hit.Developer;
                players = hit.Players;
            }
            else
            {
                try
                {
                    // Read Year / Developer / Players directly regardless of GameInfo CacheVersion
                    // so older v1 cached entries remain immediately useful for Smart Collections and List View.
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("Year", out var yEl) && yEl.ValueKind == System.Text.Json.JsonValueKind.String)
                        year = yEl.GetString();
                    if (root.TryGetProperty("Developer", out var dEl) && dEl.ValueKind == System.Text.Json.JsonValueKind.String)
                        dev = dEl.GetString();
                    if (root.TryGetProperty("Players", out var pEl) && pEl.ValueKind == System.Text.Json.JsonValueKind.String)
                        players = pEl.GetString();
                }
                catch { }
                _metaCache[game.Id] = (year, dev, players, mtime);
            }
        }

        // Offline fallback to local OpenVGDB SQLite database for un-opened games
        if (string.IsNullOrWhiteSpace(year) || string.IsNullOrWhiteSpace(dev) || string.IsNullOrWhiteSpace(players))
        {
            EnsureOpenVgdbMetaCache();
            if (_openVgdbMetaCache != null && _openVgdbMetaCache.TryGetValue(game.Id, out var vgdb))
            {
                if (string.IsNullOrWhiteSpace(year)) year = vgdb.Year;
                if (string.IsNullOrWhiteSpace(dev)) dev = vgdb.Developer;
                if (string.IsNullOrWhiteSpace(players)) players = vgdb.PlayersHint;
            }
        }

        return (year, dev, players);
    }

    private void EnsureOpenVgdbMetaCache()
    {
        if (_openVgdbMetaCache != null) return;
        _openVgdbMetaCache = App.Library.BoxArt.OpenVgdb.LookupBulkLightMetadata(App.Library.Games);
    }

    private static int ParseYear(string? yearStr)
    {
        if (string.IsNullOrWhiteSpace(yearStr)) return 0;
        var m = System.Text.RegularExpressions.Regex.Match(yearStr, @"\b(19[6-9]\d|20[0-2]\d)\b");
        return m.Success && int.TryParse(m.Groups[1].Value, out int y) ? y : 0;
    }

    private static bool IsMultiplayerString(string? players)
    {
        if (string.IsNullOrWhiteSpace(players)) return false;
        string lower = players.ToLowerInvariant();
        if (lower.Contains("co-op") || lower.Contains("coop") || lower.Contains("multi") || lower.Contains("versus"))
            return true;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(lower, @"\d+"))
        {
            if (int.TryParse(m.Value, out int n) && n >= 2)
                return true;
        }
        return false;
    }

    private static readonly (string Id, string Icon, string Label)[] SmartCollectionDefs =
    {
        ("unplayed", "○", "Mai giocati"),
        ("nocover", "🖼", "Senza copertina"),
        ("multiplayer", "👥", "Multiplayer"),
        ("70s", "🕹", "Anni '70"),
        ("80s", "📼", "Anni '80"),
        ("90s", "💿", "Anni '90"),
        ("2000s", "✨", "Anni 2000+"),
        ("completed", "✓", "Completati"),
        ("variants", "⧉", "Con varianti"),
    };

    private static string GetSmartCollectionTitle(string id) =>
        SmartCollectionDefs.FirstOrDefault(d => d.Id == id).Label ?? "Collezione";

    private IEnumerable<GameEntry> FilterBySmartCollection(IEnumerable<GameEntry> games, string smartId) => smartId switch
    {
        "unplayed" => games.Where(g => g.PlayCount == 0),
        "nocover" => games.Where(g => !g.HasCoverArt),
        "multiplayer" => games.Where(g => IsMultiplayerString(GetCachedMetaSummary(g).Players)),
        "70s" => games.Where(g => { int y = ParseYear(GetCachedMetaSummary(g).Year); return y >= 1970 && y <= 1979; }),
        "80s" => games.Where(g => { int y = ParseYear(GetCachedMetaSummary(g).Year); return y >= 1980 && y <= 1989; }),
        "90s" => games.Where(g => { int y = ParseYear(GetCachedMetaSummary(g).Year); return y >= 1990 && y <= 1999; }),
        "2000s" => games.Where(g => ParseYear(GetCachedMetaSummary(g).Year) >= 2000),
        "completed" => games.Where(g => g.IsCompleted),
        "variants" => games.Where(g => _variantLookup.TryGetValue(g.Id, out var grp) && grp.HasVariants),
        _ => games
    };

    private void RebuildSmartCollectionsSidebar()
    {
        if (SmartCollectionsSidebarPanel == null) return;
        SmartCollectionsSidebarPanel.Children.Clear();

        foreach (var (id, icon, label) in SmartCollectionDefs)
        {
            string tag = $"smart:{id}";
            int count = FilterBySmartCollection(App.Library.Games, id).Count();
            if (count == 0 && _currentNavMode != tag && id is not ("unplayed" or "nocover"))
                continue;

            var rb = new RadioButton
            {
                GroupName = "SidebarNav",
                Style = (Style)FindResource("SidebarItemStyle"),
                Tag = tag,
                IsChecked = _currentNavMode == tag
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icoTb = new TextBlock { Text = icon, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            if (id == "completed") icoTb.Foreground = new SolidColorBrush(Color.FromRgb(76, 195, 138));
            var lblTb = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var cntTb = new TextBlock
            {
                Text = count > 0 ? count.ToString() : "",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(135, 142, 156)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 2, 0)
            };

            Grid.SetColumn(icoTb, 0);
            Grid.SetColumn(lblTb, 1);
            Grid.SetColumn(cntTb, 2);
            row.Children.Add(icoTb);
            row.Children.Add(lblTb);
            row.Children.Add(cntTb);

            rb.Content = row;
            rb.Checked += NavLibraryItem_Checked;
            SmartCollectionsSidebarPanel.Children.Add(rb);
        }
    }

    private void GamesListHeader_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader header || header.Role == GridViewColumnHeaderRole.Padding || header.Column == null)
            return;

        string? clicked = ReferenceEquals(header.Column, ColCover) ? "cover"
            : ReferenceEquals(header.Column, ColTitle) ? "title"
            : ReferenceEquals(header.Column, ColVariants) ? "variants"
            : ReferenceEquals(header.Column, ColSystem) ? "system"
            : ReferenceEquals(header.Column, ColYear) ? "year"
            : ReferenceEquals(header.Column, ColDeveloper) ? "developer"
            : ReferenceEquals(header.Column, ColCore) ? "core"
            : ReferenceEquals(header.Column, ColBios) ? "bios"
            : ReferenceEquals(header.Column, ColLastPlayed) ? "lastplayed"
            : ReferenceEquals(header.Column, ColPlayCount) ? "playcount"
            : ReferenceEquals(header.Column, ColPlayTime) ? "playtime"
            : null;
        if (clicked == null) return;

        if (_listSortColumn == clicked)
            _listSortDescending = !_listSortDescending;
        else
        {
            _listSortColumn = clicked;
            _listSortDescending = clicked is "lastplayed" or "playcount" or "playtime" or "variants";
        }

        RefreshCurrentView();
    }

    private void UpdateListSortHeaders()
    {
        if (ColTitle == null) return;
        string arrow = _listSortDescending ? " ▼" : " ▲";
        ColCover.Header = "Cop." + (_listSortColumn == "cover" ? arrow : "");
        ColTitle.Header = "Titolo" + (_listSortColumn == "title" ? arrow : "");
        ColVariants.Header = "Ver." + (_listSortColumn == "variants" ? arrow : "");
        ColSystem.Header = "Sistema" + (_listSortColumn == "system" ? arrow : "");
        ColYear.Header = "Anno" + (_listSortColumn == "year" ? arrow : "");
        ColDeveloper.Header = "Sviluppatore" + (_listSortColumn == "developer" ? arrow : "");
        ColCore.Header = "Core" + (_listSortColumn == "core" ? arrow : "");
        ColBios.Header = "BIOS" + (_listSortColumn == "bios" ? arrow : "");
        ColLastPlayed.Header = "Ultimo avvio" + (_listSortColumn == "lastplayed" ? arrow : "");
        ColPlayCount.Header = "Partite" + (_listSortColumn == "playcount" ? arrow : "");
        ColPlayTime.Header = "Tempo" + (_listSortColumn == "playtime" ? arrow : "");
    }

    internal static (double slotWidth, double slotHeight) ComputeCoverSlotSize(double zoom, string navMode)
    {
        if (navMode.StartsWith("system:", StringComparison.Ordinal))
        {
            var sys = ConsoleSystem.GetById(navMode["system:".Length..]);
            if (sys != null)
            {
                if (sys.BoxAspectRatio > 1.15)
                    return (zoom * 1.32, zoom * 0.98);
                if (sys.BoxAspectRatio >= 0.90)
                    return (zoom * 1.05, zoom * 1.05);
                return (zoom * 0.96, zoom * 1.28);
            }
        }
        return (zoom * 1.16, zoom * 1.18);
    }

    internal static (double width, double height) FitCoverAspect(double aspect, double slotWidth, double slotHeight)
    {
        double clamped = Math.Clamp(aspect, 0.48, 2.15);
        if (clamped >= slotWidth / slotHeight)
            return (slotWidth, Math.Max(48, slotWidth / clamped));
        return (Math.Max(48, slotHeight * clamped), slotHeight);
    }

    private static int GetMultiDiscCount(string? romPath)
    {
        if (string.IsNullOrEmpty(romPath) ||
            !string.Equals(Path.GetExtension(romPath), ".m3u", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(romPath))
            return 0;
        try
        {
            return File.ReadLines(romPath)
                .Count(l => { var t = l.Trim(); return !string.IsNullOrEmpty(t) && !t.StartsWith('#'); });
        }
        catch { return 0; }
    }

    private static readonly Dictionary<string, BitmapImage?> _mediaPlaceholderCache = new(StringComparer.OrdinalIgnoreCase);

    private static string? GetMediaPlaceholderKey(GameEntry game)
    {
        if (game.HasCoverArt) return null;
        var sys = ConsoleSystem.GetById(game.SystemId);
        if (sys?.IsHomeComputer != true) return null;

        string ext = Path.GetExtension(game.RomPath ?? "").ToLowerInvariant();
        if (ext == ".m3u" && File.Exists(game.RomPath))
        {
            try
            {
                var firstLine = File.ReadLines(game.RomPath)
                    .Select(l => l.Trim())
                    .FirstOrDefault(l => !string.IsNullOrEmpty(l) && !l.StartsWith('#'));
                if (!string.IsNullOrEmpty(firstLine))
                    ext = Path.GetExtension(firstLine).ToLowerInvariant();
            }
            catch { }
        }

        return sys.Id switch
        {
            "amiga" => "floppy35_amiga",
            "atarist" => "floppy35_pc",
            "msx" => ext is ".cas" ? "cassette_c64" : "floppy35_pc",
            "zxspectrum" => ext is ".tzx" or ".tap" ? "cassette_c64" : "floppy35_pc",
            "amstradcpc" => ext is ".cdt" ? "cassette_c64" : "floppy35_pc",
            "c64" => ext is ".tap" or ".t64" ? "cassette_c64" : "floppy525_c64",
            "vic20" => ext is ".tap" or ".t64" ? "cassette_c64" : "floppy525_c64",
            "plus4" => ext is ".tap" or ".t64" ? "cassette_c64" : "floppy525_c64",
            "apple2" => "floppy525_c64",
            "apple2gs" => "floppy35_pc",
            "atari800" => ext is ".cas" ? "cassette_c64" : "floppy525_c64",
            "x68000" => "floppy525_c64",
            "dos" => ext is ".iso" or ".cue" or ".chd" ? "cdrom_dos" : "floppy35_pc",
            "scummvm" => "floppy35_pc",
            _ => "floppy35_pc"
        };
    }

    private static BitmapImage? LoadMediaPlaceholderBitmap(string key)
    {
        if (_mediaPlaceholderCache.TryGetValue(key, out var cached))
            return cached;
        try
        {
            var uri = new Uri($"pack://application:,,,/OpenEmuWin;component/Assets/MediaPlaceholders/{key}.png", UriKind.Absolute);
            var streamInfo = Application.GetResourceStream(uri);
            if (streamInfo == null)
            {
                _mediaPlaceholderCache[key] = null;
                return null;
            }
            using var s = streamInfo.Stream;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = s;
            bmp.EndInit();
            bmp.Freeze();
            _mediaPlaceholderCache[key] = bmp;
            return bmp;
        }
        catch
        {
            _mediaPlaceholderCache[key] = null;
            return null;
        }
    }

    private static UIElement CreateMediaLabelOverlay(string key, string title)
    {
        var g = new Grid { IsHitTestVisible = false };
        double r0, r1, r2, c0, c1, c2;
        bool rotate90 = false;
        double fontSize = 11;

        switch (key)
        {
            case "floppy525_c64":
                r0 = 10; r1 = 18; r2 = 72;
                c0 = 13; c1 = 72; c2 = 15;
                fontSize = 10.5;
                break;
            case "cassette_c64":
                r0 = 12; r1 = 76; r2 = 12;
                c0 = 62; c1 = 23; c2 = 15;
                rotate90 = true;
                fontSize = 10;
                break;
            case "cdrom_dos":
                r0 = 36; r1 = 36; r2 = 28;
                c0 = 17; c1 = 73; c2 = 10;
                fontSize = 11.5;
                break;
            default: // floppy35_amiga, floppy35_pc
                r0 = 49; r1 = 44; r2 = 7;
                c0 = 17; c1 = 66; c2 = 17;
                fontSize = 11;
                break;
        }

        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(r0, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(r1, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(r2, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c0, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c2, GridUnitType.Star) });

        var tb = new TextBlock
        {
            Text = title,
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(26, 33, 48)),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(4, 2, 4, 2)
        };
        if (rotate90)
            tb.LayoutTransform = new RotateTransform(90);

        Grid.SetRow(tb, 1);
        Grid.SetColumn(tb, 1);
        g.Children.Add(tb);
        return g;
    }

    private void RenderGameCards(List<GameEntry> games)
    {
        GamesWrapPanel.Children.Clear();
        _cardArtMap.Clear();
        bool shelfMode = IsShelfViewMode;
        const double titleBandH = 42.0;
        const double shelfTitleBandH = 54.0; // 8px recessed front ledge + 36px front plank + 10px breathing room

        var (slotWidth, slotHeight) = ComputeCoverSlotSize(ZoomSlider.Value, _currentNavMode);
        _gridSlotWidth = slotWidth;
        _gridSlotHeight = slotHeight;
        _gridCardHeight = slotHeight + (shelfMode ? shelfTitleBandH : titleBandH);
        GamesWrapPanel.ItemWidth = slotWidth;
        GamesWrapPanel.IsShelfMode = shelfMode;
        GamesWrapPanel.ShelfSlotHeight = slotHeight;
        GamesWrapPanel.ShelfTheme = App.Library?.Settings.ShelfTheme ?? "walnut";

        if (shelfMode)
        {
            GamesGridScroll.Padding = new Thickness(0);
            GamesGridScroll.Background = IsHighTechShelf ? GetMetalBackBrush() : GetWalnutBackBrush();
            GamesWrapPanel.ContentPadding = new Thickness(32, 26, 32, 34);
            GamesWrapPanel.VerticalGap = 38.0;
        }
        else
        {
            GamesGridScroll.Padding = new Thickness(28, 24, 28, 24);
            GamesGridScroll.Background = Brushes.Transparent;
            GamesWrapPanel.ContentPadding = new Thickness(0);
            GamesWrapPanel.VerticalGap = 24.0;
        }

        foreach (var game in games)
        {
            var holder = new GameCardHolder(game);
            var card = new Border
            {
                Width = slotWidth,
                Height = _gridCardHeight,
                Margin = new Thickness(0),
                Cursor = Cursors.Arrow,
                Background = Brushes.Transparent,
                Tag = holder,
                ContextMenu = new ContextMenu()
            };

            card.MouseEnter += Card_MouseEnter;
            card.MouseLeave += Card_MouseLeave;
            card.ContextMenuOpening += Card_ContextMenuOpening;
            GamesWrapPanel.Children.Add(card);
        }

        UpdateVisibleGameCards();
    }

    private void GamesGridScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.VerticalChange) > 0.1 || Math.Abs(e.ViewportHeightChange) > 0.1)
            UpdateVisibleGameCards();
    }

    private void GamesGridScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateVisibleGameCards();
    }

    private void UpdateVisibleGameCards()
    {
        int total = GamesWrapPanel.Children.Count;
        if (total == 0) return;

        double padX = GamesWrapPanel.ContentPadding.Left + GamesWrapPanel.ContentPadding.Right;
        double padTop = GamesWrapPanel.ContentPadding.Top > 0 ? GamesWrapPanel.ContentPadding.Top : 24.0;
        double availW = (GamesWrapPanel.ActualWidth > 10
            ? GamesWrapPanel.ActualWidth
            : (GamesGridScroll.ViewportWidth > 10 ? GamesGridScroll.ViewportWidth : Math.Max(400, ActualWidth - 280))) - padX;
        int cols = Controls.ElasticGridPanel.ComputeColumns(Math.Max(_gridSlotWidth, availW), _gridSlotWidth, GamesWrapPanel.MinHorizontalGap);
        double rowStride = _gridCardHeight + GamesWrapPanel.VerticalGap;
        double vOffset = GamesGridScroll.VerticalOffset;
        double viewportH = GamesGridScroll.ViewportHeight > 10
            ? GamesGridScroll.ViewportHeight
            : (GamesGridScroll.ActualHeight > 10 ? GamesGridScroll.ActualHeight : Math.Max(650, ActualHeight - 90));

        // Account for top Grid / Shelf padding
        double relTop = Math.Max(0, vOffset - padTop);
        double relBottom = Math.Max(0, vOffset + viewportH - padTop);

        int firstRow = Math.Max(0, (int)Math.Floor(relTop / rowStride) - 2);
        int lastRow = (int)Math.Ceiling(relBottom / rowStride) + 2;

        int startIdx = Math.Clamp(firstRow * cols, 0, total - 1);
        int endIdx = Math.Clamp((lastRow + 1) * cols - 1, 0, total - 1);

        for (int i = startIdx; i <= endIdx; i++)
        {
            if (GamesWrapPanel.Children[i] is Border card &&
                card.Tag is GameCardHolder holder &&
                holder.Visuals == null)
            {
                MaterializeGameCard(card, holder, _gridSlotWidth, _gridSlotHeight);
            }
        }

        // Recycle far-offscreen visual subtrees on large libraries to keep UI RAM flat O(viewport)
        if (total > 180)
        {
            int keepStart = Math.Max(0, startIdx - cols * 4);
            int keepEnd = Math.Min(total - 1, endIdx + cols * 4);
            for (int i = 0; i < total; i++)
            {
                if (i >= keepStart && i <= keepEnd) continue;
                if (GamesWrapPanel.Children[i] is Border card &&
                    card.Tag is GameCardHolder holder &&
                    holder.Visuals != null &&
                    _inspectedGame?.Id != holder.Game.Id)
                {
                    card.Child = null;
                    holder.Visuals = null;
                    _cardArtMap.Remove(holder.Game.Id);
                }
            }
        }
    }

    private void Card_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not Border card || card.Tag is not GameCardHolder holder || holder.Visuals is not { } v)
            return;

        v.PlayOverlay.IsHitTestVisible = true;
        bool active = _inspectedGame?.Id == holder.Game.Id;
        v.ArtBox.BorderBrush = active ? CardActiveBorderBrush : CardHoverBorderBrush;
        v.ArtBox.BorderThickness = new Thickness(active ? 2.5 : 1.0);

        v.PlayOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = HoverEaseOut
        }, HandoffBehavior.SnapshotAndReplace);

        v.ButtonsTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = HoverEaseOut
        }, HandoffBehavior.SnapshotAndReplace);

        v.InnerGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = HoverEaseOut
        }, HandoffBehavior.SnapshotAndReplace);
    }

    private void Card_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not Border card || card.Tag is not GameCardHolder holder || holder.Visuals is not { } v)
            return;

        v.PlayOverlay.IsHitTestVisible = false;
        bool active = _inspectedGame?.Id == holder.Game.Id;
        v.ArtBox.BorderBrush = active ? CardActiveBorderBrush : CardDefaultBorderBrush;
        v.ArtBox.BorderThickness = new Thickness(active ? 2.5 : 1.0);

        v.PlayOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = HoverEaseIn
        }, HandoffBehavior.SnapshotAndReplace);

        v.ButtonsTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8.0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = HoverEaseIn
        }, HandoffBehavior.SnapshotAndReplace);

        v.InnerGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(active ? 0.55 : 0.0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = HoverEaseIn
        }, HandoffBehavior.SnapshotAndReplace);
    }

    private void Card_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is Border card && card.Tag is GameCardHolder holder && card.ContextMenu != null)
            PopulateGameContextMenu(holder.Game, card.ContextMenu);
    }

    private void MaterializeGameCard(Border card, GameCardHolder holder, double slotWidth, double slotHeight)
    {
        var game = holder.Game;
        bool isInspected = _inspectedGame?.Id == game.Id;

        var stack = new StackPanel();
        var shelfSlot = new Grid
        {
            Width = slotWidth,
            Height = slotHeight
        };

        var bmp = game.HasCoverArt ? LoadBitmapSafe(game.CoverArtPath!, 400) : null;
        string? mediaKey = bmp == null ? GetMediaPlaceholderKey(game) : null;
        BitmapImage? mediaBmp = mediaKey != null ? LoadMediaPlaceholderBitmap(mediaKey) : null;
        BitmapSource? visualBmp = (BitmapSource?)bmp ?? mediaBmp;

        double aspect = visualBmp != null && visualBmp.PixelHeight > 0
            ? (double)visualBmp.PixelWidth / visualBmp.PixelHeight
            : (ConsoleSystem.GetById(game.SystemId)?.BoxAspectRatio ?? 0.72);
        var (boxW, boxH) = FitCoverAspect(aspect, slotWidth, slotHeight);

        int multiDiscCount = GetMultiDiscCount(game.RomPath);
        if (multiDiscCount > 1)
        {
            if (mediaBmp != null)
            {
                foreach (int offset in new[] { 8, 4 })
                {
                    var backImg = new Image
                    {
                        Source = mediaBmp,
                        Width = boxW,
                        Height = boxH,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Stretch = Stretch.Uniform,
                        Opacity = offset == 8 ? 0.55 : 0.78,
                        RenderTransform = offset == 8 ? CardMultiOffset8Transform : CardMultiOffset4Transform,
                        IsHitTestVisible = false
                    };
                    RenderOptions.SetBitmapScalingMode(backImg, BitmapScalingMode.HighQuality);
                    shelfSlot.Children.Add(backImg);
                }
            }
            else
            {
                shelfSlot.Children.Add(new Border
                {
                    Width = Math.Max(20, boxW - 6),
                    Height = Math.Max(20, boxH - 6),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(6),
                    Background = CardMulti1BgBrush,
                    BorderBrush = CardMulti1BorderBrush,
                    BorderThickness = new Thickness(1),
                    RenderTransform = CardMultiOffset8Transform,
                    IsHitTestVisible = false
                });
                shelfSlot.Children.Add(new Border
                {
                    Width = Math.Max(20, boxW - 3),
                    Height = Math.Max(20, boxH - 3),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(6),
                    Background = CardMulti2BgBrush,
                    BorderBrush = CardMulti2BorderBrush,
                    BorderThickness = new Thickness(1),
                    RenderTransform = CardMultiOffset4Transform,
                    IsHitTestVisible = false
                });
            }
        }

        // Box art container sized to the image's true aspect ratio, anchored to shelf bottom
        var artScale = new ScaleTransform(isInspected ? 1.06 : 1.0, isInspected ? 1.06 : 1.0);
        var artBox = new Border
        {
            Width = boxW,
            Height = boxH,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            CornerRadius = new CornerRadius(6),
            Background = mediaBmp != null ? Brushes.Transparent : CardArtBgBrush,
            BorderBrush = isInspected ? CardActiveBorderBrush : (mediaBmp != null ? Brushes.Transparent : CardDefaultBorderBrush),
            BorderThickness = new Thickness(isInspected ? 2.5 : (mediaBmp != null ? 0.0 : 1.0)),
            RenderTransformOrigin = new Point(0.5, 0.55),
            RenderTransform = artScale,
            ClipToBounds = true,
            Effect = isInspected ? CardActiveGlowEffect : CardDefaultShadowEffect
        };
        Panel.SetZIndex(card, isInspected ? 10 : 0);

        var artGrid = new Grid();

        if (bmp != null)
        {
            var img = new Image
            {
                Source = bmp,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            artGrid.Children.Add(img);
        }
        else if (mediaBmp != null && mediaKey != null)
        {
            var img = new Image
            {
                Source = mediaBmp,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            artGrid.Children.Add(img);
            artGrid.Children.Add(CreateMediaLabelOverlay(mediaKey, game.Title));
        }
        else
        {
            var accent = (Color)ColorConverter.ConvertFromString(game.SystemAccent);
            var grad = new LinearGradientBrush(
                Color.FromRgb((byte)(accent.R / 3), (byte)(accent.G / 3), (byte)(accent.B / 3)),
                Color.FromRgb(20, 22, 28),
                90);
            grad.Freeze();
            artGrid.Background = grad;

            var accentBrush = CreateFrozenBrush(accent);
            var placeholderStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(12)
            };
            var sysPill = new Border
            {
                Background = accentBrush,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10)
            };
            sysPill.Child = new TextBlock
            {
                Text = game.SystemShortName,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White
            };
            placeholderStack.Children.Add(sysPill);
            placeholderStack.Children.Add(new TextBlock
            {
                Text = game.Title,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = CardFallbackTextBrush
            });
            artGrid.Children.Add(placeholderStack);
        }

        var innerGlow = CreateCoverInnerGlow(isInspected);
        artGrid.Children.Add(innerGlow);

        var playOverlay = new Border
        {
            Background = CardPlayOverlayBrush,
            Opacity = 0,
            IsHitTestVisible = false
        };

        var buttonsTransform = new TranslateTransform(0, 9);
        var actionButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = buttonsTransform
        };

        var playBtn = CreateCardCircleButton(
            CreatePlayVectorIcon(),
            topBgColor: Color.FromArgb(245, 51, 145, 255),
            bottomBgColor: Color.FromArgb(245, 22, 104, 220),
            hoverTopBgColor: Color.FromArgb(255, 76, 161, 255),
            hoverBottomBgColor: Color.FromArgb(255, 34, 121, 242),
            borderColor: Color.FromArgb(145, 168, 212, 255),
            borderThickness: 1.0,
            tooltip: "Avvia gioco");
        playBtn.Margin = new Thickness(0, 0, 12, 0);
        playBtn.Click += async (_, args) =>
        {
            args.Handled = true;
            await LaunchGameAsync(game);
        };

        var infoBtn = CreateCardCircleButton(
            CreateInfoVectorIcon(),
            topBgColor: Color.FromArgb(232, 46, 51, 62),
            bottomBgColor: Color.FromArgb(240, 27, 31, 39),
            hoverTopBgColor: Color.FromArgb(246, 60, 67, 82),
            hoverBottomBgColor: Color.FromArgb(248, 37, 42, 53),
            borderColor: isInspected ? Color.FromRgb(51, 145, 255) : Color.FromArgb(95, 255, 255, 255),
            borderThickness: isInspected ? 1.5 : 1.0,
            tooltip: "Dettagli gioco, storia e screenshot");
        infoBtn.Click += async (_, args) =>
        {
            args.Handled = true;
            await ToggleOrShowGameInfoAsync(game);
        };

        actionButtons.Children.Add(playBtn);
        actionButtons.Children.Add(infoBtn);
        playOverlay.Child = actionButtons;
        artGrid.Children.Add(playOverlay);

        if (multiDiscCount > 1)
        {
            artGrid.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(6),
                Background = CardBadgeBgBrush,
                BorderBrush = CardBadgeBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1.5, 5, 1.5),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = $"📀 {multiDiscCount}",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = CardBadgeFgBrush
                }
            });
        }

        if (App.Library.Settings.GroupGameVariants && _variantLookup.TryGetValue(game.Id, out var grp) && grp.HasVariants)
        {
            artGrid.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(6),
                Background = CardBadgeBgBrush,
                BorderBrush = CardBadgeBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1.5, 5, 1.5),
                IsHitTestVisible = false,
                ToolTip = $"{grp.Variants.Count} versioni / varianti disponibili (click destro per scegliere)",
                Child = new TextBlock
                {
                    Text = $"⧉ {grp.Variants.Count}",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = CardBadgeFgBrush
                }
            });
        }

        // Subtle Boxer-style top specular highlight & bevelled edges for physical box depth in Shelf mode
        if (IsShelfViewMode)
        {
            artGrid.Children.Add(new Border
            {
                Height = Math.Clamp(boxH * 0.14, 14, 28),
                VerticalAlignment = VerticalAlignment.Top,
                Background = ShelfCoverSheenBrush,
                IsHitTestVisible = false
            });
            artGrid.Children.Add(new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Top,
                Background = ShelfCoverTopLineBrush,
                IsHitTestVisible = false
            });
            artGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                BorderBrush = ShelfCoverBevelBrush,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false
            });

            // Soft 3px contact shadow directly beneath the cover base on the recessed shelf
            shelfSlot.Children.Add(new Border
            {
                Width = Math.Max(16, boxW + 2),
                Height = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, -2.5),
                CornerRadius = new CornerRadius(2),
                Background = ShelfCoverContactShadowBrush,
                IsHitTestVisible = false
            });

            // Guaranteed smoked-glass reflection of the exact bottom 14% of the cover onto the ledge in front
            if (IsHighTechShelf && (bmp != null || mediaBmp != null))
            {
                var srcImg = bmp ?? mediaBmp!;
                var reflBrush = new ImageBrush(srcImg)
                {
                    ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                    Viewbox = new Rect(0, 0.86, 1.0, 0.14),
                    ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                    Viewport = new Rect(0, 0, 1.0, 1.0),
                    Stretch = Stretch.Fill,
                    RelativeTransform = new ScaleTransform(1, -1, 0.5, 0.5)
                };
                reflBrush.Freeze();

                shelfSlot.Children.Add(new System.Windows.Shapes.Rectangle
                {
                    Width = boxW,
                    Height = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, -11),
                    Fill = reflBrush,
                    Opacity = 0.62,
                    OpacityMask = ShelfGlassReflectionMask,
                    Effect = ShelfGlassReflectionBlur,
                    IsHitTestVisible = false
                });
            }
        }

        artBox.Child = artGrid;
        shelfSlot.Children.Add(artBox);
        stack.Children.Add(shelfSlot);

        TextBlock titleBlock;
        if (IsShelfViewMode)
        {
            bool ht = IsHighTechShelf;
            titleBlock = new TextBlock
            {
                Text = game.Title,
                FontSize = 11.2,
                FontWeight = isInspected ? FontWeights.SemiBold : FontWeights.Medium,
                Foreground = ht
                    ? (isInspected ? TechPlaqueTextActiveBrush : TechPlaqueTextBrush)
                    : (isInspected ? ShelfPlaqueTextActiveBrush : ShelfPlaqueTextBrush),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var plaque = new Controls.ShelfPlaqueBorder
            {
                IsActive = isInspected,
                IsHighTech = ht,
                Height = 24,
                MinWidth = Math.Min(slotWidth - 8, 114),
                MaxWidth = Math.Max(60, slotWidth - 6),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 15, 0, 0),
                Child = titleBlock,
                ToolTip = game.Title
            };
            ToolTipService.SetInitialShowDelay(plaque, 300);
            plaque.ToolTipOpening += (_, ev) =>
            {
                if (!IsTextBlockTruncated(titleBlock))
                    ev.Handled = true;
            };
            stack.Children.Add(plaque);
        }
        else
        {
            titleBlock = new TextBlock
            {
                Text = game.Title,
                FontSize = 12,
                FontWeight = isInspected ? FontWeights.SemiBold : FontWeights.Medium,
                Foreground = isInspected ? CardTitleActiveBrush : CardTitleDefaultBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(2, 8, 2, 1)
            };
            stack.Children.Add(titleBlock);

            stack.Children.Add(new TextBlock
            {
                Text = game.SystemShortName,
                FontSize = 10.5,
                Foreground = CardSubTitleBrush,
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }

        card.Child = stack;
        holder.Visuals = new GameCardVisuals
        {
            ArtBox = artBox,
            ArtScale = artScale,
            ArtGrid = artGrid,
            InnerGlow = innerGlow,
            PlayOverlay = playOverlay,
            ButtonsTransform = buttonsTransform,
            InfoBtn = infoBtn,
            TitleBlock = titleBlock
        };
        _cardArtMap[game.Id] = (card, artBox, artScale, artGrid, innerGlow, playOverlay, infoBtn, titleBlock, slotWidth, slotHeight);
    }

    internal static UIElement CreateCoverInnerGlow(bool initialActive = false)
    {
        var glow = new Grid
        {
            IsHitTestVisible = false,
            Opacity = initialActive ? 0.55 : 0.0
        };

        glow.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Height = 14,
            VerticalAlignment = VerticalAlignment.Top,
            Fill = InnerGlowTopBrush
        });
        glow.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Height = 14,
            VerticalAlignment = VerticalAlignment.Bottom,
            Fill = InnerGlowBottomBrush
        });
        glow.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Width = 14,
            HorizontalAlignment = HorizontalAlignment.Left,
            Fill = InnerGlowLeftBrush
        });
        glow.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Width = 14,
            HorizontalAlignment = HorizontalAlignment.Right,
            Fill = InnerGlowRightBrush
        });
        glow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            BorderBrush = new SolidColorBrush(Color.FromArgb(89, 78, 164, 255)),
            BorderThickness = new Thickness(1)
        });

        return glow;
    }

    internal static UIElement CreatePlayVectorIcon() =>
        new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 3.2,2.1 C 3.2,1.15 4.25,0.6 5.05,1.1 L 13.75,6.95 C 14.45,7.42 14.45,8.58 13.75,9.05 L 5.05,14.9 C 4.25,15.4 3.2,14.85 3.2,13.9 Z"),
            Fill = CardCircleWhiteBrush,
            Width = 16,
            Height = 16,
            Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1.5, 0, 0, 0),
            SnapsToDevicePixels = false
        };

    internal static UIElement CreateInfoVectorIcon()
    {
        var canvas = new Canvas
        {
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconFill = CardCircleWhiteBrush;

        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 2.8,
            Height = 2.8,
            Fill = iconFill
        };
        Canvas.SetLeft(dot, 6.6);
        Canvas.SetTop(dot, 1.8);
        canvas.Children.Add(dot);

        var stem = new System.Windows.Shapes.Rectangle
        {
            Width = 2.6,
            Height = 7.8,
            RadiusX = 1.3,
            RadiusY = 1.3,
            Fill = iconFill
        };
        Canvas.SetLeft(stem, 6.7);
        Canvas.SetTop(stem, 6.4);
        canvas.Children.Add(stem);

        return canvas;
    }

    internal static Button CreateCardCircleButton(
        UIElement content,
        Color topBgColor,
        Color bottomBgColor,
        Color hoverTopBgColor,
        Color hoverBottomBgColor,
        Color borderColor,
        double borderThickness,
        string tooltip)
    {
        var normalBg = new LinearGradientBrush(topBgColor, bottomBgColor, 90);
        var hoverBg = new LinearGradientBrush(hoverTopBgColor, hoverBottomBgColor, 90);

        var template = new ControlTemplate(typeof(Button));
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.Name = "CircleBd";
        borderFactory.SetValue(Border.WidthProperty, 44.0);
        borderFactory.SetValue(Border.HeightProperty, 44.0);
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(22));
        borderFactory.SetValue(Border.BackgroundProperty, normalBg);
        borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        borderFactory.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        borderFactory.SetValue(FrameworkElement.UseLayoutRoundingProperty, true);
        borderFactory.SetValue(UIElement.EffectProperty, CardCircleShadowEffect);

        var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        presenterFactory.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenterFactory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(presenterFactory);
        template.VisualTree = borderFactory;

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "CircleBd"));
        template.Triggers.Add(hoverTrigger);

        var pressTrigger = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.85, "CircleBd"));
        template.Triggers.Add(pressTrigger);

        return new Button
        {
            Width = 44,
            Height = 44,
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            Content = content,
            BorderBrush = new SolidColorBrush(borderColor),
            BorderThickness = new Thickness(borderThickness),
            Template = template,
            Focusable = false
        };
    }

    private void PopulateGameContextMenu(GameEntry game, ContextMenu cm)
    {
        cm.Items.Clear();

        var play = new MenuItem { Header = "▶  Gioca", FontWeight = FontWeights.SemiBold };
        play.Click += async (_, _) => await LaunchGameAsync(game);
        cm.Items.Add(play);

        var infoItem = new MenuItem { Header = "ℹ  Informazioni gioco..." };
        infoItem.Click += async (_, _) => await ShowGameInfoAsync(game, forceRefresh: false);
        cm.Items.Add(infoItem);

        var favItem = new MenuItem
        {
            Header = game.IsFavorite ? "★  Rimuovi dai Preferiti" : "☆  Aggiungi ai Preferiti"
        };
        favItem.Click += (_, _) => ToggleFavorite(game);
        cm.Items.Add(favItem);

        var doneItem = new MenuItem
        {
            Header = game.IsCompleted ? "✓  Rimuovi da Completati" : "✓  Segna come Completato"
        };
        doneItem.Click += (_, _) =>
        {
            game.IsCompleted = !game.IsCompleted;
            App.Library.Save();
            RebuildSmartCollectionsSidebar();
            RefreshCurrentView();
        };
        cm.Items.Add(doneItem);

        if (_variantLookup.TryGetValue(game.Id, out var varGroup) && varGroup.HasVariants)
        {
            var variantsMenu = new MenuItem { Header = $"⧉  Versioni / Varianti ({varGroup.Variants.Count})" };
            foreach (var v in varGroup.Variants)
            {
                var captured = v;
                string vLabel = GameVariantService.GetVariantLabel(captured, App.Library.Settings.CoverRegionPriority);
                var vItem = new MenuItem
                {
                    Header = $"{captured.Title}  [{vLabel}]",
                    FontWeight = captured.Id == game.Id ? FontWeights.SemiBold : FontWeights.Normal
                };
                vItem.Click += async (_, _) => await LaunchGameAsync(captured);
                variantsMenu.Items.Add(vItem);
            }
            cm.Items.Add(variantsMenu);
        }

        cm.Items.Add(new Separator());

        var renameItem = new MenuItem { Header = "Rinomina gioco..." };
        renameItem.Click += (_, _) => PromptRenameGame(game);
        cm.Items.Add(renameItem);

        var pickOnlineArt = new MenuItem { Header = "Scegli copertina online..." };
        pickOnlineArt.Click += (_, _) =>
        {
            var picker = new CoverPickerWindow(game) { Owner = this };
            if (picker.ShowDialog() == true && picker.CoverChanged)
                RefreshCurrentView();
        };
        cm.Items.Add(pickOnlineArt);

        var setArt = new MenuItem { Header = "Imposta copertina personalizzata..." };
        setArt.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog
            {
                Title = "Seleziona immagine copertina",
                Filter = "Immagini|*.png;*.jpg;*.jpeg;*.webp"
            };
            if (dlg.ShowDialog() == true)
            {
                App.Library.SetCustomBoxArtAndNotify(game, dlg.FileName);
                RefreshCurrentView();
            }
        };
        cm.Items.Add(setArt);

        var refetchArt = new MenuItem { Header = "Scarica nuovamente copertina" };
        refetchArt.Click += async (_, _) =>
        {
            string? oldPath = game.CoverArtPath;
            if (!string.IsNullOrWhiteSpace(oldPath))
                EvictBitmapLruForPath(oldPath);

            var res = await App.Library.BoxArt.FetchBoxArtAsync(game, forceRefresh: true);
            game.CoverFetchAttempted = true;
            game.CoverArtPath = res.LocalPath;
            game.CoverSource = res.SourceName;
            if (!string.IsNullOrWhiteSpace(res.LocalPath))
                EvictBitmapLruForPath(res.LocalPath);
            App.Library.Save();
            RefreshCurrentView();
        };
        cm.Items.Add(refetchArt);

        var sys = ConsoleSystem.GetById(game.SystemId);
        if (sys != null && sys.AvailableCores.Count > 1)
        {
            var sysDefaultCore = sys.GetEffectiveCore(App.Library.Settings);
            App.Library.Settings.GameCoreOverrides.TryGetValue(game.Id, out string? currentOverride);
            var coreMenu = new MenuItem { Header = "Core emulazione" };

            bool isDefaultActive = string.IsNullOrEmpty(currentOverride);
            var defItem = new MenuItem
            {
                Header = $"{(isDefaultActive ? "✓ " : "   ")}Predefinito di sistema ({sysDefaultCore.Name})",
                IsCheckable = true,
                IsChecked = isDefaultActive
            };
            defItem.Click += (_, _) =>
            {
                App.Library.Settings.GameCoreOverrides.Remove(game.Id);
                App.Library.Save();
            };
            coreMenu.Items.Add(defItem);
            coreMenu.Items.Add(new Separator());

            foreach (var c in sys.AvailableCores)
            {
                var capturedCore = c;
                bool isCoreActive = string.Equals(currentOverride, capturedCore.Id, StringComparison.OrdinalIgnoreCase);
                var cItem = new MenuItem
                {
                    Header = $"{(isCoreActive ? "✓ " : "   ")}{capturedCore.Name}",
                    IsCheckable = true,
                    IsChecked = isCoreActive
                };
                cItem.Click += (_, _) =>
                {
                    App.Library.Settings.GameCoreOverrides[game.Id] = capturedCore.Id;
                    App.Library.Save();
                };
                coreMenu.Items.Add(cItem);
            }
            cm.Items.Add(coreMenu);
        }

        if (App.Library.Collections.Count > 0)
        {
            var addToCol = new MenuItem { Header = "Collezioni" };
            foreach (var col in App.Library.Collections)
            {
                var sub = new MenuItem
                {
                    Header = col.Name,
                    IsCheckable = true,
                    IsChecked = game.CollectionIds.Contains(col.Id)
                };
                sub.Click += (_, _) =>
                {
                    if (game.CollectionIds.Contains(col.Id))
                        game.CollectionIds.Remove(col.Id);
                    else
                        game.CollectionIds.Add(col.Id);
                    App.Library.Save();
                    if (_currentNavMode == $"collection:{col.Id}")
                        RefreshCurrentView();
                };
                addToCol.Items.Add(sub);
            }
            cm.Items.Add(addToCol);
        }

        string? existingManual = App.Library.FindOrDiscoverManual(game);
        if (!string.IsNullOrEmpty(existingManual))
        {
            var openManual = new MenuItem { Header = "📖  Apri manuale PDF" };
            openManual.Click += (_, _) => Process.Start(new ProcessStartInfo(existingManual) { UseShellExecute = true });
            cm.Items.Add(openManual);
        }
        var attachManual = new MenuItem { Header = string.IsNullOrEmpty(existingManual) ? "📖  Associa manuale PDF..." : "Sostituisci manuale PDF..." };
        attachManual.Click += (_, _) => PromptAttachManual(game);
        cm.Items.Add(attachManual);

        if (game.HasCoverArt)
        {
            var removeCover = new MenuItem { Header = "🖼  Rimuovi copertina" };
            removeCover.Click += async (_, _) =>
            {
                App.Library.BoxArt.ClearBoxArt(game);
                App.Library.Save();
                RefreshCurrentView();
                if (_inspectedGame?.Id == game.Id)
                    await ShowGameInfoAsync(game, forceRefresh: false);
            };
            cm.Items.Add(removeCover);
        }

        if (AppSettings.SupportsHardwareConfig(game.SystemId))
        {
            var hwItem = new MenuItem { Header = "⚙  Configura hardware (RAM, CPU)…" };
            hwItem.Click += (_, _) =>
            {
                var sys = ConsoleSystem.GetById(game.SystemId);
                if (sys == null) return;
                var win = new HardwareConfigWindow(sys, game) { Owner = this };
                win.ShowDialog();
            };
            cm.Items.Add(hwItem);
        }

        var showExplorer = new MenuItem { Header = "Mostra file ROM in Esplora File" };
        showExplorer.Click += (_, _) =>
        {
            if (File.Exists(game.RomPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{game.RomPath}\"") { UseShellExecute = true });
        };
        cm.Items.Add(showExplorer);

        cm.Items.Add(new Separator());

        var remove = new MenuItem { Header = "Rimuovi dalla libreria", Foreground = CardRemoveMenuFgBrush };
        remove.Click += (_, _) =>
        {
            if (_inspectedGame?.Id == game.Id)
                CloseGameInfoPanel();
            App.Library.RemoveGame(game);
            RebuildSidebar();
            RefreshCurrentView();
        };
        cm.Items.Add(remove);
    }

    private void RenderSaveStates(List<SaveStateEntry> states)
    {
        SaveStatesWrapPanel.Children.Clear();
        foreach (var state in states)
        {
            var card = new Border
            {
                Width = 220,
                Margin = new Thickness(0),
                Background = new SolidColorBrush(Color.FromRgb(28, 30, 36)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(48, 52, 62)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Cursor = Cursors.Hand,
                Padding = new Thickness(8)
            };

            var stack = new StackPanel();
            var thumbBorder = new Border
            {
                Height = 135,
                CornerRadius = new CornerRadius(5),
                Background = Brushes.Black,
                ClipToBounds = true
            };
            if (!string.IsNullOrEmpty(state.ThumbnailPath) && File.Exists(state.ThumbnailPath))
            {
                thumbBorder.Child = new Image
                {
                    Source = LoadBitmapSafe(state.ThumbnailPath, 340),
                    Stretch = Stretch.UniformToFill
                };
            }
            stack.Children.Add(thumbBorder);
            stack.Children.Add(new TextBlock
            {
                Text = state.GameTitle,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 8, 0, 2)
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{state.Name}  •  {state.CreatedAtDisplay}",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondaryBrush")
            });

            card.Child = stack;

            card.MouseLeftButtonDown += async (_, args) =>
            {
                if (args.ClickCount == 2)
                {
                    var game = App.Library.Games.FirstOrDefault(g => g.Id == state.GameId);
                    if (game != null)
                        await LaunchGameAsync(game, state.StatePath);
                }
            };

            var cm = new ContextMenu();
            var loadItem = new MenuItem { Header = "▶  Riprendi da questo stato" };
            loadItem.Click += async (_, _) =>
            {
                var game = App.Library.Games.FirstOrDefault(g => g.Id == state.GameId);
                if (game != null) await LaunchGameAsync(game, state.StatePath);
            };
            var delItem = new MenuItem { Header = "Elimina stato" };
            delItem.Click += (_, _) =>
            {
                App.Library.RemoveSaveState(state);
                RefreshCurrentView();
            };
            cm.Items.Add(loadItem);
            cm.Items.Add(delItem);
            card.ContextMenu = cm;

            SaveStatesWrapPanel.Children.Add(card);
        }
    }

    private void RenderScreenshots(List<ScreenshotEntry> shots)
    {
        ScreenshotsWrapPanel.Children.Clear();
        foreach (var shot in shots)
        {
            if (!File.Exists(shot.ImagePath)) continue;

            var card = new Border
            {
                Width = 230,
                Margin = new Thickness(0),
                Background = new SolidColorBrush(Color.FromRgb(28, 30, 36)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(48, 52, 62)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Cursor = Cursors.Hand,
                Padding = new Thickness(8)
            };

            var stack = new StackPanel();
            var imgBorder = new Border
            {
                Height = 140,
                CornerRadius = new CornerRadius(5),
                Background = Brushes.Black,
                ClipToBounds = true
            };
            imgBorder.Child = new Image
            {
                Source = LoadBitmapSafe(shot.ImagePath, 340),
                Stretch = Stretch.UniformToFill
            };
            stack.Children.Add(imgBorder);
            stack.Children.Add(new TextBlock
            {
                Text = shot.GameTitle,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Margin = new Thickness(0, 7, 0, 1),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock
            {
                Text = shot.CreatedAtDisplay,
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondaryBrush")
            });

            card.Child = stack;
            card.MouseLeftButtonDown += (_, args) =>
            {
                if (args.ClickCount == 2)
                    Process.Start(new ProcessStartInfo(shot.ImagePath) { UseShellExecute = true });
            };
            ScreenshotsWrapPanel.Children.Add(card);
        }
    }

    private async Task LaunchGameAsync(GameEntry game, string? initialSaveStatePath = null)
    {
        var system = ConsoleSystem.GetById(game.SystemId);
        if (system == null) return;

        if (!string.IsNullOrEmpty(game.RomPath) && !File.Exists(game.RomPath))
        {
            var ansMissing = MessageBox.Show(this,
                $"File ROM non trovato:\n{game.RomPath}\n\nVuoi rimuovere \"{game.Title}\" dalla libreria?\n(Se il file tornerà disponibile verrà reimportato alla prossima scansione.)",
                "OpenEmuWin", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ansMissing == MessageBoxResult.Yes)
            {
                App.Library.ForgetGame(game);
                CloseGameInfoPanel();
                RebuildSidebar();
                RefreshCurrentView();
            }
            return;
        }

        string coreDll;
        if (system.UnsupportedReason != null)
        {
            MessageBox.Show(this, system.UnsupportedReason, "OpenEmuWin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var missingBios = system.RequiredBios
            .Where(b => !App.Library.BiosFileExists(system.Id, b)).ToList();
        if (missingBios.Count > 0)
        {
            string sysBiosDir = App.Library.GetSystemBiosDir(system.Id);
            var ans = MessageBox.Show(this,
                $"{system.Name} richiede questi file BIOS, non trovati:\n\n  {string.Join("\n  ", missingBios)}\n\n" +
                $"Copiali in:\n{sysBiosDir}\n(devono avere esattamente questo nome).\nVuoi aprire la cartella ora?",
                "BIOS mancante", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ans == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo("explorer.exe", sysBiosDir) { UseShellExecute = true });
            return;
        }

        var activeCore = system.GetEffectiveCore(App.Library.Settings, game.Id);

        try
        {
            if (!App.Cores.IsCoreInstalled(activeCore))
            {
                LoadingOverlay.Visibility = Visibility.Visible;
                LoadingTitleText.Text = $"Download core {activeCore.Name}";
                LoadingSubText.Text = $"Primo avvio di {system.Name}: scaricamento automatico...";
                LoadingProgress.Value = 5;

                var progress = new Progress<(double pct, string msg)>(p =>
                {
                    LoadingProgress.Value = p.pct;
                    LoadingSubText.Text = p.msg;
                });
                coreDll = await App.Cores.EnsureCoreInstalledAsync(activeCore, progress);
            }
            else
            {
                coreDll = App.Cores.GetCoreDllPath(activeCore);
            }

            string sysBiosDir = App.Library.GetSystemBiosDir(system.Id);
            if (!App.Cores.AreCoreAssetsInstalled(system, sysBiosDir))
            {
                LoadingOverlay.Visibility = Visibility.Visible;
                LoadingTitleText.Text = $"Risorse di sistema {system.Name}";
                LoadingSubText.Text = "Scaricamento file di sistema necessari...";
                LoadingProgress.Value = 5;

                var assetProgress = new Progress<(double pct, string msg)>(p =>
                {
                    LoadingProgress.Value = p.pct;
                    LoadingSubText.Text = p.msg;
                });
                await App.Cores.EnsureCoreAssetsInstalledAsync(system, sysBiosDir, assetProgress);
            }
        }
        catch (Exception ex)
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
            MessageBox.Show(this, $"Impossibile scaricare il core {activeCore.Name}:\n{ex.Message}", "OpenEmuWin", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }

        if (App.Library.Settings.SeparateGameWindow && TryLaunchSeparateGameProcess(game, initialSaveStatePath))
            return;

        var usedCore = activeCore;
        try
        {
            LoadingOverlay.Visibility = Visibility.Visible;
            LoadingTitleText.Text = $"Avvio di {game.Title}";
            LoadingSubText.Text = $"Caricamento con {activeCore.Name}...";
            LoadingProgress.IsIndeterminate = true;

            usedCore = await GameCanvas.StartWithFallbackAsync(
                game,
                system,
                App.Cores,
                activeCore,
                coreDll,
                initialSaveStatePath,
                msg => LoadingSubText.Text = msg);

            LibraryShell.Visibility = Visibility.Collapsed;
            GameCanvas.Visibility = Visibility.Visible;
            Title = $"{game.Title} — OpenEmuWin";
            if (App.Library.Settings.StartGamesInFullscreen && !_isFullscreen)
                ToggleFullscreen();
            GameCanvas.RestoreFocus();
        }
        catch (Exception ex)
        {
            GameCanvas.StopGame();
            GameCanvas.Visibility = Visibility.Collapsed;
            LibraryShell.Visibility = Visibility.Visible;
            Title = GetAppTitle();
            string extraHint = system.Id == "arcade"
                ? $"\n\nCore attivo: {usedCore.Name}.\nPer i giochi Arcade/MAME assicurati che il romset sia compatibile e che eventuali parent/BIOS (es. neogeo.zip) siano nella stessa cartella delle ROM o in BIOS. Puoi cambiare core Arcade in Preferenze → Gioco o Core."
                : "";
            MessageBox.Show(this, $"Errore durante l'avvio di {game.Title}:\n{ex.Message}{extraHint}", "OpenEmuWin", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            LoadingProgress.IsIndeterminate = false;
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private bool TryLaunchSeparateGameProcess(GameEntry game, string? initialSaveStatePath)
    {
        bool isNoDisk = game.Id.EndsWith("__nodisk", StringComparison.Ordinal);
        if (!isNoDisk && _runningGameProcesses.TryGetValue(game.Id, out var existing))
        {
            try
            {
                if (!existing.HasExited)
                {
                    existing.Refresh();
                    if (existing.MainWindowHandle != IntPtr.Zero)
                    {
                        ShowWindow(existing.MainWindowHandle, 9);
                        SetForegroundWindow(existing.MainWindowHandle);
                    }
                    return true;
                }
            }
            catch { }
            _runningGameProcesses.Remove(game.Id);
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            return false;

        App.Library.Save();

        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false
        };

        if (string.Equals(Path.GetFileNameWithoutExtension(exePath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            string? entryDll = Environment.GetCommandLineArgs()
                .FirstOrDefault(a => a.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && File.Exists(a));
            if (string.IsNullOrEmpty(entryDll))
                return false;
            psi.ArgumentList.Add(entryDll);
        }

        psi.ArgumentList.Add("--play");
        psi.ArgumentList.Add("--game-id");
        psi.ArgumentList.Add(game.Id);
        if (!string.IsNullOrEmpty(initialSaveStatePath))
        {
            psi.ArgumentList.Add("--state");
            psi.ArgumentList.Add(initialSaveStatePath);
        }

        var proc = Process.Start(psi);
        if (proc == null)
            return false;

        string trackingKey = isNoDisk ? $"{game.Id}#{proc.Id}" : game.Id;
        _runningGameProcesses[trackingKey] = proc;
        proc.EnableRaisingEvents = true;
        proc.Exited += (_, _) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_runningGameProcesses.TryGetValue(trackingKey, out var tracked) && ReferenceEquals(tracked, proc))
                    _runningGameProcesses.Remove(trackingKey);
                App.Library.ReloadExternalChanges();
                RefreshCurrentView();
            });
        };
        return true;
    }

    private static string GetAppTitle()
    {
        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        string ver = v != null ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.9";
        return $"OpenEmuWin v{ver}";
    }

    private void OnGameStopRequested()
    {
        if (_isFullscreen) ToggleFullscreen();
        GameCanvas.Visibility = Visibility.Collapsed;
        LibraryShell.Visibility = Visibility.Visible;
        Title = GetAppTitle();
        RefreshCurrentView();
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _prevWindowStyle = WindowStyle;
            _prevWindowState = WindowState;
            _prevResizeMode = ResizeMode;

            if (WindowState == WindowState.Maximized)
                WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            _isFullscreen = true;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = _prevWindowStyle;
            ResizeMode = _prevResizeMode;
            WindowState = _prevWindowState;
            _isFullscreen = false;
        }
        GameCanvas.SetFullscreenVisualState(_isFullscreen);
    }

    private async void AddRoms_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Importa ROM in OpenEmuWin",
            Multiselect = true,
            Filter = "Tutte le ROM supportate|*.nes;*.fds;*.sfc;*.smc;*.gba;*.gb;*.gbc;*.md;*.gen;*.smd;*.sg;*.32x;*.sms;*.gg;*.nds;*.gcm;*.rvz;*.gcz;*.ciso;*.vb;*.vboy;*.cue;*.chd;*.pbp;*.m3u;*.img;*.ccd;*.a26;*.a52;*.a78;*.lnx;*.int;*.col;*.cv;*.vec;*.gam;*.o2;*.pce;*.sgx;*.ngp;*.ngc;*.ws;*.wsc;*.z64;*.n64;*.v64;*.iso;*.cso;*.zip;*.7z|Tutti i file|*.*"
        };

        if (dlg.ShowDialog() == true)
        {
            await ImportAndRefreshAsync(dlg.FileNames);
        }
    }

    private async Task ImportAndRefreshAsync(string[] files)
    {
        string? forcedSystem = _currentNavMode.StartsWith("system:")
            ? _currentNavMode.Substring("system:".Length)
            : null;

        bool manageUi = !_isScanning;
        CancellationTokenSource? localCts = null;
        if (manageUi)
        {
            _scanCts?.Dispose();
            localCts = new CancellationTokenSource();
            _scanCts = localCts;
            BeginScanUi("Importazione ROM...");
        }

        var importProgress = new Progress<ScanProgress>(p =>
        {
            if (!manageUi) return;
            if (p.IsIndeterminate || p.Total <= 0)
                UpdateScanUi(p.Phase, p.CurrentItem, null, true);
            else
                UpdateScanUi($"Importazione: {p.Done}/{p.Total}", p.CurrentItem, (double)p.Done * 100.0 / p.Total, false);
        });

        List<GameEntry> added = new();
        var ct = localCts?.Token ?? CancellationToken.None;
        try
        {
            added = await Task.Run(() => App.Library.ImportFilesAsync(files, forcedSystem, false, importProgress, ct));
            RebuildSidebar();
            RefreshCurrentView();

            if (added.Count > 0)
            {
                _ = Task.Delay(2600).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshCurrentView));
            }
        }
        finally
        {
            if (manageUi)
            {
                if (ReferenceEquals(_scanCts, localCts))
                    _scanCts = null;
                localCts?.Dispose();

                string msg = ct.IsCancellationRequested
                    ? "Importazione interrotta"
                    : (added.Count > 0
                        ? $"Importati {added.Count} giochi • {App.Library.Games.Count} totali"
                        : "Nessuna nuova ROM trovata");
                EndScanUi(msg);
            }
        }
    }

    private void Window_PreviewDragEnter(object sender, DragEventArgs e)
    {
        if (OwnedWindows.Count > 0 || GameCanvas.Visibility == Visibility.Visible)
        {
            DragOverlay.Visibility = Visibility.Collapsed;
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            DragOverlay.Visibility = Visibility.Visible;
            e.Effects = DragDropEffects.Copy;
        }
    }

    private void Window_PreviewDragLeave(object sender, DragEventArgs e)
    {
        DragOverlay.Visibility = Visibility.Collapsed;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        DragOverlay.Visibility = Visibility.Collapsed;
        if (OwnedWindows.Count > 0 || GameCanvas.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0)
                await ImportAndRefreshAsync(files);
        }
    }

    private void OpenPreferences_Click(object sender, RoutedEventArgs e)
    {
        string? sysId = _currentNavMode.StartsWith("system:")
            ? _currentNavMode.Substring("system:".Length)
            : null;
        OpenPreferences(null, sysId);
    }

    private void HeaderConsoleInfo_Click(object sender, RoutedEventArgs e)
    {
        if (HeaderConsoleInfoBtn.Tag is string sysId)
        {
            var sys = ConsoleSystem.GetById(sysId);
            if (sys != null)
                OpenConsoleInfoWindow(sys);
        }
    }

    private void HardwareConfig_Click(object sender, RoutedEventArgs e)
    {
        string? sysId = (sender as FrameworkElement)?.Tag as string ?? HardwareConfigBtn.Tag as string;
        if (string.IsNullOrEmpty(sysId)) return;
        var sys = ConsoleSystem.GetById(sysId);
        if (sys == null) return;
        var win = new HardwareConfigWindow(sys) { Owner = this };
        win.ShowDialog();
    }

    private async void BootEmpty_Click(object sender, RoutedEventArgs e)
    {
        string? sysId = (sender as FrameworkElement)?.Tag as string ?? BootEmptyBtn.Tag as string;
        if (string.IsNullOrEmpty(sysId)) return;
        var sys = ConsoleSystem.GetById(sysId);
        if (sys == null) return;

        var emptyBootEntry = new GameEntry
        {
            Id = $"{sys.Id}__nodisk",
            SystemId = sys.Id,
            Title = $"{sys.ShortName} (Senza disco)",
            RomPath = ""
        };
        await LaunchGameAsync(emptyBootEntry);
    }

    private void OpenConsoleInfoWindow(ConsoleSystem sys)
    {
        if (_consoleInfoWindow != null)
        {
            _consoleInfoWindow.SelectConsole(sys);
            if (_consoleInfoWindow.WindowState == WindowState.Minimized)
                _consoleInfoWindow.WindowState = WindowState.Normal;
            _consoleInfoWindow.Activate();
            return;
        }

        var enabledOrdered = ConsoleSystem.AllSystems
            .Where(s => App.Library.Settings.EnabledSystems.Contains(s.Id))
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var win = new ConsoleInfoWindow(sys, enabledOrdered) { Owner = this };
        win.SelectConsoleRequested += sysId =>
        {
            foreach (var rb in ConsolesSidebarPanel.Children.OfType<RadioButton>()
                .Concat(ComputersSidebarPanel.Children.OfType<RadioButton>()))
            {
                if (rb.Tag as string == $"system:{sysId}")
                {
                    rb.IsChecked = true;
                    break;
                }
            }
        };
        win.OpenControlsRequested += sysId => OpenPreferences("Controls", sysId);
        win.Closed += (_, _) => _consoleInfoWindow = null;
        _consoleInfoWindow = win;
        win.Show();
    }

    private static UIElement CreateSidebarConsoleInfoIcon()
    {
        var canvas = new Canvas { Width = 14, Height = 14, IsHitTestVisible = false };
        var strokeBrush = new SolidColorBrush(Color.FromRgb(218, 224, 236));
        strokeBrush.Freeze();

        var ring = new System.Windows.Shapes.Ellipse
        {
            Width = 12,
            Height = 12,
            Stroke = strokeBrush,
            StrokeThickness = 1.25
        };
        Canvas.SetLeft(ring, 1);
        Canvas.SetTop(ring, 1);
        canvas.Children.Add(ring);

        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 1.6,
            Height = 1.6,
            Fill = strokeBrush
        };
        Canvas.SetLeft(dot, 6.2);
        Canvas.SetTop(dot, 3.6);
        canvas.Children.Add(dot);

        var stem = new System.Windows.Shapes.Line
        {
            X1 = 7,
            Y1 = 6.4,
            X2 = 7,
            Y2 = 10.2,
            Stroke = strokeBrush,
            StrokeThickness = 1.35,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        canvas.Children.Add(stem);
        return canvas;
    }

    private void OpenPreferences(string? tab = null, string? controlsSystemId = null)
    {
        var pref = new PreferencesWindow(tab, controlsSystemId) { Owner = this };
        pref.SettingsUpdated += () =>
        {
            RebuildSidebar();
            RefreshCurrentView();
            GameCanvas.RefreshInputProfile();
            GameCanvas.RefreshVideoFilter();
        };
        pref.ShowDialog();
        if (GameCanvas.Visibility == Visibility.Visible)
            GameCanvas.RestoreFocus();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        bool playing = GameCanvas.Visibility == Visibility.Visible;
        GameCanvas.SyncWindowFocusState(this, playing);
        if (playing)
            GameCanvas.RestoreFocus();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        GameCanvas.SyncWindowFocusState(this, false);
        GameCanvas.ClearInputState();
        base.OnDeactivated(e);
    }

    private string? PromptTextInput(string title, string label, string initialText, string confirmText)
    {
        string? result = null;
        var prompt = new Window
        {
            Title = title,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("BgWindowBrush")
        };

        var panel = new StackPanel { Margin = new Thickness(18, 16, 18, 18) };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            Margin = new Thickness(0, 0, 0, 8),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold
        });

        var tb = new TextBox
        {
            Height = 32,
            Padding = new Thickness(10, 5, 10, 5),
            Background = new SolidColorBrush(Color.FromRgb(26, 28, 34)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(58, 63, 75)),
            BorderThickness = new Thickness(1),
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            CaretBrush = (Brush)FindResource("TextPrimaryBrush"),
            FontSize = 12.5,
            VerticalContentAlignment = VerticalAlignment.Center,
            Text = initialText
        };
        panel.Children.Add(tb);

        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var cancel = new Button
        {
            Content = "Annulla",
            Style = (Style)FindResource("ToolbarButtonStyle"),
            IsCancel = true,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var ok = new Button
        {
            Content = confirmText,
            Style = (Style)FindResource("AccentButtonStyle"),
            IsDefault = true,
            Padding = new Thickness(16, 6, 16, 6)
        };
        ok.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(tb.Text))
            {
                result = tb.Text.Trim();
                prompt.DialogResult = true;
                prompt.Close();
            }
        };
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        panel.Children.Add(btns);
        prompt.Content = panel;
        prompt.Loaded += (_, _) =>
        {
            tb.Focus();
            if (!string.IsNullOrEmpty(initialText))
                tb.SelectAll();
        };
        prompt.ShowDialog();
        return result;
    }

    private void AddCollection_Click(object sender, RoutedEventArgs e)
    {
        var name = PromptTextInput("Nuova Collezione", "Nome della collezione:", "", "Crea");
        if (!string.IsNullOrEmpty(name))
        {
            App.Library.AddCollection(name);
            RebuildSidebar();
        }
    }

    private void PromptRenameCollection(CollectionEntry col)
    {
        var name = PromptTextInput("Rinomina Collezione", "Nuovo nome:", col.Name, "Salva");
        if (!string.IsNullOrEmpty(name))
        {
            App.Library.RenameCollection(col, name);
            RebuildSidebar();
            if (_currentNavMode == $"collection:{col.Id}")
                RefreshCurrentView();
        }
    }

    private void PromptRenameGame(GameEntry game)
    {
        var title = PromptTextInput("Rinomina Gioco", "Titolo visualizzato:", game.Title, "Salva");
        if (!string.IsNullOrEmpty(title))
        {
            game.Title = title;
            game.HasCanonicalTitle = true;
            App.Library.Save();
            OnGameMetadataUpdated(game);
        }
    }

    private void ViewMode_Changed(object sender, RoutedEventArgs e)
    {
        if (App.Library != null && ListViewBtn != null)
        {
            App.Library.Settings.LibraryViewMode = ListViewBtn.IsChecked == true
                ? "list"
                : (ShelfViewBtn?.IsChecked == true ? "shelf" : "grid");
            App.Library.ScheduleSave();
        }
        RefreshCurrentView();
    }

    private void GroupVariantsBtn_Changed(object sender, RoutedEventArgs e)
    {
        if (App.Library == null || GroupVariantsBtn == null) return;
        bool val = GroupVariantsBtn.IsChecked == true;
        if (App.Library.Settings.GroupGameVariants == val) return;
        App.Library.Settings.GroupGameVariants = val;
        App.Library.ScheduleSave();
        RefreshCurrentView();
    }

    private void BackupLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (GameCanvas.Visibility == Visibility.Visible)
        {
            MessageBox.Show(this,
                "Chiudi prima il gioco attualmente in esecuzione prima di aprire Migrazione & Backup.",
                "Migrazione & Backup", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var wizard = new MigrationWizardWindow { Owner = this };
        wizard.ShowDialog();

        if (wizard.RestartRequested)
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            }
            catch { }
            Application.Current.Shutdown();
            return;
        }

        if (wizard.ImportCompleted)
        {
            App.Library.Load();
            RebuildSidebar();
            RefreshCurrentView();
        }
    }

    private void SyncGridSortComboSelection()
    {
        if (GridSortCombo == null) return;
        string targetTag = $"{_listSortColumn}:{(_listSortDescending ? "desc" : "asc")}";
        foreach (ComboBoxItem item in GridSortCombo.Items)
        {
            if (string.Equals(item.Tag as string, targetTag, StringComparison.OrdinalIgnoreCase))
            {
                GridSortCombo.SelectedItem = item;
                return;
            }
        }
        GridSortCombo.SelectedIndex = 0;
    }

    private void GridSortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (App.Library == null || GridSortCombo?.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
            return;

        var parts = tag.Split(':');
        if (parts.Length != 2) return;
        _listSortColumn = parts[0];
        _listSortDescending = parts[1] == "desc";
        App.Library.Settings.GridSortColumn = _listSortColumn;
        App.Library.Settings.GridSortDesc = _listSortDescending;
        App.Library.ScheduleSave();
        RefreshCurrentView();
    }

    private void PopulatedOnlyBtn_Changed(object sender, RoutedEventArgs e)
    {
        if (App.Library == null) return;
        bool val = PopulatedOnlyBtn.IsChecked == true;
        if (App.Library.Settings.ShowOnlyPopulatedSystems == val) return;
        App.Library.Settings.ShowOnlyPopulatedSystems = val;
        App.Library.ScheduleSave();
        RebuildSidebar();
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (App.Library == null) return;
        App.Library.Settings.CoverZoom = e.NewValue;
        RefreshCurrentView();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RefreshCurrentView();
    }

    private async void GamesListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (GamesListView.SelectedItem is GameListRow row)
            await LaunchGameAsync(row.Game);
        else if (GamesListView.SelectedItem is GameEntry game)
            await LaunchGameAsync(game);
    }

    private void GamesListView_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (GamesListView.ContextMenu == null) return;
        GameEntry? game = (GamesListView.SelectedItem as GameListRow)?.Game ?? GamesListView.SelectedItem as GameEntry;
        if (game == null)
        {
            e.Handled = true;
            return;
        }
        PopulateGameContextMenu(game, GamesListView.ContextMenu);
    }

    // -------------------------------------------------------------------------
    // Game Inspector Side Panel (Option 2) + Expandable Modal & Lightbox
    // -------------------------------------------------------------------------

    private async Task ToggleOrShowGameInfoAsync(GameEntry game)
    {
        if (GameInfoPanel.Visibility == Visibility.Visible && _inspectedGame?.Id == game.Id)
        {
            CloseGameInfoPanel();
            return;
        }
        await ShowGameInfoAsync(game, forceRefresh: false);
    }

    private async Task ShowGameInfoAsync(GameEntry game, bool forceRefresh)
    {
        _infoCts?.Cancel();
        _infoCts?.Dispose();
        var cts = new CancellationTokenSource();
        _infoCts = cts;
        var ct = cts.Token;

        _inspectedGame = game;
        GameInfoHairline.Visibility = Visibility.Visible;
        GameInfoPanel.Visibility = Visibility.Visible;
        UpdateInspectedCardHighlights();

        var cached = forceRefresh ? null : App.Library.GameInfo.GetCached(game);
        _inspectedGameData = cached;
        RenderGameInfoPanel(game, cached);

        bool needsFetch = forceRefresh ||
                          cached == null ||
                          (string.IsNullOrWhiteSpace(cached.Overview) &&
                           string.IsNullOrWhiteSpace(cached.History) &&
                           cached.Screenshots.Count == 0);
        if (!needsFetch)
            return;

        GameInfoLoadingBar.Visibility = Visibility.Visible;
        GameInfoRefreshBtn.IsEnabled = false;
        GameInfoStatusText.Text = "Ricerca informazioni, storia e screenshot online...";
        GameInfoStatusText.Visibility = Visibility.Visible;

        try
        {
            var data = await App.Library.GameInfo.FetchGameInfoAsync(game, forceRefresh, ct);
            if (ct.IsCancellationRequested || _inspectedGame?.Id != game.Id)
                return;

            _inspectedGameData = data;
            RenderGameInfoPanel(game, data);
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!ct.IsCancellationRequested && _inspectedGame?.Id == game.Id)
            {
                GameInfoStatusText.Text = "Impossibile recuperare alcuni dati online (verifica la connessione).";
                GameInfoStatusText.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            if (ReferenceEquals(_infoCts, cts))
            {
                GameInfoLoadingBar.Visibility = Visibility.Collapsed;
                GameInfoRefreshBtn.IsEnabled = true;
            }
        }
    }

    private void RenderGameInfoPanel(GameEntry game, GameInfoData? data)
    {
        GameInfoCoverImg.Source = game.HasCoverArt ? LoadBitmapSafe(game.CoverArtPath!) : null;
        GameInfoTitleText.Text = !string.IsNullOrWhiteSpace(data?.ResolvedTitle) ? data!.ResolvedTitle : game.Title;

        string sub = !string.IsNullOrWhiteSpace(data?.Year)
            ? $"{game.SystemShortName}  •  {data.Year}"
            : game.SystemName;
        GameInfoSubText.Text = sub;

        string? devPub = !string.IsNullOrWhiteSpace(data?.Developer) && !string.IsNullOrWhiteSpace(data?.Publisher)
            ? (data.Developer.Equals(data.Publisher, StringComparison.OrdinalIgnoreCase)
                ? data.Developer
                : $"{data.Developer} • {data.Publisher}")
            : data?.Developer ?? data?.Publisher;
        GameInfoDevText.Text = devPub ?? "";
        GameInfoDevText.Visibility = string.IsNullOrWhiteSpace(devPub) ? Visibility.Collapsed : Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(data?.Genre))
        {
            GameInfoGenreText.Text = data.Genre!;
            GameInfoGenreBadge.Visibility = Visibility.Visible;
        }
        else
        {
            GameInfoGenreBadge.Visibility = Visibility.Collapsed;
        }

        string? externalUrl = data?.WikipediaUrl ?? data?.ReferenceUrl;
        if (!string.IsNullOrWhiteSpace(externalUrl))
        {
            GameInfoWikiBtn.Visibility = Visibility.Visible;
            GameInfoWikiBtn.ToolTip = Uri.TryCreate(externalUrl, UriKind.Absolute, out var uri)
                ? $"Apri scheda web ({uri.Host})"
                : "Apri scheda web / fonte online";
        }
        else
        {
            GameInfoWikiBtn.Visibility = Visibility.Collapsed;
        }

        // Screenshots preview strip inside side panel
        var validShots = data?.Screenshots.Where(s => s.Exists).ToList() ?? new List<GameInfoScreenshot>();
        _lightboxShots = validShots;
        GameInfoScreenshotsPanel.Children.Clear();

        if (validShots.Count > 0)
        {
            GameInfoScreenshotsSection.Visibility = Visibility.Visible;
            for (int i = 0; i < validShots.Count; i++)
            {
                int idx = i;
                var shot = validShots[i];
                var thumbCard = new Border
                {
                    Width = 172,
                    Margin = new Thickness(0, 0, 8, 8),
                    Background = new SolidColorBrush(Color.FromRgb(23, 25, 32)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(48, 53, 66)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(5),
                    Cursor = Cursors.Hand
                };
                var sp = new StackPanel();
                var holder = new Border
                {
                    Height = 104,
                    CornerRadius = new CornerRadius(4),
                    Background = Brushes.Black,
                    ClipToBounds = true
                };
                holder.Child = new Image
                {
                    Source = LoadBitmapSafe(shot.LocalPath, 260),
                    Stretch = Stretch.Uniform
                };
                sp.Children.Add(holder);
                sp.Children.Add(new TextBlock
                {
                    Text = shot.Label,
                    FontSize = 10.5,
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 5, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                thumbCard.Child = sp;

                thumbCard.MouseEnter += (_, _) => thumbCard.BorderBrush = (Brush)FindResource("AccentBlueBrush");
                thumbCard.MouseLeave += (_, _) => thumbCard.BorderBrush = new SolidColorBrush(Color.FromRgb(48, 53, 66));
                thumbCard.MouseLeftButtonDown += (_, _) => OpenLightbox(idx);
                GameInfoScreenshotsPanel.Children.Add(thumbCard);
            }
        }
        else
        {
            GameInfoScreenshotsSection.Visibility = Visibility.Collapsed;
        }

        GameInfoStatusText.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(data?.Overview))
        {
            GameInfoOverviewText.Text = data!.Overview!;
            GameInfoOverviewText.Foreground = new SolidColorBrush(Color.FromRgb(212, 217, 228));
        }
        else if (data == null)
        {
            GameInfoOverviewText.Text = "Caricamento descrizione in corso...";
            GameInfoOverviewText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        }
        else
        {
            GameInfoOverviewText.Text = "Nessuna descrizione disponibile online per questo titolo.";
            GameInfoOverviewText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        }

        if (!string.IsNullOrWhiteSpace(data?.History))
        {
            GameInfoHistoryTitle.Visibility = Visibility.Visible;
            GameInfoHistoryText.Text = data!.History!;
            GameInfoHistoryText.Visibility = Visibility.Visible;
        }
        else
        {
            GameInfoHistoryTitle.Visibility = Visibility.Collapsed;
            GameInfoHistoryText.Text = "";
            GameInfoHistoryText.Visibility = Visibility.Collapsed;
        }

        GameInfoPlayersText.Text = !string.IsNullOrWhiteSpace(data?.Players)
            ? $"Giocatori: {data.Players}"
            : (!string.IsNullOrWhiteSpace(data?.Crc32 ?? game.Crc32) ? $"CRC32: {data?.Crc32 ?? game.Crc32}" : "");
        GameInfoStatsText.Text = game.TotalPlaySeconds > 0
            ? $"Partite: {game.PlayCount}  •  Tempo: {game.PlayTimeDisplay}"
            : $"Partite: {game.PlayCount}";
        GameInfoSourcesText.Text = data is { Sources.Count: > 0 }
            ? $"Fonti: {string.Join(", ", data.Sources)}"
            : "Fonti: Libreria locale";

        UpdateInspectorExtraButtons(game);
    }

    private void UpdateInspectorExtraButtons(GameEntry game)
    {
        GameInfoFavBtn.Content = game.IsFavorite ? "★" : "☆";
        GameInfoFavBtn.Foreground = game.IsFavorite
            ? new SolidColorBrush(Color.FromRgb(245, 197, 66))
            : (Brush)FindResource("TextPrimaryBrush");

        string? manual = App.Library.FindOrDiscoverManual(game);
        GameInfoManualBtn.Content = !string.IsNullOrEmpty(manual) ? "📖  Apri manuale PDF" : "📖  Associa manuale PDF...";
        GameInfoManualBtn.ToolTip = !string.IsNullOrEmpty(manual) ? manual : "Seleziona un file PDF da associare a questo gioco";
    }

    private void ToggleFavorite(GameEntry game)
    {
        game.IsFavorite = !game.IsFavorite;
        App.Library.Save();
        if (_inspectedGame?.Id == game.Id)
            UpdateInspectorExtraButtons(game);
        if (_currentNavMode == "favorites")
            RefreshCurrentView();
    }

    private void PromptAttachManual(GameEntry game)
    {
        var dlg = new OpenFileDialog
        {
            Title = $"Seleziona manuale PDF per {game.Title}",
            Filter = "Documenti PDF|*.pdf"
        };
        if (dlg.ShowDialog(this) == true)
        {
            App.Library.AttachManual(game, dlg.FileName);
            if (_inspectedGame?.Id == game.Id)
                UpdateInspectorExtraButtons(game);
        }
    }

    private void CloseGameInfoPanel()
    {
        _infoCts?.Cancel();
        _infoCts?.Dispose();
        _infoCts = null;

        _inspectedGame = null;
        _inspectedGameData = null;
        GameInfoLoadingBar.Visibility = Visibility.Collapsed;
        GameInfoPanel.Visibility = Visibility.Collapsed;
        GameInfoHairline.Visibility = Visibility.Collapsed;
        UpdateInspectedCardHighlights();
    }

    private void UpdateInspectedCardHighlights()
    {
        foreach (var (gameId, entry) in _cardArtMap)
        {
            bool active = _inspectedGame?.Id == gameId;
            Panel.SetZIndex(entry.card, active ? 10 : 0);
            entry.artBox.BorderBrush = active ? CardActiveBorderBrush : CardDefaultBorderBrush;
            entry.artBox.BorderThickness = new Thickness(active ? 2.5 : 1.0);
            entry.artBox.Effect = active ? CardActiveGlowEffect : CardDefaultShadowEffect;
            entry.infoBtn.BorderBrush = active ? CardInfoBorderActiveBrush : CardInfoBorderDefaultBrush;
            entry.infoBtn.BorderThickness = new Thickness(active ? 1.5 : 1.0);
            if (IsShelfViewMode)
            {
                bool ht = IsHighTechShelf;
                entry.titleBlock.Foreground = ht
                    ? (active ? TechPlaqueTextActiveBrush : TechPlaqueTextBrush)
                    : (active ? ShelfPlaqueTextActiveBrush : ShelfPlaqueTextBrush);
                if (entry.titleBlock.Parent is Controls.ShelfPlaqueBorder sp)
                {
                    sp.IsHighTech = ht;
                    sp.IsActive = active;
                }
            }
            else
                entry.titleBlock.Foreground = active ? CardTitleActiveBrush : CardTitleDefaultBrush;
            entry.titleBlock.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;

            double targetScale = active ? 1.06 : 1.0;
            var anim = new DoubleAnimation(targetScale, TimeSpan.FromMilliseconds(active ? 180 : 150))
            {
                EasingFunction = HoverEaseOut
            };
            entry.artScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim, HandoffBehavior.SnapshotAndReplace);
            entry.artScale.BeginAnimation(ScaleTransform.ScaleYProperty, anim, HandoffBehavior.SnapshotAndReplace);

            if (!entry.artBox.IsMouseOver)
            {
                entry.innerGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(active ? 0.85 : 0.0, TimeSpan.FromMilliseconds(160))
                {
                    EasingFunction = HoverEaseOut
                }, HandoffBehavior.SnapshotAndReplace);
            }
        }
    }

    private async void GameInfoPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_inspectedGame != null)
            await LaunchGameAsync(_inspectedGame);
    }

    private void GameInfoFav_Click(object sender, RoutedEventArgs e)
    {
        if (_inspectedGame != null)
            ToggleFavorite(_inspectedGame);
    }

    private void GameInfoManual_Click(object sender, RoutedEventArgs e)
    {
        if (_inspectedGame == null) return;
        string? manual = App.Library.FindOrDiscoverManual(_inspectedGame);
        if (!string.IsNullOrEmpty(manual))
            Process.Start(new ProcessStartInfo(manual) { UseShellExecute = true });
        else
            PromptAttachManual(_inspectedGame);
    }

    private async void GameInfoRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_inspectedGame != null)
            await ShowGameInfoAsync(_inspectedGame, forceRefresh: true);
    }

    private void GameInfoWiki_Click(object sender, RoutedEventArgs e)
    {
        string? url = _inspectedGameData?.WikipediaUrl ?? _inspectedGameData?.ReferenceUrl;
        if (!string.IsNullOrWhiteSpace(url))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void CloseGameInfo_Click(object sender, RoutedEventArgs e) => CloseGameInfoPanel();

    private void GameInfoPanel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (GameInfoScrollViewer.ScrollableHeight <= 0)
            return;

        Point pos = e.GetPosition(GameInfoScrollViewer);
        if (pos.X < 0 || pos.Y < 0 || pos.X > GameInfoScrollViewer.ActualWidth || pos.Y > GameInfoScrollViewer.ActualHeight)
            return;

        double nextOffset = Math.Clamp(
            GameInfoScrollViewer.VerticalOffset - e.Delta * 0.65,
            0.0,
            GameInfoScrollViewer.ScrollableHeight);
        GameInfoScrollViewer.ScrollToVerticalOffset(nextOffset);
        e.Handled = true;
    }

    private void ExpandGameInfo_Click(object sender, RoutedEventArgs e)
    {
        if (_inspectedGame == null) return;
        var win = new GameInfoWindow(_inspectedGame, _inspectedGameData, _currentDisplayedGames)
        {
            Owner = this
        };
        win.PlayRequested += async g => await LaunchGameAsync(g);
        win.InfoUpdated += (g, updatedData) =>
        {
            if (_inspectedGame?.Id == g.Id)
            {
                _inspectedGameData = updatedData;
                RenderGameInfoPanel(g, updatedData);
            }
        };
        win.ShowDialog();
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
        ScreenshotLightboxOverlay.Visibility = Visibility.Visible;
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

    private void LightboxClose_Click(object sender, RoutedEventArgs e) => ScreenshotLightboxOverlay.Visibility = Visibility.Collapsed;
    private void LightboxBackdrop_Click(object sender, MouseButtonEventArgs e) => ScreenshotLightboxOverlay.Visibility = Visibility.Collapsed;
    private void LightboxCard_StopPropagation(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (GameCanvas.Visibility == Visibility.Visible)
            return;

        if (ScreenshotLightboxOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                ScreenshotLightboxOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
            else if (e.Key == Key.Left)
            {
                LightboxPrev_Click(sender, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.Right)
            {
                LightboxNext_Click(sender, new RoutedEventArgs());
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape && GameInfoPanel.Visibility == Visibility.Visible)
        {
            CloseGameInfoPanel();
            e.Handled = true;
        }
    }

    private const int BitmapLruCapacity = 240;
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapImage Bmp)>> _bitmapLruMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<(string Key, BitmapImage Bmp)> _bitmapLruList = new();
    private static readonly object _bitmapLruLock = new();

    private static void EvictBitmapLruForPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string prefix = path + "|";
        lock (_bitmapLruLock)
        {
            var toRemove = _bitmapLruMap.Keys
                .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var k in toRemove)
            {
                if (_bitmapLruMap.TryGetValue(k, out var node))
                {
                    _bitmapLruList.Remove(node);
                    _bitmapLruMap.Remove(k);
                }
            }
        }
    }

    private static BitmapImage? LoadBitmapSafe(string path, int maxDecodeWidth = 0)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;

            long writeTicks = File.GetLastWriteTimeUtc(path).Ticks;
            string cacheKey = $"{path}|{maxDecodeWidth}|{writeTicks}";

            if (maxDecodeWidth > 0)
            {
                lock (_bitmapLruLock)
                {
                    if (_bitmapLruMap.TryGetValue(cacheKey, out var node))
                    {
                        _bitmapLruList.Remove(node);
                        _bitmapLruList.AddFirst(node);
                        return node.Value.Bmp;
                    }
                }
            }

            int decodeWidth = 0;
            if (maxDecodeWidth > 0)
            {
                try
                {
                    using var probeStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    var decoder = BitmapDecoder.Create(probeStream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    if (decoder.Frames.Count > 0 && decoder.Frames[0].PixelWidth > maxDecodeWidth)
                        decodeWidth = maxDecodeWidth;
                }
                catch { }
            }

            using var imgStream = new MemoryStream(File.ReadAllBytes(path));
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0)
                bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = imgStream;
            bmp.EndInit();
            bmp.Freeze();

            if (maxDecodeWidth > 0)
            {
                lock (_bitmapLruLock)
                {
                    if (!_bitmapLruMap.ContainsKey(cacheKey))
                    {
                        var node = new LinkedListNode<(string, BitmapImage)>((cacheKey, bmp));
                        _bitmapLruList.AddFirst(node);
                        _bitmapLruMap[cacheKey] = node;
                        while (_bitmapLruList.Count > BitmapLruCapacity)
                        {
                            var last = _bitmapLruList.Last!;
                            _bitmapLruMap.Remove(last.Value.Key);
                            _bitmapLruList.RemoveLast();
                        }
                    }
                }
            }

            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
