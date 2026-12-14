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
using System.Windows.Media.Media3D;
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
    private readonly RawMouseInput _rawMouse = new();
    private bool _trackballActive;
    private bool _analogFlightActive;
    private bool _invertYActive;
    private bool _syncingTrackballUi;
    private bool _cursorLocked;
    private bool _windowActive = true;
    private bool _isCursorClipped;
    private bool _psxDualShockActive;
    private bool _pcKeyboardActive;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool ClipCursor(ref NativeRect lpRect);

    [DllImport("user32.dll", EntryPoint = "ClipCursor")]
    private static extern bool ReleaseClipCursor(IntPtr lpRect);
    private WriteableBitmap?[] _bitmapRing = new WriteableBitmap?[3];
    private int _bitmapRingIndex;
    private WriteableBitmap? _bitmap;
    private double _bitmapAspect;
    private RetroShaderEffect? _activeShader;
    private GameEntry? _currentGame;
    private ConsoleSystem? _currentSystem;
    private string? _currentCoreDllPath;
    private IReadOnlyDictionary<string, string>? _currentCoreOptions;
    private bool _isReloadingInPlace;
    private bool _muted;
    private bool _hudHovered;
    private bool _hudVisible = true;
    private VideoFilterMode _currentFilter;
    private VectorDisplayStyle _currentVectorStyle;
    private bool _isVectorActive;
    private ArcadeVectorKind _detectedArcadeVectorKind;
    private double _beamWidth = AppSettings.DefaultVectorBeamWidth;
    private double _beamGlow = AppSettings.DefaultVectorGlow;
    private double _beamFlicker = AppSettings.DefaultVectorFlicker;
    private double _beamPersistence = AppSettings.DefaultVectorPersistence;
    private double _vectorFlickerPhase;
    private string? _activeOverlayPath;
    private bool _overlayFullViewport;
    private bool _syncingOverlayUi;
    private ImageBrush? _backdropBrush;
    private bool _hasInternalMameBackdrop;
    private GamepadUiNavigator? _gamepadMenuNav;
    private int _gpMenuIndex;

    private readonly object _presentLock = new();
    private byte[] _pendingBgra = Array.Empty<byte>();
    private byte[] _uiBgra = Array.Empty<byte>();
    private int _pendingWidth;
    private int _pendingHeight;
    private int _framePending;

    private readonly DispatcherTimer _hudHideTimer;
    private readonly DispatcherTimer _fpsTimer;
    private readonly DispatcherTimer _toastTimer;
    private DateTime _lastPlayCheckUtc;
    private double _playAccumulatedSeconds;

    public event Action? StopRequested;
    public event Action? FullscreenToggleRequested;
    public event Action<string>? OpenControlsRequested;

    private bool IsAnyPopupOpen =>
        SavePopup.Visibility == Visibility.Visible ||
        LoadPopup.Visibility == Visibility.Visible ||
        FilterPopup.Visibility == Visibility.Visible ||
        QuickControlsPopup.Visibility == Visibility.Visible ||
        TrackballPopup.Visibility == Visibility.Visible ||
        OverlayPopup.Visibility == Visibility.Visible ||
        GamepadMenuOverlay.Visibility == Visibility.Visible;

    public GameCanvasView()
    {
        InitializeComponent();

        _host.FrameReady += OnHostFrameReady;
        _host.StaticBackdropUpdated += OnStaticBackdropUpdated;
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
            {
                FpsText.Text = $"{_host.CurrentFps:0} FPS";
                var nowUtc = DateTime.UtcNow;
                if (!_host.IsPaused && _lastPlayCheckUtc != default)
                {
                    double dt = (nowUtc - _lastPlayCheckUtc).TotalSeconds;
                    if (dt > 0 && dt < 5)
                    {
                        _playAccumulatedSeconds += dt;
                        if (_playAccumulatedSeconds >= 30 && _currentGame != null)
                        {
                            int whole = (int)_playAccumulatedSeconds;
                            _playAccumulatedSeconds -= whole;
                            App.Library.RecordPlayDuration(_currentGame, whole);
                        }
                    }
                }
                _lastPlayCheckUtc = nowUtc;
            }
        };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        _toastTimer.Tick += (_, _) =>
        {
            ToastBorder.Visibility = Visibility.Collapsed;
            _toastTimer.Stop();
        };

        Unloaded += (_, _) => ReleaseCursorCapture();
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

            bool preferMameFallback = system.Id == "arcade" &&
                (ConsoleSystem.DetectArcadeVectorKind(game.RomPath, game.Title) != ArcadeVectorKind.None ||
                 ConsoleSystem.IsLikelyAnalogFlightGame(game.RomPath, game.Title) ||
                 ConsoleSystem.IsLikelyTrackballGame(game.RomPath, game.Title));

            var fallbacks = system.AvailableCores
                .Where(c => !string.Equals(c.Id, primaryCore.Id, StringComparison.OrdinalIgnoreCase) && cores.IsCoreInstalled(c))
                .OrderBy(c => preferMameFallback
                    ? (c.Id == "mame" ? 0 : (c.Id == "mame2003_plus" ? 1 : 2))
                    : (c.Id == "fbneo" ? 0 : (c.Id == "mame2003_plus" ? 1 : 2)))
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
        _currentCoreDllPath = coreDllPath;
        _currentCoreOptions = coreOptions;
        _lastPlayCheckUtc = DateTime.UtcNow;
        _playAccumulatedSeconds = 0;
        _currentFilter = App.Library.Settings.GetVideoFilterFor(system);
        LoadVectorConfigForCurrentGame();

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
        var options = new Dictionary<string, string>(coreOptions ?? system.CoreOptions, StringComparer.OrdinalIgnoreCase);

        bool isArcade = system.Id == "arcade";
        bool isPsx = system.Id == "psx";
        bool isComputer = system.IsHomeComputer;
        string coreFileName = Path.GetFileName(coreDllPath);
        bool isFbneo = coreFileName.Contains("fbneo", StringComparison.OrdinalIgnoreCase);
        bool isMameCurrent = string.Equals(coreFileName, "mame_libretro.dll", StringComparison.OrdinalIgnoreCase);

        // Render vector arcade games at the user's chosen resolution (or Auto display 4:3)
        // while keeping raster 240p arcade games at native resolution for crisp scanlines.
        if (isArcade && _detectedArcadeVectorKind != ArcadeVectorKind.None)
        {
            double dpiY = 1.0;
            var ps = PresentationSource.FromVisual(this);
            if (ps?.CompositionTarget != null)
                dpiY = ps.CompositionTarget.TransformToDevice.M22;
            int screenPhysH = (int)Math.Round(SystemParameters.PrimaryScreenHeight * dpiY);
            string resSetting = App.Library.Settings.GetArcadeVectorResolutionSetting(game.Id);
            bool mameOverlayOff = App.Library.Settings.GameOverlayOverrides.TryGetValue(game.Id, out bool ovEn) && !ovEn;
            if (isMameCurrent)
            {
                options["mame_alternate_renderer"] = "enabled";
                options["mame_altres"] = AppSettings.ResolveArcadeVectorResolution(resSetting, screenPhysH, isMame2003Plus: false);
                if (mameOverlayOff)
                {
                    EnsureMameCurrentScreenOnlyConfig(biosDir);
                    options["mame_read_config"] = "enabled";
                }
                else
                {
                    options["mame_read_config"] = "disabled";
                }
            }
            else if (coreFileName.Contains("mame2003", StringComparison.OrdinalIgnoreCase))
            {
                options["mame2003-plus_vector_resolution"] = AppSettings.ResolveArcadeVectorResolution(resSetting, screenPhysH, isMame2003Plus: true);
                options["mame2003-plus_display_artwork"] = mameOverlayOff ? "disabled" : "enabled";
            }
        }
        else if (isArcade && coreFileName.Contains("mame2003", StringComparison.OrdinalIgnoreCase))
        {
            // Keep raster Arcade games at pure native resolution (240p/288p) without baked MAME cabinet bezels
            options["mame2003-plus_display_artwork"] = "disabled";
        }
        _host.EnableArcadeKeyboardNavigation = isArcade && !isFbneo;
        ArcadeMenuBtn.Visibility = isArcade ? Visibility.Visible : Visibility.Collapsed;
        ArcadeMenuLabel.Text = isFbneo ? "Service" : "MAME";
        ArcadeMenuBtn.ToolTip = isFbneo
            ? "Apri menu diagnostico / Soft DIPs (F2)"
            : "Apri menu configurazione MAME (F2) • Service/Test (F3)";

        TrackballBtn.Visibility = (isArcade || isComputer) ? Visibility.Visible : Visibility.Collapsed;
        DualShockBtn.Visibility = isPsx ? Visibility.Visible : Visibility.Collapsed;
        PcKeyboardBtn.Visibility = isComputer ? Visibility.Visible : Visibility.Collapsed;
        _pcKeyboardActive = isComputer;
        _host.PcKeyboardMode = _pcKeyboardActive;
        UpdatePcKeyboardVisuals();
        bool supportsOverlay = system.Id is "vectrex" or "odyssey2" ||
                               (isArcade && _detectedArcadeVectorKind != ArcadeVectorKind.None) ||
                               App.Library.Settings.GameCustomOverlays.ContainsKey(game.Id);
        OverlayBtn.Visibility = supportsOverlay ? Visibility.Visible : Visibility.Collapsed;

        var ownerWin = Window.GetWindow(this);
        SyncWindowFocusState(ownerWin, ownerWin?.IsActive ?? true);
        if (ownerWin != null)
        {
            _rawMouse.Attach(ownerWin);
            _gamepadMenuNav?.Dispose();
            _gamepadMenuNav = new GamepadUiNavigator(ownerWin, () => _host.IsRunning);
            _gamepadMenuNav.ActionTriggered += OnInGameGamepadUiAction;
            _gamepadMenuNav.Start();
        }
        _host.RawMouse = _rawMouse;

        ApplyMultiPortInputProfile();

        // Trackball / Analog Flight Yoke (HOTAS) / Mouse state for Arcade & Home Computers
        _analogFlightActive = isArcade && ConsoleSystem.IsLikelyAnalogFlightGame(game.RomPath, game.Title);
        bool hasPhysicalStick = UsbJoystickReader.IsConnected() || XInputReader.IsConnected(0);
        bool tbDefault = (isComputer && system.SupportsDesktopMouse) ||
                         (isArcade && (ConsoleSystem.IsLikelyTrackballGame(game.RomPath, game.Title) ||
                                       (_analogFlightActive && !hasPhysicalStick)));
        _trackballActive = (isArcade || isComputer) && (App.Library.Settings.GameTrackballOverrides.TryGetValue(game.Id, out bool tbOv) ? tbOv : tbDefault);
        // Only enable MAME Current mouse when mouse/trackball mode is active (prevents relative mouse fighting HOTAS absolute axes)
        if (isArcade && isMameCurrent)
            options["mame_mouse_enable"] = _trackballActive ? "enabled" : "disabled";
        _invertYActive = isArcade && App.Library.Settings.GameInvertYOverrides.TryGetValue(game.Id, out bool invY) && invY;
        double tbSens = App.Library.Settings.GameTrackballSensitivity.TryGetValue(game.Id, out double sVal)
            ? sVal
            : App.Library.Settings.DefaultTrackballSensitivity;
        double defaultGain = _analogFlightActive ? (isMameCurrent ? 1.15 : 1.45) : 1.0;
        double analogGain = App.Library.Settings.GameAnalogGainOverrides.TryGetValue(game.Id, out double gVal)
            ? Math.Clamp(gVal, 1.0, 2.5)
            : defaultGain;
        double defaultDz = _analogFlightActive ? 0.03 : 0.10;
        double analogDz = App.Library.Settings.GameAnalogDeadzoneOverrides.TryGetValue(game.Id, out double dzVal)
            ? Math.Clamp(dzVal, 0.0, 0.25)
            : defaultDz;
        double defaultAntiDz = _analogFlightActive ? (isMameCurrent ? 0.0 : 0.10) : 0.0;
        double analogAntiDz = App.Library.Settings.GameAnalogAntiDeadzoneOverrides.TryGetValue(game.Id, out double adzVal)
            ? Math.Clamp(adzVal, 0.0, 0.25)
            : defaultAntiDz;
        double trimX = App.Library.Settings.GameAnalogTrimXOverrides.TryGetValue(game.Id, out double txVal)
            ? Math.Clamp(txVal, -0.30, 0.30)
            : 0.0;
        double trimY = App.Library.Settings.GameAnalogTrimYOverrides.TryGetValue(game.Id, out double tyVal)
            ? Math.Clamp(tyVal, -0.30, 0.30)
            : 0.0;

        _host.AnalogFlightMode = _analogFlightActive;
        _host.InvertAnalogY = _invertYActive;
        _host.AnalogGain = analogGain;
        _host.AnalogDeadzone = analogDz;
        _host.AnalogAntiDeadzone = analogAntiDz;
        _host.AnalogTrimX = trimX;
        _host.AnalogTrimY = trimY;
        _host.AnalogZeroOffsetX = App.Library.Settings.AnalogZeroOffsetX;
        _host.AnalogZeroOffsetY = App.Library.Settings.AnalogZeroOffsetY;
        _host.MouseClickFire = App.Library.Settings.TrackballMouseClickFire;
        _host.TrackballEnabled = _trackballActive;
        _host.TrackballSensitivity = tbSens;
        _rawMouse.IsActive = _trackballActive;
        _cursorLocked = _trackballActive && App.Library.Settings.TrackballExclusiveCapture;

        _syncingTrackballUi = true;
        try
        {
            FlightYokeBadge.Visibility = _analogFlightActive ? Visibility.Visible : Visibility.Collapsed;
            int dzPct = (int)Math.Round(analogDz * 100.0);
            int adzPct = (int)Math.Round(analogAntiDz * 100.0);
            AnalogDeadzoneSlider.Value = dzPct;
            AnalogDeadzoneText.Text = $"{dzPct}%";
            AnalogAntiDeadzoneSlider.Value = adzPct;
            AnalogAntiDeadzoneText.Text = $"{adzPct}%";
            AnalogGainSlider.Value = analogGain;
            AnalogGainText.Text = $"{analogGain:0.00}×";
            int txPct = (int)Math.Round(trimX * 100.0);
            int tyPct = (int)Math.Round(trimY * 100.0);
            AnalogTrimXSlider.Value = txPct;
            AnalogTrimYSlider.Value = tyPct;
            AnalogTrimXText.Text = FormatSignedPct(txPct);
            AnalogTrimYText.Text = FormatSignedPct(tyPct);
            InvertYCheck.IsChecked = _invertYActive;
            TrackballEnabledCheck.IsChecked = _trackballActive;
            MouseClickFireCheck.IsChecked = App.Library.Settings.TrackballMouseClickFire;
            MouseClickFireCheck.IsEnabled = _trackballActive;
            TrackballSensSlider.Value = Math.Clamp(tbSens, 0.25, 3.0);
            TrackballSensText.Text = $"{tbSens:0.0#}×";
        }
        finally
        {
            _syncingTrackballUi = false;
        }
        UpdateTrackballVisuals();

        // PS1 DualShock state
        _psxDualShockActive = isPsx && App.Library.Settings.GamePsxAnalogOverrides.TryGetValue(game.Id, out bool psxOv) && psxOv;
        UpdateDualShockVisuals();

        await LoadAndPrepareOverlayForCurrentGameAsync(game, system);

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

        if (_psxDualShockActive || isArcade)
        {
            _host.SetControllerPortDevice(0, LibretroNative.RETRO_DEVICE_ANALOG);
            _host.SetControllerPortDevice(1, LibretroNative.RETRO_DEVICE_ANALOG);
        }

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
        UpdateCursorCaptureState();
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
        _windowActive = isActive;
        IntPtr hwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
        _host.SetOwnerWindowHandle(hwnd);
        _host.SetInputEnabled(isActive);
        _rawMouse.IsActive = _trackballActive && isActive && !_host.IsPaused && !IsAnyPopupOpen;
        UpdateCursorCaptureState();
    }

    public void ClearInputState() => _host.ClearKeys();

    private void GameViewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!NamedSaveBox.IsKeyboardFocusWithin)
            RestoreFocus();
        UpdateCursorCaptureState();
    }

    private void UserControl_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Avoid stuck keys when alt-tabbing or opening modal preferences
        if (!IsKeyboardFocusWithin)
        {
            _host.ClearKeys();
            ReleaseCursorCapture();
        }
    }

    public void StopGame()
    {
        _fpsTimer.Stop();
        _hudHideTimer.Stop();
        CloseAllPopups();
        ReleaseCursorCapture();

        if (_currentGame != null && _playAccumulatedSeconds >= 1.0)
        {
            int whole = (int)Math.Round(_playAccumulatedSeconds);
            _playAccumulatedSeconds = 0;
            App.Library.RecordPlayDuration(_currentGame, whole);
        }
        _lastPlayCheckUtc = default;

        if (_host.IsRunning && _currentGame != null && App.Library.Settings.AutoSaveOnExit)
        {
            _host.SaveSram();
        }

        _gamepadMenuNav?.Dispose();
        _gamepadMenuNav = null;
        GamepadMenuOverlay.Visibility = Visibility.Collapsed;
        _host.SetSeparateStaticBackdrop(false);
        _hasInternalMameBackdrop = false;
        _backdropBrush = null;
        _host.Stop();
        _rawMouse.IsActive = false;
        _rawMouse.Detach();
        _trackballActive = false;
        _analogFlightActive = false;
        _invertYActive = false;
        _cursorLocked = false;
        GameImage.Cursor = Cursors.Arrow;
        _host.TrackballEnabled = false;
        _host.AnalogFlightMode = false;
        _host.InvertAnalogY = false;
        _host.SetVectorPersistence(false);
        _isVectorActive = false;
        _detectedArcadeVectorKind = ArcadeVectorKind.None;
        ArcadeMenuBtn.Visibility = Visibility.Collapsed;
        TrackballBtn.Visibility = Visibility.Collapsed;
        DualShockBtn.Visibility = Visibility.Collapsed;
        PcKeyboardBtn.Visibility = Visibility.Collapsed;
        _pcKeyboardActive = false;
        _host.PcKeyboardMode = false;
        OverlayBtn.Visibility = Visibility.Collapsed;
        Interlocked.Exchange(ref _framePending, 0);
        _bitmapRing = new WriteableBitmap?[3];
        _bitmapRingIndex = 0;
        _bitmap = null;
        _bitmapAspect = 0;
        GameImage.Source = null;
        GameImage.Effect = null;
        GameOverlayImage.Source = null;
        GameOverlayImage.Visibility = Visibility.Collapsed;
        _activeOverlayPath = null;
        _overlayFullViewport = false;
        _activeShader = null;
        _currentGame = null;
        _currentSystem = null;
    }

    public void RefreshInputProfile()
    {
        ApplyMultiPortInputProfile();
    }

    private void ApplyMultiPortInputProfile()
    {
        if (_currentSystem == null) return;
        var profiles = new InputMappingProfile[4];
        var devices = new string[4];
        for (int p = 0; p < 4; p++)
        {
            profiles[p] = App.Library.Settings.GetControlsFor(_currentSystem.Id, p);
            devices[p] = App.Library.Settings.GetPortDevice(_currentSystem.Id, p);
        }
        _host.SetInputConfiguration(profiles, devices);
    }

    public void RefreshVideoFilter()
    {
        _currentFilter = App.Library.Settings.GetVideoFilterFor(_currentSystem);
        LoadVectorConfigForCurrentGame();
        _host.SetVideoFilter(_currentFilter);
        UpdateFilterVisuals();
    }

    private void LoadVectorConfigForCurrentGame()
    {
        var s = App.Library.Settings;
        _beamWidth = Math.Clamp(s.VectorBeamWidth, 0.35, 2.50);
        _beamGlow = Math.Clamp(s.VectorGlow, 0.0, 2.0);
        _beamFlicker = Math.Clamp(s.VectorFlicker, 0.0, 1.0);
        _beamPersistence = Math.Clamp(s.VectorPersistence, 0.0, 0.90);

        _detectedArcadeVectorKind = _currentSystem?.Id == "arcade" && _currentGame != null
            ? ConsoleSystem.DetectArcadeVectorKind(_currentGame.RomPath, _currentGame.Title)
            : ArcadeVectorKind.None;

        if (_currentSystem?.IsVectorDisplay == true)
        {
            _isVectorActive = true;
            _currentVectorStyle = s.VectorStyle;
            return;
        }

        if (_currentSystem?.Id == "arcade" && _currentGame != null)
        {
            if (s.GameVectorOverrides != null &&
                s.GameVectorOverrides.TryGetValue(_currentGame.Id, out bool forced))
            {
                _isVectorActive = forced;
            }
            else
            {
                _isVectorActive = _detectedArcadeVectorKind != ArcadeVectorKind.None;
            }

            _currentVectorStyle = _detectedArcadeVectorKind == ArcadeVectorKind.Monochrome
                ? s.VectorStyle
                : s.ArcadeVectorStyle;
            return;
        }

        _isVectorActive = false;
        _currentVectorStyle = s.VectorStyle;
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

        if (_isVectorActive && _activeShader != null && _currentVectorStyle != VectorDisplayStyle.VectorClean)
        {
            _vectorFlickerPhase = (_vectorFlickerPhase + 1.13) % 6283.185;
            _activeShader.BeamSettings = new Point3D(_beamWidth, _beamGlow, _beamFlicker);
            _activeShader.FlickerPhase = _vectorFlickerPhase;
        }
    }

    private void GameImage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SyncShaderSizes();
        SyncOverlayImageBounds();
    }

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

    private void SyncOverlayImageBounds()
    {
        if (GameOverlayImage.Visibility != Visibility.Visible || GameOverlayImage.Source == null) return;
        if (_overlayFullViewport)
        {
            GameOverlayImage.Stretch = Stretch.Uniform;
            GameOverlayImage.ClearValue(WidthProperty);
            GameOverlayImage.ClearValue(HeightProperty);
        }
        else if (GameImage.ActualWidth > 1 && GameImage.ActualHeight > 1)
        {
            GameOverlayImage.Stretch = Stretch.Fill;
            GameOverlayImage.Width = GameImage.ActualWidth;
            GameOverlayImage.Height = GameImage.ActualHeight;
        }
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
        QuickControlsPopup.Visibility = Visibility.Collapsed;
        TrackballPopup.Visibility = Visibility.Collapsed;
        OverlayPopup.Visibility = Visibility.Collapsed;
        PopupBackdrop.Visibility = Visibility.Collapsed;
        UpdateCursorCaptureState();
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

        // ScrollLock toggles direct PC Keyboard passthrough on Home Computers / Retro PC
        if (key == Key.Scroll && _currentSystem?.IsHomeComputer == true)
        {
            PcKeyboard_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (key == Key.F11 || (key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Alt) != 0))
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
        if (key == Key.F8 && _trackballActive)
        {
            _cursorLocked = !_cursorLocked;
            UpdateCursorCaptureState();
            ShowToast(_cursorLocked ? "Cursore bloccato per Mouse / Trackball (F8 per sbloccare)" : "Cursore sbloccato");
            e.Handled = true;
            return;
        }

        if (_pcKeyboardActive)
        {
            if (key == Key.Escape && IsAnyPopupOpen)
            {
                CloseAllPopups();
                Focus();
                e.Handled = true;
                return;
            }
            _host.SetKeyState(key, true, Keyboard.Modifiers);
            e.Handled = true;
            return;
        }

        if (key == Key.F1)
        {
            ToggleQuickControlsPopup();
            e.Handled = true;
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

        _host.SetKeyState(key, true, Keyboard.Modifiers);
        if (ShouldSwallowGameKey(key))
            e.Handled = true;
    }

    private void UserControl_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (NamedSaveBox.IsKeyboardFocusWithin) return;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_pcKeyboardActive)
        {
            _host.SetKeyState(key, false, Keyboard.Modifiers);
            e.Handled = true;
            return;
        }
        if (key == Key.Tab)
        {
            _host.SetFastForward(false);
            e.Handled = true;
            return;
        }
        _host.SetKeyState(key, false, Keyboard.Modifiers);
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
        _rawMouse.IsActive = _trackballActive && _windowActive && !next;
        UpdateCursorCaptureState();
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

        if (_isVectorActive)
        {
            var vecOptions = new List<(VectorDisplayStyle style, string title, string subtitle)>();
            if (_currentSystem?.Id == "arcade")
                vecOptions.Add((VectorDisplayStyle.VectorCrtColor, "Vector CRT (Colori X-Y)", "Fasci RGB originali (Star Wars, Tempest, Major Havoc)"));
            vecOptions.Add((VectorDisplayStyle.VectorCrtP4,    "Vector CRT (Bianco P4)",  "Bloom elettronico + persistenza fosfori + curvatura"));
            vecOptions.Add((VectorDisplayStyle.VectorCrtGreen, "Vector CRT (Verde P31)",  "Monitor vettoriale oscilloscopio verde"));
            vecOptions.Add((VectorDisplayStyle.VectorCrtAmber, "Vector CRT (Ambra)",      "Fosforo vettoriale caldo ambra"));
            vecOptions.Add((VectorDisplayStyle.VectorClean,    "Vector Nitido",           "Risoluzione alta pura senza effetti"));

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

            if (_currentVectorStyle != VectorDisplayStyle.VectorClean)
                AppendBeamEditorToFilterPopup();

            if (_currentSystem?.Id == "arcade" && _currentGame != null)
            {
                FilterOptionsPanel.Children.Add(new System.Windows.Shapes.Rectangle
                {
                    Height = 1,
                    Fill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                    Margin = new Thickness(6, 8, 6, 4)
                });
                var switchToRaster = CreateFilterOptionButton(false, "Passa a filtro Raster...", "Disattiva modalità Vector X-Y per questo gioco");
                switchToRaster.Click += (_, _) =>
                {
                    App.Library.Settings.GameVectorOverrides ??= new();
                    App.Library.Settings.GameVectorOverrides[_currentGame.Id] = false;
                    App.Library.Save();
                    _isVectorActive = false;
                    UpdateFilterVisuals();
                    PopulateFilterMenu();
                    ShowToast($"Filtro Raster: {FilterLabel.Text}");
                };
                FilterOptionsPanel.Children.Add(switchToRaster);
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

        if (_currentSystem?.Id == "arcade" && _currentGame != null)
        {
            FilterOptionsPanel.Children.Add(new System.Windows.Shapes.Rectangle
            {
                Height = 1,
                Fill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                Margin = new Thickness(6, 6, 6, 4)
            });
            var enableVecBtn = CreateFilterOptionButton(false, "Modalità Vector CRT (X-Y)...", "Per giochi vettoriali MAME + editor Beam");
            enableVecBtn.Click += (_, _) =>
            {
                App.Library.Settings.GameVectorOverrides ??= new();
                App.Library.Settings.GameVectorOverrides[_currentGame.Id] = true;
                App.Library.Save();
                LoadVectorConfigForCurrentGame();
                UpdateFilterVisuals();
                PopulateFilterMenu();
                ShowToast($"Vector CRT attivo: {FilterLabel.Text}");
            };
            FilterOptionsPanel.Children.Add(enableVecBtn);
        }
    }

    private void AppendBeamEditorToFilterPopup()
    {
        FilterOptionsPanel.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Height = 1,
            Fill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            Margin = new Thickness(6, 8, 6, 6)
        });

        var headerGrid = new Grid { Margin = new Thickness(8, 0, 8, 6) };
        headerGrid.Children.Add(new TextBlock
        {
            Text = "Calibrazione Beam Vector CRT",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(220, 226, 238)),
            VerticalAlignment = VerticalAlignment.Center
        });
        var resetBtn = new Button
        {
            Content = "Reset",
            Focusable = false,
            Style = (Style)FindResource("ToolbarButtonStyle"),
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 10.5,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        headerGrid.Children.Add(resetBtn);
        FilterOptionsPanel.Children.Add(headerGrid);

        var (beamSlider, _) = AddPopupBeamRow("Larghezza Beam (px)", 0.35, 2.50, 0.05, _beamWidth,
            v => $"{v:0.00} px",
            v =>
            {
                _beamWidth = v;
                App.Library.Settings.VectorBeamWidth = v;
                ApplyLiveBeamParameters();
            });

        var (glowSlider, _) = AddPopupBeamRow("Glow / Bloom", 0.00, 2.00, 0.05, _beamGlow,
            v => $"{Math.Round(v * 100):0}%",
            v =>
            {
                _beamGlow = v;
                App.Library.Settings.VectorGlow = v;
                ApplyLiveBeamParameters();
            });

        var (flickerSlider, _) = AddPopupBeamRow("Flickering CRT", 0.00, 1.00, 0.02, _beamFlicker,
            v => $"{Math.Round(v * 100):0}%",
            v =>
            {
                _beamFlicker = v;
                App.Library.Settings.VectorFlicker = v;
                ApplyLiveBeamParameters();
            });

        var (persistSlider, _) = AddPopupBeamRow("Persistenza Fosfori", 0.00, 0.90, 0.02, _beamPersistence,
            v => $"{Math.Round(v * 100):0}%",
            v =>
            {
                _beamPersistence = v;
                App.Library.Settings.VectorPersistence = v;
                _host.SetVectorPersistence(_isVectorActive && _currentVectorStyle != VectorDisplayStyle.VectorClean, _beamPersistence);
                App.Library.ScheduleSave();
            });

        ComboBox? vecResCombo = null;
        if (_currentSystem?.Id == "arcade" && _currentGame != null)
        {
            var resPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
            resPanel.Children.Add(new TextBlock
            {
                Text = "Risoluzione Vettori (Questo gioco)",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(185, 194, 210)),
                Margin = new Thickness(0, 0, 0, 4)
            });
            vecResCombo = new ComboBox
            {
                Focusable = false,
                FontSize = 11.5
            };
            string globalRes = string.IsNullOrWhiteSpace(App.Library.Settings.ArcadeVectorResolution)
                ? AppSettings.DefaultArcadeVectorResolution
                : App.Library.Settings.ArcadeVectorResolution;
            string globalLabel = AppSettings.ArcadeVectorResolutionChoices
                .FirstOrDefault(x => string.Equals(x.Value, globalRes, StringComparison.OrdinalIgnoreCase)).Label ?? globalRes;

            App.Library.Settings.GameVectorResolutionOverrides.TryGetValue(_currentGame.Id, out string? gameResOv);
            string activeTag = string.IsNullOrWhiteSpace(gameResOv) ? "" : gameResOv;

            var defItem = new ComboBoxItem { Content = $"Usa predefinita ({globalLabel})", Tag = "" };
            vecResCombo.Items.Add(defItem);
            ComboBoxItem? selRes = string.IsNullOrEmpty(activeTag) ? defItem : null;
            foreach (var (val, lbl) in AppSettings.ArcadeVectorResolutionChoices)
            {
                var item = new ComboBoxItem { Content = lbl, Tag = val };
                vecResCombo.Items.Add(item);
                if (!string.IsNullOrEmpty(activeTag) && string.Equals(val, activeTag, StringComparison.OrdinalIgnoreCase))
                    selRes = item;
            }
            vecResCombo.SelectedItem = selRes ?? defItem;
            vecResCombo.SelectionChanged += async (_, _) =>
            {
                if (_currentGame == null || _isReloadingInPlace) return;
                if (vecResCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string rVal)
                {
                    if (string.IsNullOrEmpty(rVal))
                        App.Library.Settings.GameVectorResolutionOverrides.Remove(_currentGame.Id);
                    else
                        App.Library.Settings.GameVectorResolutionOverrides[_currentGame.Id] = rVal;
                    App.Library.Save();
                    await ReloadWithUpdatedVectorResolutionAsync(ci.Content?.ToString() ?? rVal);
                }
            };
            resPanel.Children.Add(vecResCombo);
            FilterOptionsPanel.Children.Add(resPanel);
        }

        resetBtn.Click += (_, _) =>
        {
            _beamWidth = AppSettings.DefaultVectorBeamWidth;
            _beamGlow = AppSettings.DefaultVectorGlow;
            _beamFlicker = AppSettings.DefaultVectorFlicker;
            _beamPersistence = AppSettings.DefaultVectorPersistence;
            App.Library.Settings.VectorBeamWidth = _beamWidth;
            App.Library.Settings.VectorGlow = _beamGlow;
            App.Library.Settings.VectorFlicker = _beamFlicker;
            App.Library.Settings.VectorPersistence = _beamPersistence;
            beamSlider.Value = _beamWidth;
            glowSlider.Value = _beamGlow;
            flickerSlider.Value = _beamFlicker;
            persistSlider.Value = _beamPersistence;
            if (vecResCombo != null && _currentGame != null)
            {
                App.Library.Settings.GameVectorResolutionOverrides.Remove(_currentGame.Id);
                vecResCombo.SelectedIndex = 0;
            }
            _host.SetVectorPersistence(_isVectorActive && _currentVectorStyle != VectorDisplayStyle.VectorClean, _beamPersistence);
            ApplyLiveBeamParameters();
            App.Library.Save();
        };
    }

    private (Slider slider, TextBlock valueText) AddPopupBeamRow(
        string label,
        double min,
        double max,
        double step,
        double initial,
        Func<double, string> formatter,
        Action<double> onChanged)
    {
        var rowPanel = new StackPanel { Margin = new Thickness(8, 2, 8, 6) };
        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        topRow.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(185, 192, 206))
        });
        var valText = new TextBlock
        {
            Text = formatter(initial),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(120, 184, 255)),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        topRow.Children.Add(valText);
        rowPanel.Children.Add(topRow);

        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            LargeChange = step * 3,
            TickFrequency = step,
            IsSnapToTickEnabled = true,
            Value = Math.Clamp(initial, min, max),
            Focusable = false
        };
        slider.ValueChanged += (_, args) =>
        {
            valText.Text = formatter(args.NewValue);
            onChanged(args.NewValue);
        };
        rowPanel.Children.Add(slider);
        FilterOptionsPanel.Children.Add(rowPanel);
        return (slider, valText);
    }

    private void ApplyLiveBeamParameters()
    {
        if (_activeShader != null)
        {
            _activeShader.BeamSettings = new Point3D(_beamWidth, _beamGlow, _beamFlicker);
            _activeShader.FlickerPhase = _vectorFlickerPhase;
        }
        App.Library.ScheduleSave();
    }

    private static void EnsureMameCurrentScreenOnlyConfig(string biosDir)
    {
        try
        {
            string layDir = Path.Combine(biosDir, "mame", "artwork", "screen_only");
            Directory.CreateDirectory(layDir);
            string layPath = Path.Combine(layDir, "default.lay");
            if (!File.Exists(layPath))
            {
                File.WriteAllText(layPath,
                    "<?xml version=\"1.0\"?>\n" +
                    "<mamelayout version=\"2\">\n" +
                    "  <view name=\"Screen Only\">\n" +
                    "    <screen index=\"0\"><bounds left=\"0\" top=\"0\" right=\"4\" bottom=\"3\"/></screen>\n" +
                    "  </view>\n" +
                    "</mamelayout>\n");
            }

            string iniDir = Path.Combine(biosDir, "mame", "ini");
            Directory.CreateDirectory(iniDir);
            File.WriteAllText(Path.Combine(iniDir, "mame.ini"), "override_artwork screen_only\n");
        }
        catch { }
    }

    private Task ReloadWithUpdatedVectorResolutionAsync(string label) =>
        ReloadInPlaceWithMessageAsync($"Ricarico risoluzione: {label}...", $"Risoluzione attiva: {label}");

    private async Task ReloadInPlaceWithMessageAsync(string startMessage, string doneMessage)
    {
        if (_isReloadingInPlace || _currentGame == null || _currentSystem == null || string.IsNullOrEmpty(_currentCoreDllPath))
            return;

        _isReloadingInPlace = true;
        var game = _currentGame;
        var system = _currentSystem;
        var coreDll = _currentCoreDllPath;
        var coreOpts = _currentCoreOptions;
        string tempState = Path.Combine(Path.GetTempPath(), $"openemuwin_res_{Guid.NewGuid():N}.state");
        bool hasState = false;

        try
        {
            CloseAllPopups();
            ShowToast(startMessage);
            try { hasState = _host.SaveState(tempState) && File.Exists(tempState); }
            catch { hasState = false; }

            StopGame();
            await StartGameAsync(game, system, coreDll, hasState ? tempState : null, coreOpts);
            ShowToast(hasState
                ? $"{doneMessage} (stato ripristinato)"
                : doneMessage);
        }
        catch (Exception ex)
        {
            ShowToast($"Errore ricarica core: {ex.Message}");
        }
        finally
        {
            _isReloadingInPlace = false;
            try { if (File.Exists(tempState)) File.Delete(tempState); } catch { }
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
        if (_currentSystem?.Id == "arcade" && _detectedArcadeVectorKind != ArcadeVectorKind.Monochrome)
            App.Library.Settings.ArcadeVectorStyle = style;
        else
            App.Library.Settings.VectorStyle = style;
        App.Library.Save();
        UpdateFilterVisuals();
        ShowToast($"Display ({_currentSystem?.ShortName ?? "Vector"}): {FilterLabel.Text}");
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

        if (_isVectorActive)
        {
            bool useVectorCrt = _currentVectorStyle != VectorDisplayStyle.VectorClean;
            _host.SetSeparateStaticBackdrop(useVectorCrt);
            _host.SetVectorPersistence(useVectorCrt, _beamPersistence);
            FilterLabel.Text = _currentVectorStyle switch
            {
                VectorDisplayStyle.VectorCrtColor => "Vec RGB",
                VectorDisplayStyle.VectorCrtP4 => "Vector",
                VectorDisplayStyle.VectorCrtGreen => "Verde",
                VectorDisplayStyle.VectorCrtAmber => "Ambra",
                VectorDisplayStyle.VectorClean => "Nitido",
                _ => "Vector"
            };

            RenderOptions.SetBitmapScalingMode(GameImage, BitmapScalingMode.Linear);
            try
            {
                _activeShader = RetroShaderEffect.CreateForVector(
                    _currentVectorStyle,
                    _beamWidth,
                    _beamGlow,
                    _beamFlicker,
                    _vectorFlickerPhase);
                GameImage.Effect = _activeShader;
                SyncShaderSizes();
                SyncShaderBackdrop();
            }
            catch
            {
                _activeShader = null;
                GameImage.Effect = null;
            }
            return;
        }

        _host.SetSeparateStaticBackdrop(false);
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

    private void QuickControls_Click(object sender, RoutedEventArgs e)
    {
        ToggleQuickControlsPopup();
    }

    private void CloseQuickControls_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        RestoreFocus();
    }

    private void QuickControlsEdit_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        if (_currentSystem != null)
            OpenControlsRequested?.Invoke(_currentSystem.Id);
    }

    private void ToggleQuickControlsPopup()
    {
        if (QuickControlsPopup.Visibility == Visibility.Visible)
        {
            CloseAllPopups();
            RestoreFocus();
            return;
        }

        CloseAllPopups();
        if (_currentSystem == null) return;

        var profile = App.Library.Settings.GetControlsFor(_currentSystem.Id);
        QuickControlsTitle.Text = $"Comandi — {_currentSystem.Name}";
        QuickControlsSubtitle.Text = $"Core attivo: {Path.GetFileNameWithoutExtension(_host.ActiveCoreDllName)}";
        QuickControlsRowsPanel.Children.Clear();

        var labels = new (RetroButton btn, string name)[]
        {
            (RetroButton.Up, "Su"), (RetroButton.Down, "Giù"),
            (RetroButton.Left, "Sinistra"), (RetroButton.Right, "Destra"),
            (RetroButton.A, "Pulsante A"), (RetroButton.B, "Pulsante B"),
            (RetroButton.X, "Pulsante X"), (RetroButton.Y, "Pulsante Y"),
            (RetroButton.L, "L / L1"), (RetroButton.R, "R / R1"),
            (RetroButton.L2, "L2"), (RetroButton.R2, "R2"),
            (RetroButton.Start, "Start"), (RetroButton.Select, "Select / Coin")
        };

        // Header row
        var hdr = new Grid { Margin = new Thickness(4, 0, 4, 6) };
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        AddQuickControlCell(hdr, 0, "Azione", true);
        AddQuickControlCell(hdr, 1, "Tastiera", true);
        AddQuickControlCell(hdr, 2, "Gamepad", true);
        QuickControlsRowsPanel.Children.Add(hdr);

        int idx = 0;
        foreach (var (btn, name) in labels)
        {
            string kb = profile.KeyboardMap.TryGetValue(btn, out var k) ? k.ToString() : "-";
            string gp = profile.GamepadMap.TryGetValue(btn, out var g) && !string.IsNullOrEmpty(g) ? g : "-";
            if (kb == "-" && gp == "-") continue;

            var rowBg = idx++ % 2 == 0
                ? new SolidColorBrush(Color.FromArgb(40, 255, 255, 255))
                : Brushes.Transparent;
            var border = new Border { Background = rowBg, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 5, 6, 5) };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            AddQuickControlCell(grid, 0, name, false);
            AddQuickControlCell(grid, 1, kb, false, Color.FromRgb(120, 185, 255));
            AddQuickControlCell(grid, 2, gp, false, Color.FromRgb(185, 195, 212));
            border.Child = grid;
            QuickControlsRowsPanel.Children.Add(border);
        }

        PopupBackdrop.Visibility = Visibility.Visible;
        QuickControlsPopup.Visibility = Visibility.Visible;
        SetHudVisibility(true);
    }

    private static void AddQuickControlCell(Grid grid, int col, string text, bool header, Color? color = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = header ? 11 : 12,
            FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = new SolidColorBrush(header ? Color.FromRgb(142, 147, 158) : (color ?? Color.FromRgb(236, 238, 242)))
        };
        Grid.SetColumn(tb, col);
        grid.Children.Add(tb);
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

    public void SetFullscreenVisualState(bool isFullscreen)
    {
        if (FullscreenLabel != null)
            FullscreenLabel.Text = isFullscreen ? "Finestra" : "Schermo";
        if (FullscreenBtn != null)
            FullscreenBtn.ToolTip = isFullscreen
                ? "Esci da schermo intero (F11 / Alt+Invio)"
                : "Schermo intero (F11 / Alt+Invio)";
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateCursorCaptureState);
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        FullscreenToggleRequested?.Invoke();
        Focus();
    }

    private void TrackballMenu_Click(object sender, RoutedEventArgs e)
    {
        bool open = TrackballPopup.Visibility == Visibility.Visible;
        CloseAllPopups();
        if (!open)
        {
            PopupBackdrop.Visibility = Visibility.Visible;
            TrackballPopup.Visibility = Visibility.Visible;
            SetHudVisibility(true);
            UpdateCursorCaptureState();
        }
        else
        {
            RestoreFocus();
        }
    }

    private void TrackballOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingTrackballUi || _currentGame == null) return;
        _trackballActive = TrackballEnabledCheck.IsChecked == true;
        _host.TrackballEnabled = _trackballActive;
        MouseClickFireCheck.IsEnabled = _trackballActive;
        _rawMouse.IsActive = _trackballActive && _windowActive && !_host.IsPaused && !IsAnyPopupOpen;
        _cursorLocked = _trackballActive && App.Library.Settings.TrackballExclusiveCapture;
        App.Library.Settings.GameTrackballOverrides[_currentGame.Id] = _trackballActive;
        App.Library.ScheduleSave();
        UpdateTrackballVisuals();
        UpdateCursorCaptureState();
    }

    private void MouseClickFireOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingTrackballUi) return;
        bool fire = MouseClickFireCheck.IsChecked == true;
        _host.MouseClickFire = fire;
        App.Library.Settings.TrackballMouseClickFire = fire;
        App.Library.ScheduleSave();
    }

    private static string FormatSignedPct(int pct) => pct > 0 ? $"+{pct}%" : $"{pct}%";

    private void CalibrateCenter_Click(object sender, RoutedEventArgs e)
    {
        var (zx, zy, detected) = _host.CaptureAnalogZeroCenter();
        if (!detected)
        {
            ShowToast("Nessuna cloche / gamepad rilevato");
            return;
        }
        App.Library.Settings.AnalogZeroOffsetX = zx;
        App.Library.Settings.AnalogZeroOffsetY = zy;
        App.Library.Save();
        ShowToast($"Centro cloche calibrato (offset X:{zx}, Y:{zy})");
    }

    private void ResetCalibration_Click(object sender, RoutedEventArgs e)
    {
        double defaultGain = _analogFlightActive ? 1.45 : 1.0;
        double defaultDz = _analogFlightActive ? 0.03 : 0.10;
        double defaultAntiDz = _analogFlightActive ? 0.10 : 0.0;
        _host.AnalogZeroOffsetX = 0;
        _host.AnalogZeroOffsetY = 0;
        _host.AnalogGain = defaultGain;
        _host.AnalogDeadzone = defaultDz;
        _host.AnalogAntiDeadzone = defaultAntiDz;
        _host.AnalogTrimX = 0.0;
        _host.AnalogTrimY = 0.0;

        App.Library.Settings.AnalogZeroOffsetX = 0;
        App.Library.Settings.AnalogZeroOffsetY = 0;
        if (_currentGame != null)
        {
            App.Library.Settings.GameAnalogGainOverrides[_currentGame.Id] = defaultGain;
            App.Library.Settings.GameAnalogDeadzoneOverrides[_currentGame.Id] = defaultDz;
            App.Library.Settings.GameAnalogAntiDeadzoneOverrides[_currentGame.Id] = defaultAntiDz;
            App.Library.Settings.GameAnalogTrimXOverrides[_currentGame.Id] = 0.0;
            App.Library.Settings.GameAnalogTrimYOverrides[_currentGame.Id] = 0.0;
        }
        App.Library.Save();

        _syncingTrackballUi = true;
        try
        {
            int dzPct = (int)Math.Round(defaultDz * 100.0);
            int adzPct = (int)Math.Round(defaultAntiDz * 100.0);
            AnalogDeadzoneSlider.Value = dzPct;
            AnalogDeadzoneText.Text = $"{dzPct}%";
            AnalogAntiDeadzoneSlider.Value = adzPct;
            AnalogAntiDeadzoneText.Text = $"{adzPct}%";
            AnalogGainSlider.Value = defaultGain;
            AnalogGainText.Text = $"{defaultGain:0.00}×";
            AnalogTrimXSlider.Value = 0;
            AnalogTrimYSlider.Value = 0;
            AnalogTrimXText.Text = "0%";
            AnalogTrimYText.Text = "0%";
        }
        finally
        {
            _syncingTrackballUi = false;
        }
        ShowToast("Calibrazione cloche ripristinata");
    }

    private void AnalogDeadzoneSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AnalogDeadzoneText == null) return;
        int pct = (int)Math.Round(Math.Clamp(e.NewValue, 0, 25));
        AnalogDeadzoneText.Text = $"{pct}%";
        double dz = pct / 100.0;
        _host.AnalogDeadzone = dz;
        if (!_syncingTrackballUi && _currentGame != null)
        {
            App.Library.Settings.GameAnalogDeadzoneOverrides[_currentGame.Id] = dz;
            App.Library.ScheduleSave();
        }
    }

    private void AnalogAntiDeadzoneSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AnalogAntiDeadzoneText == null) return;
        int pct = (int)Math.Round(Math.Clamp(e.NewValue, 0, 25));
        AnalogAntiDeadzoneText.Text = $"{pct}%";
        double adz = pct / 100.0;
        _host.AnalogAntiDeadzone = adz;
        if (!_syncingTrackballUi && _currentGame != null)
        {
            App.Library.Settings.GameAnalogAntiDeadzoneOverrides[_currentGame.Id] = adz;
            App.Library.ScheduleSave();
        }
    }

    private void AnalogGainSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AnalogGainText == null) return;
        double val = Math.Clamp(e.NewValue, 1.0, 2.5);
        AnalogGainText.Text = $"{val:0.00}×";
        _host.AnalogGain = val;
        if (!_syncingTrackballUi && _currentGame != null)
        {
            App.Library.Settings.GameAnalogGainOverrides[_currentGame.Id] = val;
            App.Library.ScheduleSave();
        }
    }

    private void AnalogTrimSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AnalogTrimXText == null || AnalogTrimYText == null || AnalogTrimXSlider == null || AnalogTrimYSlider == null)
            return;
        int txPct = (int)Math.Round(AnalogTrimXSlider.Value);
        int tyPct = (int)Math.Round(AnalogTrimYSlider.Value);
        AnalogTrimXText.Text = FormatSignedPct(txPct);
        AnalogTrimYText.Text = FormatSignedPct(tyPct);
        double tx = txPct / 100.0;
        double ty = tyPct / 100.0;
        _host.AnalogTrimX = tx;
        _host.AnalogTrimY = ty;
        if (!_syncingTrackballUi && _currentGame != null)
        {
            App.Library.Settings.GameAnalogTrimXOverrides[_currentGame.Id] = tx;
            App.Library.Settings.GameAnalogTrimYOverrides[_currentGame.Id] = ty;
            App.Library.ScheduleSave();
        }
    }

    private void InvertYOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingTrackballUi || _currentGame == null) return;
        _invertYActive = InvertYCheck.IsChecked == true;
        _host.InvertAnalogY = _invertYActive;
        App.Library.Settings.GameInvertYOverrides[_currentGame.Id] = _invertYActive;
        App.Library.ScheduleSave();
        ShowToast(_invertYActive ? "Asse Y invertito" : "Asse Y normale");
    }

    private void TrackballSensSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TrackballSensText == null) return;
        double val = Math.Clamp(e.NewValue, 0.25, 3.0);
        TrackballSensText.Text = $"{val:0.0#}×";
        _host.TrackballSensitivity = val;
        if (!_syncingTrackballUi && _currentGame != null)
        {
            App.Library.Settings.GameTrackballSensitivity[_currentGame.Id] = val;
            App.Library.ScheduleSave();
        }
    }

    private void UpdateTrackballVisuals()
    {
        if (TrackballLabel == null) return;
        if (_trackballActive)
            TrackballLabel.Text = _analogFlightActive ? "Mouse" : "Track On";
        else if (_analogFlightActive)
            TrackballLabel.Text = "Cloche";
        else
            TrackballLabel.Text = "Track";

        bool highlighted = _trackballActive || _analogFlightActive;
        TrackballLabel.Foreground = new SolidColorBrush(highlighted
            ? Color.FromRgb(105, 195, 255)
            : Color.FromRgb(212, 216, 226));
    }

    private void UpdateCursorCaptureState()
    {
        bool shouldCapture = _host.IsRunning && _trackballActive && _cursorLocked && _windowActive && !_host.IsPaused && !IsAnyPopupOpen;
        _rawMouse.IsActive = _host.IsRunning && _trackballActive && _windowActive && !_host.IsPaused && !IsAnyPopupOpen;

        if (shouldCapture && IsLoaded && ActualWidth > 20 && ActualHeight > 20)
        {
            try
            {
                FrameworkElement target = GameImage.ActualWidth > 20 ? GameImage : this;
                Point topLeft = target.PointToScreen(new Point(target.ActualWidth * 0.5 - 4, target.ActualHeight * 0.5 - 4));
                var rect = new NativeRect
                {
                    Left = (int)Math.Round(topLeft.X),
                    Top = (int)Math.Round(topLeft.Y),
                    Right = (int)Math.Round(topLeft.X + 8),
                    Bottom = (int)Math.Round(topLeft.Y + 8)
                };
                ClipCursor(ref rect);
                Mouse.OverrideCursor = Cursors.None;
                GameImage.Cursor = Cursors.None;
                _isCursorClipped = true;
                return;
            }
            catch { }
        }

        ReleaseCursorCapture();
    }

    private void ReleaseCursorCapture()
    {
        if (_isCursorClipped)
        {
            try { ReleaseClipCursor(IntPtr.Zero); } catch { }
            _isCursorClipped = false;
        }
        if (Mouse.OverrideCursor != null)
            Mouse.OverrideCursor = null;
        if (GameImage != null)
            GameImage.Cursor = Cursors.Arrow;
    }

    private void DualShockToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_currentGame == null || _currentSystem?.Id != "psx") return;
        _psxDualShockActive = !_psxDualShockActive;
        App.Library.Settings.GamePsxAnalogOverrides[_currentGame.Id] = _psxDualShockActive;
        App.Library.Save();

        uint dev = _psxDualShockActive ? LibretroNative.RETRO_DEVICE_ANALOG : LibretroNative.RETRO_DEVICE_JOYPAD;
        _host.SetControllerPortDevice(0, dev);
        _host.SetControllerPortDevice(1, dev);
        UpdateDualShockVisuals();
        ShowToast(_psxDualShockActive ? "Controller PS1: DualShock (Analogico)" : "Controller PS1: Pad Digitale");
        Focus();
    }

    private void UpdateDualShockVisuals()
    {
        if (DualShockLabel == null) return;
        DualShockLabel.Text = _psxDualShockActive ? "DualShock" : "Digitale";
        DualShockLabel.Foreground = new SolidColorBrush(_psxDualShockActive
            ? Color.FromRgb(105, 195, 255)
            : Color.FromRgb(212, 216, 226));
    }

    private async Task LoadAndPrepareOverlayForCurrentGameAsync(GameEntry game, ConsoleSystem system)
    {
        _activeOverlayPath = App.Library.Overlays.FindCachedOverlay(game, App.Library.Settings);
        if (_activeOverlayPath == null && App.Library.Settings.AutoFetchOverlays &&
            (system.Id == "vectrex" || system.Id == "odyssey2"))
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                var res = await App.Library.Overlays.EnsureOverlayForGameAsync(game, system, forceRefresh: false, cts.Token);
                _activeOverlayPath = res.LocalImagePath;
            }
            catch { }
        }
        ApplyOverlayVisualState();
    }

    private void OnStaticBackdropUpdated(byte[]? bgra, int width, int height)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (bgra == null || width <= 0 || height <= 0)
            {
                _hasInternalMameBackdrop = false;
                _backdropBrush = null;
                SyncShaderBackdrop();
                ApplyOverlayVisualState();
                return;
            }

            // WPF ShaderEffect secondary samplers (register s1) require an immutable frozen BitmapSource
            // and a new frozen ImageBrush reference so D3D9 reliably uploads and binds the texture.
            var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
            bmp.Freeze();
            var brush = new ImageBrush(bmp)
            {
                Stretch = Stretch.Fill,
                TileMode = TileMode.None,
                ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                Viewport = new Rect(0, 0, 1, 1)
            };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
            brush.Freeze();
            _backdropBrush = brush;

            bool firstDetect = !_hasInternalMameBackdrop;
            _hasInternalMameBackdrop = true;
            SyncShaderBackdrop();
            if (firstDetect || OverlayPopup.Visibility == Visibility.Visible)
                ApplyOverlayVisualState();
        });
    }

    private void SyncShaderBackdrop()
    {
        if (_activeShader == null || !_isVectorActive || _currentVectorStyle == VectorDisplayStyle.VectorClean)
            return;

        if (_hasInternalMameBackdrop && _backdropBrush != null && _currentGame != null)
        {
            bool enabled = App.Library.Settings.GameOverlayOverrides.TryGetValue(_currentGame.Id, out bool ovEn) ? ovEn : true;
            double opacity = App.Library.Settings.GameOverlayOpacityOverrides.TryGetValue(_currentGame.Id, out double ovOp)
                ? Math.Clamp(ovOp, 0.10, 1.0)
                : 1.0;
            _activeShader.Backdrop = _backdropBrush;
            _activeShader.OverlayParams = new Point(1.0, enabled ? opacity : 0.0);
        }
        else
        {
            _activeShader.Backdrop = RetroShaderEffect.EmptyBackdropBrush;
            _activeShader.OverlayParams = new Point(0.0, 0.0);
        }
    }

    private void ApplyOverlayVisualState()
    {
        var game = _currentGame;
        var sys = _currentSystem;
        if (game == null || sys == null) return;

        bool hasExternal = !string.IsNullOrWhiteSpace(_activeOverlayPath) && File.Exists(_activeOverlayPath);
        bool defaultOn = (hasExternal && (sys.Id == "vectrex" || sys.Id == "odyssey2" || App.Library.Settings.GameCustomOverlays.ContainsKey(game.Id)))
                         || _hasInternalMameBackdrop;
        bool enabled = App.Library.Settings.GameOverlayOverrides.TryGetValue(game.Id, out bool ovEn) ? ovEn : defaultOn;
        double defaultOp = (_hasInternalMameBackdrop && !hasExternal) ? 1.0 : 0.85;
        double opacity = App.Library.Settings.GameOverlayOpacityOverrides.TryGetValue(game.Id, out double ovOp)
            ? Math.Clamp(ovOp, 0.10, 1.0)
            : defaultOp;

        if (enabled && hasExternal)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(_activeOverlayPath!, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                double overlayAspect = bmp.PixelHeight > 0 ? bmp.PixelWidth / (double)bmp.PixelHeight : 1.0;
                double gameAspect = _bitmapAspect > 0.1 ? _bitmapAspect : (sys.Id == "vectrex" ? 0.75 : 1.333);
                _overlayFullViewport = Math.Abs(overlayAspect - gameAspect) > 0.25 && overlayAspect >= 1.5;

                GameOverlayImage.Source = bmp;
                GameOverlayImage.Opacity = opacity;
                GameOverlayImage.Visibility = Visibility.Visible;
                SyncOverlayImageBounds();
            }
            catch
            {
                GameOverlayImage.Source = null;
                GameOverlayImage.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            GameOverlayImage.Source = null;
            GameOverlayImage.Visibility = Visibility.Collapsed;
        }

        SyncShaderBackdrop();

        if (OverlayBtnLabel != null)
        {
            bool active = GameOverlayImage.Visibility == Visibility.Visible || (_hasInternalMameBackdrop && enabled);
            OverlayBtnLabel.Foreground = new SolidColorBrush(active
                ? Color.FromRgb(105, 195, 255)
                : Color.FromRgb(212, 216, 226));
        }

        _syncingOverlayUi = true;
        try
        {
            bool isMameOverlayDisabledByOverride = sys.Id == "arcade" &&
                _detectedArcadeVectorKind != ArcadeVectorKind.None &&
                !hasExternal &&
                App.Library.Settings.GameOverlayOverrides.TryGetValue(game.Id, out bool ovFlag) && !ovFlag;
            bool hasAnyOverlay = hasExternal || _hasInternalMameBackdrop;
            bool canToggleOverlay = hasAnyOverlay || isMameOverlayDisabledByOverride;

            if (OverlayEnabledCheck != null)
            {
                OverlayEnabledCheck.IsChecked = hasAnyOverlay && enabled;
                OverlayEnabledCheck.IsEnabled = canToggleOverlay;
            }
            if (OverlayOpacitySlider != null)
            {
                OverlayOpacitySlider.Value = Math.Round(opacity * 100.0);
                OverlayOpacitySlider.IsEnabled = hasAnyOverlay && enabled;
            }
            if (OverlayOpacityText != null)
                OverlayOpacityText.Text = $"{Math.Round(opacity * 100.0):0}%";
            if (OverlayStatusText != null)
            {
                OverlayStatusText.Text = hasExternal
                    ? $"File: {Path.GetFileName(_activeOverlayPath)}"
                    : (_hasInternalMameBackdrop
                        ? "Overlay MAME integrato (separato dagli effetti Vector CRT)"
                        : (isMameOverlayDisabledByOverride
                            ? "Overlay MAME disattivato (vettori puri — riattiva qui sopra)"
                            : "Nessun overlay trovato (puoi cercarlo online o scegliere un PNG)"));
                OverlayStatusText.Foreground = new SolidColorBrush((hasExternal || _hasInternalMameBackdrop)
                    ? Color.FromRgb(120, 184, 255)
                    : Color.FromRgb(142, 147, 158));
            }
        }
        finally
        {
            _syncingOverlayUi = false;
        }
    }

    private void OverlayMenu_Click(object sender, RoutedEventArgs e)
    {
        bool wasOpen = OverlayPopup.Visibility == Visibility.Visible;
        CloseAllPopups();
        if (!wasOpen)
        {
            ApplyOverlayVisualState();
            OverlayPopup.Visibility = Visibility.Visible;
            PopupBackdrop.Visibility = Visibility.Visible;
            UpdateCursorCaptureState();
        }
    }

    private async void OverlayEnabledCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingOverlayUi || _currentGame == null || _currentSystem == null) return;
        bool isOn = OverlayEnabledCheck.IsChecked == true;
        App.Library.Settings.GameOverlayOverrides[_currentGame.Id] = isOn;
        App.Library.Save();

        bool hasExternal = !string.IsNullOrWhiteSpace(_activeOverlayPath) && File.Exists(_activeOverlayPath);
        if (!hasExternal && _currentSystem.Id == "arcade" && _detectedArcadeVectorKind != ArcadeVectorKind.None)
        {
            await ReloadInPlaceWithMessageAsync(
                isOn ? "Attivo overlay MAME..." : "Disattivo overlay MAME (vettori puri B/N)...",
                isOn ? "Overlay MAME attivo" : "Overlay MAME disattivato (vettori puri)");
            return;
        }

        ApplyOverlayVisualState();
    }

    private void OverlayOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayOpacityText != null)
            OverlayOpacityText.Text = $"{Math.Round(e.NewValue):0}%";
        if (_syncingOverlayUi || _currentGame == null) return;
        double op = Math.Clamp(e.NewValue / 100.0, 0.10, 1.0);
        App.Library.Settings.GameOverlayOpacityOverrides[_currentGame.Id] = op;
        GameOverlayImage.Opacity = op;
        SyncShaderBackdrop();
        App.Library.ScheduleSave();
    }

    private async void OverlayFetchOnline_Click(object sender, RoutedEventArgs e)
    {
        if (_currentGame == null || _currentSystem == null) return;
        ShowToast("Ricerca overlay online...");
        try
        {
            var res = await App.Library.Overlays.EnsureOverlayForGameAsync(_currentGame, _currentSystem, forceRefresh: true);
            _activeOverlayPath = res.LocalImagePath;
            if (_activeOverlayPath != null)
            {
                App.Library.Settings.GameOverlayOverrides[_currentGame.Id] = true;
                App.Library.Save();
                ApplyOverlayVisualState();
                ShowToast($"Overlay trovato ({res.SourceName})");
            }
            else if (res.InstalledMameArtwork)
            {
                ShowToast("MAME Artwork installato (attivo al prossimo riavvio)");
            }
            else
            {
                ApplyOverlayVisualState();
                ShowToast("Nessun overlay online trovato per questo gioco", isError: true);
            }
        }
        catch (Exception ex)
        {
            ShowToast($"Errore ricerca overlay: {ex.Message}", isError: true);
        }
    }

    private void OverlayPickFile_Click(object sender, RoutedEventArgs e)
    {
        if (_currentGame == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Seleziona immagine Overlay (PNG trasparente)",
            Filter = "Immagini PNG|*.png;*.webp;*.jpg"
        };
        if (dlg.ShowDialog() == true)
        {
            _activeOverlayPath = App.Library.Overlays.SetCustomOverlay(_currentGame, dlg.FileName, App.Library.Settings);
            App.Library.Save();
            ApplyOverlayVisualState();
            ShowToast("Overlay personalizzato applicato");
        }
    }

    // -------------------------------------------------------------------------
    // In-Game Controller Quick Menu (Select + Start / L3 + R3)
    // -------------------------------------------------------------------------

    private Button[] GetGamepadMenuButtons() => new[]
    {
        GpMenuResumeBtn, GpMenuSaveBtn, GpMenuLoadBtn, GpMenuResetBtn, GpMenuExitBtn
    };

    private void OnInGameGamepadUiAction(GamepadUiAction action)
    {
        if (GamepadMenuOverlay.Visibility != Visibility.Visible)
        {
            if (action == GamepadUiAction.MenuCombo)
                OpenGamepadQuickMenu();
            return;
        }

        switch (action)
        {
            case GamepadUiAction.Up:
                UpdateGamepadMenuSelection((_gpMenuIndex - 1 + 5) % 5);
                break;
            case GamepadUiAction.Down:
                UpdateGamepadMenuSelection((_gpMenuIndex + 1) % 5);
                break;
            case GamepadUiAction.Confirm:
            case GamepadUiAction.Start:
                ExecuteGamepadMenuOption(_gpMenuIndex);
                break;
            case GamepadUiAction.Cancel:
            case GamepadUiAction.MenuCombo:
                CloseGamepadQuickMenu(resumeGame: true);
                break;
        }
    }

    private void OpenGamepadQuickMenu()
    {
        CloseAllPopups();
        _host.SetPaused(true);
        _host.SetInputEnabled(false);
        UpdatePauseVisuals(true);
        PauseOverlay.Visibility = Visibility.Collapsed;
        GamepadMenuOverlay.Visibility = Visibility.Visible;
        UpdateGamepadMenuSelection(0);
        UpdateCursorCaptureState();
    }

    private void CloseGamepadQuickMenu(bool resumeGame)
    {
        GamepadMenuOverlay.Visibility = Visibility.Collapsed;
        _host.SetInputEnabled(_windowActive);
        if (resumeGame)
        {
            _host.SetPaused(false);
            UpdatePauseVisuals(false);
        }
        UpdateCursorCaptureState();
        Focus();
    }

    private void UpdateGamepadMenuSelection(int index)
    {
        _gpMenuIndex = Math.Clamp(index, 0, 4);
        var btns = GetGamepadMenuButtons();
        for (int i = 0; i < btns.Length; i++)
        {
            bool sel = i == _gpMenuIndex;
            btns[i].Background = new SolidColorBrush(sel
                ? Color.FromRgb(30, 120, 240)
                : Color.FromRgb(36, 40, 50));
            btns[i].BorderBrush = new SolidColorBrush(sel
                ? Color.FromRgb(115, 185, 255)
                : Color.FromRgb(58, 63, 76));
        }
    }

    private void ExecuteGamepadMenuOption(int index)
    {
        switch (index)
        {
            case 0:
                CloseGamepadQuickMenu(resumeGame: true);
                break;
            case 1:
                CloseGamepadQuickMenu(resumeGame: true);
                PerformQuickSave();
                break;
            case 2:
                CloseGamepadQuickMenu(resumeGame: true);
                PerformQuickLoadLatest();
                break;
            case 3:
                CloseGamepadQuickMenu(resumeGame: true);
                _host.Reset();
                ShowToast("Console riavviata");
                break;
            case 4:
                CloseGamepadQuickMenu(resumeGame: false);
                StopGame();
                StopRequested?.Invoke();
                break;
        }
    }

    private void PcKeyboard_Click(object sender, RoutedEventArgs e)
    {
        _pcKeyboardActive = !_pcKeyboardActive;
        _host.PcKeyboardMode = _pcKeyboardActive;
        UpdatePcKeyboardVisuals();
        ShowToast(_pcKeyboardActive
            ? "Tastiera PC diretta ATTIVA (Bloc Scorr per scorciatoie OpenEmuWin)"
            : "Tastiera PC disattivata (scorciatoie OpenEmuWin attive)");
        Focus();
    }

    private void UpdatePcKeyboardVisuals()
    {
        if (PcKeyboardLabel == null) return;
        PcKeyboardLabel.Text = _pcKeyboardActive ? "Tastiera ON" : "Tastiera";
        PcKeyboardLabel.Foreground = new SolidColorBrush(_pcKeyboardActive
            ? Color.FromRgb(105, 195, 255)
            : Color.FromRgb(212, 216, 226));
    }

    private void GpMenuResume_Click(object sender, RoutedEventArgs e) => ExecuteGamepadMenuOption(0);
    private void GpMenuSave_Click(object sender, RoutedEventArgs e) => ExecuteGamepadMenuOption(1);
    private void GpMenuLoad_Click(object sender, RoutedEventArgs e) => ExecuteGamepadMenuOption(2);
    private void GpMenuReset_Click(object sender, RoutedEventArgs e) => ExecuteGamepadMenuOption(3);
    private void GpMenuExit_Click(object sender, RoutedEventArgs e) => ExecuteGamepadMenuOption(4);
}
