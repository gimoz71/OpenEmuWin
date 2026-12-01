using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenEmuWin.Core;
using OpenEmuWin.Models;
using OpenEmuWin.Shaders;

namespace OpenEmuWin.Controls;

public partial class GameCanvasView : UserControl
{
    private const string PauseGlyphData = "M 3,2 H 6.5 V 14 H 3 Z M 9.5,2 H 13 V 14 H 9.5 Z";
    private const string PlayGlyphData = "M 4,2 L 13.5,8 L 4,14 Z";

    private readonly LibretroHost _host = new();
    private WriteableBitmap?[] _bitmapRing = new WriteableBitmap?[3];
    private int _bitmapRingIndex;
    private WriteableBitmap? _bitmap;
    private double _bitmapAspect;
    private RetroShaderEffect? _activeShader;
    private GameEntry? _currentGame;
    private ConsoleSystem? _currentSystem;
    private bool _muted;
    private bool _hudHovered;
    private bool _hudVisible = true;
    private VideoFilterMode _currentFilter;
    private VectorDisplayStyle _currentVectorStyle;

    private readonly object _presentLock = new();
    private byte[] _pendingBgra = Array.Empty<byte>();
    private byte[] _uiBgra = Array.Empty<byte>();
    private int _pendingWidth;
    private int _pendingHeight;
    private int _framePending;

    private readonly DispatcherTimer _hudHideTimer;
    private readonly DispatcherTimer _fpsTimer;
    private readonly DispatcherTimer _toastTimer;

    public event Action? StopRequested;
    public event Action? FullscreenToggleRequested;
    public event Action<string>? OpenControlsRequested;

    private bool IsAnyPopupOpen =>
        SavePopup.Visibility == Visibility.Visible ||
        LoadPopup.Visibility == Visibility.Visible ||
        FilterPopup.Visibility == Visibility.Visible;

    public GameCanvasView()
    {
        InitializeComponent();

        _host.FrameReady += OnHostFrameReady;
        _host.CoreMessage += msg => Dispatcher.BeginInvoke(() => ShowToast(msg));

        _hudHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _hudHideTimer.Tick += (_, _) =>
        {
            if (!_hudHovered && !_host.IsPaused && !IsAnyPopupOpen)
                SetHudVisibility(false);
            _hudHideTimer.Stop();
        };

        _fpsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _fpsTimer.Tick += (_, _) =>
        {
            if (_host.IsRunning)
                FpsText.Text = $"{_host.CurrentFps:0} FPS";
        };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        _toastTimer.Tick += (_, _) =>
        {
            ToastBorder.Visibility = Visibility.Collapsed;
            _toastTimer.Stop();
        };
    }

    public async Task<EmulatorCoreInfo> StartWithFallbackAsync(
        GameEntry game,
        ConsoleSystem system,
        CoreManager cores,
        EmulatorCoreInfo primaryCore,
        string primaryCoreDll,
        string? initialSaveStatePath = null,
        Action<string>? onStatus = null)
    {
        try
        {
            await StartGameAsync(game, system, primaryCoreDll, initialSaveStatePath, primaryCore.CoreOptions);
            return primaryCore;
        }
        catch (Exception primaryEx)
        {
            if (system.AvailableCores.Count <= 1)
                throw;

            var fallbacks = system.AvailableCores
                .Where(c => !string.Equals(c.Id, primaryCore.Id, StringComparison.OrdinalIgnoreCase) && cores.IsCoreInstalled(c))
                .OrderBy(c => c.Id == "fbneo" ? 0 : (c.Id == "mame2003_plus" ? 1 : 2))
                .ToList();

            if (fallbacks.Count == 0)
                throw;

            foreach (var fallback in fallbacks)
            {
                StopGame();
                onStatus?.Invoke($"Tentativo automatico con {fallback.Name}...");
                try
                {
                    await StartGameAsync(game, system, cores.GetCoreDllPath(fallback), initialSaveStatePath, fallback.CoreOptions);
                    return fallback;
                }
                catch
                {
                    StopGame();
                }
            }

            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primaryEx).Throw();
            return primaryCore;
        }
    }

    public async Task StartGameAsync(
        GameEntry game,
        ConsoleSystem system,
        string coreDllPath,
        string? initialSaveStatePath = null,
        IReadOnlyDictionary<string, string>? coreOptions = null)
    {
        _currentGame = game;
        _currentSystem = system;
        _currentFilter = App.Library.Settings.GetVideoFilterFor(system);
        _currentVectorStyle = App.Library.Settings.VectorStyle;

        OverlayGameTitle.Text = game.Title;
        OverlaySystemBadge.Text = system.ShortName;
        VolumeSlider.Value = App.Library.Settings.Volume;
        CloseAllPopups();
        UpdateFilterVisuals();

        var inputProfile = App.Library.Settings.GetControlsFor(system.Id);
        string sramPath = App.Library.GetSramPath(game);
        string biosDir = App.Library.SystemBiosDir;
        string savesDir = App.Library.BatterySavesDir;
        double volume = App.Library.Settings.Volume;
        var filter = _currentFilter;
        var options = coreOptions ?? system.CoreOptions;

        bool isArcade = system.Id == "arcade";
        bool isFbneo = Path.GetFileName(coreDllPath).Contains("fbneo", StringComparison.OrdinalIgnoreCase);
        _host.EnableArcadeKeyboardNavigation = isArcade && !isFbneo;
        ArcadeMenuBtn.Visibility = isArcade ? Visibility.Visible : Visibility.Collapsed;
        ArcadeMenuLabel.Text = isFbneo ? "Service" : "MAME";
        ArcadeMenuBtn.ToolTip = isFbneo
            ? "Apri menu diagnostico / Soft DIPs (F2)"
            : "Apri menu configurazione MAME (F2) • Service/Test (F3)";

        var ownerWin = Window.GetWindow(this);
        SyncWindowFocusState(ownerWin, ownerWin?.IsActive ?? true);

        bool loadedState = false;
        await Task.Run(() =>
        {
            _host.LoadAndStart(
                coreDllPath,
                game.RomPath,
                biosDir,
                savesDir,
                sramPath,
                inputProfile,
                volume,
                filter,
                options);

            if (!string.IsNullOrEmpty(initialSaveStatePath))
                loadedState = _host.LoadState(initialSaveStatePath);
        });

        if (loadedState)
            ShowToast("Stato caricato");

        game.LastPlayed = DateTime.Now;
        game.PlayCount++;
        App.Library.RecordPlayedGame(game);
        App.Library.Save();

        UpdatePauseVisuals(false);
        _fpsTimer.Start();
        SetHudVisibility(true);
        _hudHideTimer.Stop();
        _hudHideTimer.Start();

        RestoreFocus();
    }

    public void RestoreFocus()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (NamedSaveBox.IsKeyboardFocusWithin)
                return;
            Focus();
            Keyboard.Focus(this);
        });
    }

    public void SetInputEnabled(bool enabled) => _host.SetInputEnabled(enabled);

    public void SyncWindowFocusState(Window? owner, bool isActive)
    {
        IntPtr hwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
        _host.SetOwnerWindowHandle(hwnd);
        _host.SetInputEnabled(isActive);
    }

    public void ClearInputState() => _host.ClearKeys();

    private void GameViewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!NamedSaveBox.IsKeyboardFocusWithin)
            RestoreFocus();
    }

    private void UserControl_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Avoid stuck keys when alt-tabbing or opening modal preferences
        if (!IsKeyboardFocusWithin)
            _host.ClearKeys();
    }

    public void StopGame()
    {
        _fpsTimer.Stop();
        _hudHideTimer.Stop();
        CloseAllPopups();

        if (_host.IsRunning && _currentGame != null && App.Library.Settings.AutoSaveOnExit)
        {
            _host.SaveSram();
        }

        _host.Stop();
        _host.SetVectorPersistence(false);
        ArcadeMenuBtn.Visibility = Visibility.Collapsed;
        Interlocked.Exchange(ref _framePending, 0);
        _bitmapRing = new WriteableBitmap?[3];
        _bitmapRingIndex = 0;
        _bitmap = null;
        _bitmapAspect = 0;
        GameImage.Source = null;
        GameImage.Effect = null;
        _activeShader = null;
        _currentGame = null;
        _currentSystem = null;
    }

    public void RefreshInputProfile()
    {
        if (_currentSystem != null)
            _host.SetInputProfile(App.Library.Settings.GetControlsFor(_currentSystem.Id));
    }

    public void RefreshVideoFilter()
    {
        _currentFilter = App.Library.Settings.GetVideoFilterFor(_currentSystem);
        _currentVectorStyle = App.Library.Settings.VectorStyle;
        _host.SetVideoFilter(_currentFilter);
        UpdateFilterVisuals();
    }

    private void OnHostFrameReady(byte[] bgra, int width, int height)
    {
        int frameBytes = width * height * 4;
        if (frameBytes <= 0 || bgra.Length < frameBytes) return;

        lock (_presentLock)
        {
            if (_pendingBgra.Length < frameBytes)
                _pendingBgra = new byte[frameBytes];
            Buffer.BlockCopy(bgra, 0, _pendingBgra, 0, frameBytes);
            _pendingWidth = width;
            _pendingHeight = height;
        }

        if (Interlocked.Exchange(ref _framePending, 1) == 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Render, PresentPendingFrame);
    }

    private void PresentPendingFrame()
    {
        Interlocked.Exchange(ref _framePending, 0);
        if (!_host.IsRunning) return;

        int width, height;
        lock (_presentLock)
        {
            width = _pendingWidth;
            height = _pendingHeight;
            if (width <= 0 || height <= 0) return;
            (_uiBgra, _pendingBgra) = (_pendingBgra, _uiBgra);
        }

        double rawAspect = (double)width / height;
        double targetAspect = _host.AspectRatio > 0.2 && _host.AspectRatio < 4.0
            ? _host.AspectRatio
            : rawAspect;

        if (_bitmap == null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height ||
            Math.Abs(_bitmapAspect - targetAspect) > 0.02)
        {
            double dpiY = Math.Clamp(96.0 * (targetAspect / rawAspect), 24.0, 384.0);
            for (int i = 0; i < _bitmapRing.Length; i++)
                _bitmapRing[i] = new WriteableBitmap(width, height, 96.0, dpiY, PixelFormats.Bgra32, null);
            _bitmapRingIndex = 0;
            _bitmap = _bitmapRing[0];
            _bitmapAspect = targetAspect;
            GameImage.Source = _bitmap;
            SyncShaderSizes();
        }

        int slot1 = (_bitmapRingIndex + 1) % _bitmapRing.Length;
        int slot2 = (_bitmapRingIndex + 2) % _bitmapRing.Length;
        int chosenSlot = slot1;
        WriteableBitmap wb = _bitmapRing[slot1]!;

        bool locked = wb.TryLock(new Duration(TimeSpan.Zero));
        if (!locked)
        {
            chosenSlot = slot2;
            wb = _bitmapRing[slot2]!;
            locked = wb.TryLock(new Duration(TimeSpan.Zero));
        }
        if (!locked)
        {
            chosenSlot = slot1;
            wb = _bitmapRing[slot1]!;
            wb.Lock();
        }

        try
        {
            int srcStride = width * 4;
            int dstStride = wb.BackBufferStride;
            int totalBytes = srcStride * height;
            if (dstStride == srcStride)
            {
                Marshal.Copy(_uiBgra, 0, wb.BackBuffer, totalBytes);
            }
            else
            {
                IntPtr dst = wb.BackBuffer;
                for (int y = 0; y < height; y++)
                    Marshal.Copy(_uiBgra, y * srcStride, IntPtr.Add(dst, y * dstStride), srcStride);
            }
            wb.AddDirtyRect(new Int32Rect(0, 0, width, height));
        }
        finally
        {
            wb.Unlock();
        }

        _bitmapRingIndex = chosenSlot;
        _bitmap = wb;
        GameImage.Source = wb;
    }

    private void GameImage_SizeChanged(object sender, SizeChangedEventArgs e) => SyncShaderSizes();

    private void SyncShaderSizes()
    {
        if (_activeShader == null) return;
        double srcW = _bitmap?.PixelWidth > 0 ? _bitmap.PixelWidth : 256;
        double srcH = _bitmap?.PixelHeight > 0 ? _bitmap.PixelHeight : 224;
        double outW = GameImage.ActualWidth > 1 ? GameImage.ActualWidth : Math.Max(ActualWidth, 800);
        double outH = GameImage.ActualHeight > 1 ? GameImage.ActualHeight : Math.Max(ActualHeight, 600);
        _activeShader.SourceSize = new Point(srcW, srcH);
        _activeShader.OutputSize = new Point(outW, outH);
    }

    private void ShowToast(string message, bool isError = false)
    {
        ToastText.Text = message;
        ToastBorder.BorderBrush = new SolidColorBrush(isError ? Color.FromRgb(235, 90, 90) : Color.FromRgb(75, 135, 220));
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void SetHudVisibility(bool visible)
    {
        if (_hudVisible == visible) return;
        _hudVisible = visible;

        var anim = new DoubleAnimation(visible ? 1.0 : 0.0, TimeSpan.FromMilliseconds(200));
        HudBar.BeginAnimation(OpacityProperty, anim);
        TopOverlay.BeginAnimation(OpacityProperty, anim);
        HudBar.IsHitTestVisible = visible;
    }

    private void UserControl_MouseMove(object sender, MouseEventArgs e)
    {
        SetHudVisibility(true);
        _hudHideTimer.Stop();
        _hudHideTimer.Start();
    }

    private void HudBar_MouseEnter(object sender, MouseEventArgs e) => _hudHovered = true;

    private void HudBar_MouseLeave(object sender, MouseEventArgs e)
    {
        _hudHovered = false;
        _hudHideTimer.Stop();
        _hudHideTimer.Start();
    }

    private void CloseAllPopups()
    {
        SavePopup.Visibility = Visibility.Collapsed;
        LoadPopup.Visibility = Visibility.Collapsed;
        FilterPopup.Visibility = Visibility.Collapsed;
        PopupBackdrop.Visibility = Visibility.Collapsed;
    }

    private void PopupBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        CloseAllPopups();
        RestoreFocus();
    }

    private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Don't steal keystrokes when typing a named save state
        if (NamedSaveBox.IsKeyboardFocusWithin)
        {
            if (key == Key.Escape)
            {
                CloseAllPopups();
                e.Handled = true;
                Focus();
            }
            return;
        }

        if (key == Key.F5)
        {
            PerformQuickSave();
            e.Handled = true;
            return;
        }
        if (key == Key.F2 && _currentSystem?.Id == "arcade")
        {
            TriggerArcadeConfigMenu();
            e.Handled = true;
            return;
        }
        if (key == Key.F3 && _currentSystem?.Id == "arcade")
        {
            TriggerArcadeServiceMode();
            e.Handled = true;
            return;
        }
        if (key == Key.F7)
        {
            PerformQuickLoadLatest();
            e.Handled = true;
            return;
        }
        if (key == Key.F11)
        {
            FullscreenToggleRequested?.Invoke();
            e.Handled = true;
            return;
        }
        if (key == Key.F12)
        {
            Screenshot_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if ((key == Key.P && (Keyboard.Modifiers & ModifierKeys.Control) != 0) || key == Key.Pause)
        {
            Pause_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (key == Key.Space && _host.IsPaused)
        {
            Pause_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (key == Key.Tab)
        {
            _host.SetFastForward(true);
            e.Handled = true;
            return;
        }
        if (key == Key.Escape)
        {
            if (IsAnyPopupOpen)
            {
                CloseAllPopups();
                Focus();
            }
            else
            {
                Stop_Click(this, new RoutedEventArgs());
            }
            e.Handled = true;
            return;
        }

        _host.SetKeyState(key, true);
        if (ShouldSwallowGameKey(key))
            e.Handled = true;
    }

    private void UserControl_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (NamedSaveBox.IsKeyboardFocusWithin) return;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab)
        {
            _host.SetFastForward(false);
            e.Handled = true;
            return;
        }
        _host.SetKeyState(key, false);
        if (ShouldSwallowGameKey(key))
            e.Handled = true;
    }

    private bool ShouldSwallowGameKey(Key key)
    {
        if (key is Key.Enter or Key.Return or Key.Space or Key.Up or Key.Down or Key.Left or Key.Right or Key.Tab)
            return true;
        if (_currentSystem != null &&
            App.Library.Settings.GetControlsFor(_currentSystem.Id).KeyboardMap.ContainsValue(key))
            return true;
        return false;
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        StopGame();
        StopRequested?.Invoke();
    }

    private void UpdatePauseVisuals(bool paused)
    {
        PauseIconPath.Data = Geometry.Parse(paused ? PlayGlyphData : PauseGlyphData);
        PauseLabel.Text = paused ? "Riprendi" : "Pausa";
        PauseOverlay.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        bool next = !_host.IsPaused;
        _host.SetPaused(next);
        UpdatePauseVisuals(next);
        ShowToast(next ? "Gioco in pausa" : "Gioco ripreso");
        Focus();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        _host.Reset();
        ShowToast("Console riavviata");
        Focus();
    }

    // -------------------------------------------------------------------------
    // Save / Load States (with OpenEmu-style HUD Popups)
    // -------------------------------------------------------------------------

    private void SaveStateMenu_Click(object sender, RoutedEventArgs e)
    {
        bool wasOpen = SavePopup.Visibility == Visibility.Visible;
        CloseAllPopups();
        if (wasOpen) { Focus(); return; }

        NamedSaveBox.Text = $"Salvataggio {DateTime.Now:HH:mm}";
        PopupBackdrop.Visibility = Visibility.Visible;
        SavePopup.Visibility = Visibility.Visible;
        SetHudVisibility(true);
    }

    private void QuickSavePopup_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        PerformQuickSave();
    }

    private void NamedSaveConfirm_Click(object sender, RoutedEventArgs e)
    {
        string name = string.IsNullOrWhiteSpace(NamedSaveBox.Text)
            ? $"Stato {DateTime.Now:HH:mm:ss}"
            : NamedSaveBox.Text.Trim();
        CloseAllPopups();
        PerformQuickSave(name);
    }

    private void NamedSaveBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NamedSaveConfirm_Click(sender, e);
            e.Handled = true;
        }
    }

    private void PerformQuickSave(string? customName = null)
    {
        if (_currentGame == null) return;

        var (id, statePath) = App.Library.PrepareSaveStatePaths(_currentGame);
        if (!_host.SaveState(statePath, out string? error))
        {
            ShowToast(error ?? "Salvataggio stato non supportato dal core", isError: true);
            Focus();
            return;
        }

        string label = customName ?? $"Stato {DateTime.Now:HH:mm:ss}";
        var frame = _host.CaptureCurrentFrame();
        App.Library.CommitSaveStateRecord(_currentGame, id, statePath, label, frame);
        ShowToast($"✓ Stato salvato: {label}");
        Focus();
    }

    private void LoadStateMenu_Click(object sender, RoutedEventArgs e)
    {
        bool wasOpen = LoadPopup.Visibility == Visibility.Visible;
        CloseAllPopups();
        if (wasOpen) { Focus(); return; }

        PopulateLoadStatesList();
        PopupBackdrop.Visibility = Visibility.Visible;
        LoadPopup.Visibility = Visibility.Visible;
        SetHudVisibility(true);
    }

    private void PopulateLoadStatesList()
    {
        LoadStatesListPanel.Children.Clear();
        if (_currentGame == null) return;

        var states = App.Library.SaveStates
            .Where(s => s.GameId == _currentGame.Id && File.Exists(s.StatePath))
            .OrderByDescending(s => s.CreatedAt)
            .ToList();

        if (states.Count == 0)
        {
            LoadStatesListPanel.Children.Add(new TextBlock
            {
                Text = "Nessuno stato salvato per questo gioco.\nPremi Salva o F5 per crearne uno.",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(150, 156, 170)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 10, 4, 10)
            });
            return;
        }

        foreach (var state in states)
        {
            var btn = new Button
            {
                Focusable = false,
                Background = new SolidColorBrush(Color.FromRgb(38, 41, 50)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(58, 63, 77)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 3, 0, 3),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Cursor = Cursors.Hand
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var thumbBorder = new Border
            {
                Width = 52,
                Height = 38,
                CornerRadius = new CornerRadius(4),
                Background = Brushes.Black,
                ClipToBounds = true
            };
            if (!string.IsNullOrEmpty(state.ThumbnailPath) && File.Exists(state.ThumbnailPath))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(state.ThumbnailPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                thumbBorder.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
            }

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            info.Children.Add(new TextBlock
            {
                Text = state.Name,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(236, 238, 244)),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            info.Children.Add(new TextBlock
            {
                Text = state.CreatedAtDisplay,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(145, 151, 166))
            });

            Grid.SetColumn(thumbBorder, 0);
            Grid.SetColumn(info, 1);
            grid.Children.Add(thumbBorder);
            grid.Children.Add(info);
            btn.Content = grid;

            var captured = state;
            btn.Click += (_, _) =>
            {
                CloseAllPopups();
                PerformLoadState(captured);
            };
            LoadStatesListPanel.Children.Add(btn);
        }
    }

    private void QuickLoadPopup_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        PerformQuickLoadLatest();
    }

    private void PerformQuickLoadLatest()
    {
        if (_currentGame == null) return;
        var latest = App.Library.SaveStates
            .Where(s => s.GameId == _currentGame.Id && File.Exists(s.StatePath))
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefault();

        if (latest == null)
        {
            ShowToast("Nessuno stato salvato per questo gioco", isError: true);
            Focus();
            return;
        }
        PerformLoadState(latest);
    }

    private void PerformLoadState(SaveStateEntry state)
    {
        if (_host.LoadState(state.StatePath))
            ShowToast($"✓ Caricato: {state.Name}");
        else
            ShowToast("Errore nel caricamento dello stato", isError: true);
        Focus();
    }

    // -------------------------------------------------------------------------
    // Screenshot, Fast Forward, Video Filter / Shader Popup
    // -------------------------------------------------------------------------

    private void Screenshot_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        if (_currentGame == null) return;
        var frame = _host.CaptureCurrentFrame();
        var shot = App.Library.SaveScreenshot(_currentGame, frame);
        ShowToast(shot != null ? "✓ Screenshot salvato in Libreria" : "Impossibile catturare screenshot", isError: shot == null);
        Focus();
    }

    private void FastForward_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        bool next = !_host.IsFastForward;
        _host.SetFastForward(next);
        FastForwardBtn.Background = next
            ? new SolidColorBrush(Color.FromRgb(30, 120, 240))
            : Brushes.Transparent;
        ShowToast(next ? "Velocità 2.5x attiva" : "Velocità normale");
        Focus();
    }

    private void FilterMenu_Click(object sender, RoutedEventArgs e)
    {
        bool wasOpen = FilterPopup.Visibility == Visibility.Visible;
        CloseAllPopups();
        if (wasOpen) { Focus(); return; }

        PopulateFilterMenu();
        PopupBackdrop.Visibility = Visibility.Visible;
        FilterPopup.Visibility = Visibility.Visible;
        SetHudVisibility(true);
    }

    private void PopulateFilterMenu()
    {
        // Keep header at index 0
        while (FilterOptionsPanel.Children.Count > 1)
            FilterOptionsPanel.Children.RemoveAt(1);

        if (_currentSystem?.IsVectorDisplay == true)
        {
            var vecOptions = new (VectorDisplayStyle style, string title, string subtitle)[]
            {
                (VectorDisplayStyle.VectorCrtP4,    "Vector CRT (Originale P4)", "Bloom elettronico + persistenza fosfori + curvatura"),
                (VectorDisplayStyle.VectorCrtGreen, "Vector CRT (Verde)",        "Monitor vettoriale oscilloscopio P31"),
                (VectorDisplayStyle.VectorCrtAmber, "Vector CRT (Ambra)",        "Fosforo vettoriale caldo ambra"),
                (VectorDisplayStyle.VectorClean,    "Vector Nitido",             "Alta risoluzione 3x pura senza effetti")
            };

            foreach (var (style, title, subtitle) in vecOptions)
            {
                bool active = _currentVectorStyle == style;
                var btn = CreateFilterOptionButton(active, title, subtitle);
                var chosen = style;
                btn.Click += (_, _) =>
                {
                    CloseAllPopups();
                    ApplyVectorStyle(chosen);
                };
                FilterOptionsPanel.Children.Add(btn);
            }
            return;
        }

        var options = new (VideoFilterMode mode, string title, string subtitle)[]
        {
            (VideoFilterMode.NearestPixel,   "Pixel Perfetto",     "Scalatura grezza senza sfocature"),
            (VideoFilterMode.SmoothBilinear, "Sharp Bilinear",     "Pixel nitidi anti-sfarfallio (GPU)"),
            (VideoFilterMode.CrtScanlines,   "CRT Trinitron",      "Scanlines Gaussiane + Aperture Grille"),
            (VideoFilterMode.CrtArcade,      "CRT Arcade PVM",     "Slot Mask + Curvatura + Bloom"),
            (VideoFilterMode.LcdGrid,        "LCD Portatile",      "Griglia pixel + subpixel RGB")
        };

        foreach (var (mode, title, subtitle) in options)
        {
            bool active = _currentFilter == mode;
            var btn = CreateFilterOptionButton(active, title, subtitle);
            var chosen = mode;
            btn.Click += (_, _) =>
            {
                CloseAllPopups();
                ApplyVideoFilter(chosen);
            };
            FilterOptionsPanel.Children.Add(btn);
        }
    }

    private static Button CreateFilterOptionButton(bool active, string title, string subtitle)
    {
        var btn = new Button
        {
            Focusable = false,
            Background = active ? new SolidColorBrush(Color.FromRgb(30, 120, 240)) : Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 2, 0, 2),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = active ? $"✓  {title}" : $"    {title}",
            FontSize = 12.5,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Brushes.White
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"    {subtitle}",
            FontSize = 10.5,
            Foreground = active ? new SolidColorBrush(Color.FromRgb(220, 232, 255)) : new SolidColorBrush(Color.FromRgb(145, 151, 166))
        });
        btn.Content = stack;
        return btn;
    }

    private void ApplyVectorStyle(VectorDisplayStyle style)
    {
        _currentVectorStyle = style;
        App.Library.Settings.VectorStyle = style;
        App.Library.Save();
        UpdateFilterVisuals();
        ShowToast($"Display (Vectrex): {FilterLabel.Text}");
        Focus();
    }

    private void ApplyVideoFilter(VideoFilterMode mode)
    {
        _currentFilter = mode;
        if (_currentSystem != null)
            App.Library.Settings.SetVideoFilterFor(_currentSystem.Id, mode);
        else
            App.Library.Settings.VideoFilter = mode;
        App.Library.Save();
        _host.SetVideoFilter(mode);
        UpdateFilterVisuals();
        ShowToast($"Filtro ({_currentSystem?.ShortName ?? "Video"}): {FilterLabel.Text}");
        Focus();
    }

    private void UpdateFilterVisuals()
    {
        GameImage.Stretch = App.Library.Settings.MaintainAspectRatio ? Stretch.Uniform : Stretch.Fill;

        if (_currentSystem?.IsVectorDisplay == true)
        {
            _host.SetVectorPersistence(_currentVectorStyle != VectorDisplayStyle.VectorClean);
            FilterLabel.Text = _currentVectorStyle switch
            {
                VectorDisplayStyle.VectorCrtP4 => "Vector",
                VectorDisplayStyle.VectorCrtGreen => "Verde",
                VectorDisplayStyle.VectorCrtAmber => "Ambra",
                VectorDisplayStyle.VectorClean => "Nitido",
                _ => "Vector"
            };

            RenderOptions.SetBitmapScalingMode(GameImage, BitmapScalingMode.Linear);
            try
            {
                _activeShader = RetroShaderEffect.CreateForVector(_currentVectorStyle);
                GameImage.Effect = _activeShader;
                SyncShaderSizes();
            }
            catch
            {
                _activeShader = null;
                GameImage.Effect = null;
            }
            return;
        }

        _host.SetVectorPersistence(false);

        FilterLabel.Text = _currentFilter switch
        {
            VideoFilterMode.NearestPixel => "Pixel",
            VideoFilterMode.SmoothBilinear => "Sharp",
            VideoFilterMode.CrtScanlines => "CRT",
            VideoFilterMode.CrtArcade => "PVM",
            VideoFilterMode.LcdGrid => "LCD",
            _ => "Pixel"
        };

        // Use linear sampling for GPU shaders that evaluate sub-texel distances/bloom cleanly, NearestNeighbor for raw Pixel
        RenderOptions.SetBitmapScalingMode(GameImage,
            _currentFilter == VideoFilterMode.NearestPixel ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Linear);

        try
        {
            _activeShader = RetroShaderEffect.CreateForMode(_currentFilter);
            GameImage.Effect = _activeShader;
            SyncShaderSizes();
        }
        catch
        {
            _activeShader = null;
            GameImage.Effect = null;
        }
    }

    private void Controls_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        if (_currentSystem != null)
            OpenControlsRequested?.Invoke(_currentSystem.Id);
    }

    private void ArcadeMenu_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        TriggerArcadeConfigMenu();
        Focus();
    }

    private void TriggerArcadeConfigMenu()
    {
        if (!_host.IsRunning || _currentSystem?.Id != "arcade")
            return;

        if (_host.IsPaused)
        {
            _host.SetPaused(false);
            UpdatePauseVisuals(false);
        }

        if (_host.ActiveCoreDllName.Contains("fbneo", StringComparison.OrdinalIgnoreCase))
        {
            _host.PulseRetroButton(RetroButton.Start, holdFrames: 125);
            ShowToast("Apertura menu diagnostico FBNeo (Hold Start)...");
        }
        else
        {
            _host.PulseRetroKey(LibretroHost.RetroKeyTab, holdFrames: 6);
            ShowToast("Menu configurazione MAME (F2 per chiudere)");
        }
    }

    private void TriggerArcadeServiceMode()
    {
        if (!_host.IsRunning || _currentSystem?.Id != "arcade")
            return;

        if (_host.IsPaused)
        {
            _host.SetPaused(false);
            UpdatePauseVisuals(false);
        }

        if (_host.ActiveCoreDllName.Contains("fbneo", StringComparison.OrdinalIgnoreCase))
        {
            _host.PulseRetroButton(RetroButton.Start, holdFrames: 125);
            ShowToast("Apertura menu diagnostico FBNeo...");
        }
        else
        {
            _host.PulseRetroKey(LibretroHost.RetroKeyF2, holdFrames: 8);
            ShowToast("Modalità Service / Test MAME");
        }
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        _muted = !_muted;
        _host.SetMuted(_muted);
        MuteWavesPath.Visibility = _muted ? Visibility.Collapsed : Visibility.Visible;
        MuteCrossPath.Visibility = _muted ? Visibility.Visible : Visibility.Collapsed;
        Focus();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _host.SetVolume(e.NewValue);
        if (App.Library != null)
        {
            App.Library.Settings.Volume = e.NewValue;
        }
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        FullscreenToggleRequested?.Invoke();
        Focus();
    }
}
