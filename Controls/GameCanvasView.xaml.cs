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
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using OpenEmuWin.Core;
using OpenEmuWin.Models;
using OpenEmuWin.Services;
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
    private bool _isFullscreen;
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
    private double _rfTuning = AppSettings.DefaultRfTuning;
    private double _rfNoise = AppSettings.DefaultRfNoise;
    private double _rfChromaGhost = AppSettings.DefaultRfChromaGhost;
    private double _rfPhase;
    private int _interlaceField = 1;
    private double _interlaceFlicker = AppSettings.DefaultInterlaceFlicker;
    private readonly BezelReflectionEngine _bezelReflection = new();
    private double _bezelReflectionIntensity = AppSettings.DefaultBezelReflectionIntensity;
    private double _bezelReflectionSoftness = AppSettings.DefaultBezelReflectionSoftness;
    private double _bezelReflectionSpread = AppSettings.DefaultBezelReflectionSpread;
    private int _bezelReflectionQuality = AppSettings.DefaultBezelReflectionQuality;
    private string? _bezelReflectionKey;
    private readonly CrtScreenEffectsEngine _crtScreenEffects = new();
    private double _crtBloom = AppSettings.DefaultCrtBloom;
    private double _crtBloomSpread = AppSettings.DefaultCrtBloomSpread;
    private double _crtGlassGlare = AppSettings.DefaultCrtGlassGlare;
    private string? _activeOverlayPath;
    private BezelLayout? _activeBezelLayout;
    private BitmapSource? _activeDeviceBezelImage;
    private bool _overlayFullViewport;
    private bool _suppressBezelFrameInWindow;
    private bool _syncingOverlayUi;
    private ImageBrush? _backdropBrush;
    private bool _hasInternalMameBackdrop;
    private GamepadUiNavigator? _gamepadMenuNav;
    private int _gpMenuIndex;
    private int _gpSaveSlot = 1;
    private readonly List<string> _slotDiskNames = new();
    private readonly string?[] _amigaDrivePaths = new string?[4];
    private readonly string?[] _amigaDriveLabels = new string?[4];
    private readonly List<string> _amigaTempFiles = new();
    private string? _amigaHddPath;
    private string? _amigaHddLabel;
    private int _selectedAmigaDrive;
    private int _amigaDirtyCount;
    private bool _amigaDrivesDirty
    {
        get => _amigaDirtyCount > 0;
        set => _amigaDirtyCount = value ? Math.Max(1, _amigaDirtyCount + 1) : 0;
    }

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
        DiskPopup.Visibility == Visibility.Visible ||
        GamepadMenuOverlay.Visibility == Visibility.Visible;

    public GameCanvasView()
    {
        InitializeComponent();

        _host.VideoFrameAvailable += OnHostVideoFrameAvailable;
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

        _ledTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        _ledTimer.Tick += (_, _) => TickSystemLeds();

        Unloaded += (_, _) => ReleaseCursorCapture();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        SyncShaderSizes();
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

            // Respect explicit per-game core overrides instead of silently jumping to another core
            // (e.g. landing on FBNeo's white "missing romset" screen when user picked MAME).
            bool hasExplicitOverride = App.Library.Settings.GameCoreOverrides != null &&
                                       App.Library.Settings.GameCoreOverrides.ContainsKey(game.Id);
            if (hasExplicitOverride)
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
                    ShowToast($"{primaryCore.Name} non compatibile → avviato con {fallback.Name}");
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
        string biosDir = App.Library.GetSystemBiosDir(system.Id);
        string savesDir = App.Library.BatterySavesDir;
        double volume = App.Library.Settings.Volume;
        var filter = _currentFilter;
        var options = new Dictionary<string, string>(coreOptions ?? system.CoreOptions, StringComparer.OrdinalIgnoreCase);
        App.Library.Settings.ApplyHardwareOverrides(system.Id, game.Id, options);
        foreach (string internalKey in options.Keys.Where(k => k.StartsWith("openemu_", StringComparison.OrdinalIgnoreCase)).ToList())
            options.Remove(internalKey);

        bool isArcade = system.Id == "arcade";
        bool isPsx = system.Id == "psx";
        bool isComputer = system.IsHomeComputer;
        string coreFileName = Path.GetFileName(coreDllPath);
        bool isFbneo = coreFileName.Contains("fbneo", StringComparison.OrdinalIgnoreCase);
        bool isMameCurrent = string.Equals(coreFileName, "mame_libretro.dll", StringComparison.OrdinalIgnoreCase);

        if (isFbneo && !options.ContainsKey("fbneo-diagnostic-input"))
            options["fbneo-diagnostic-input"] = "Hold Start";

        // Midway MCR arcade boards (Tron, Discs of Tron, Tapper, etc.) run natively at 30.06 Hz;
        // some mame_libretro builds erroneously report 60 Hz, doubling game speed.
        string romStemLower = Path.GetFileNameWithoutExtension(game.RomPath).ToLowerInvariant();
        _host.TargetFpsOverride = (isArcade && isMameCurrent && IsMidwayMcr30HzGame(romStemLower))
            ? 30.06
            : null;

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
        else if (isArcade)
        {
            // Keep raster Arcade games at pure native resolution (240p/288p) without baked MAME cabinet bezels;
            // the v1.7 2-layer Bezel Engine renders the bezel separately in GameOverlayImage above GameImage.
            if (isMameCurrent)
            {
                EnsureMameCurrentNoArtworkConfig(biosDir);
                options["mame_read_config"] = "enabled";
            }
            else if (coreFileName.Contains("mame2003", StringComparison.OrdinalIgnoreCase))
            {
                options["mame2003-plus_display_artwork"] = "disabled";
            }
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
        HwConfigBtn.Visibility = AppSettings.SupportsHardwareConfig(system.Id) ? Visibility.Visible : Visibility.Collapsed;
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
        _cursorLocked = _trackballActive && App.Library.Settings.TrackballExclusiveCapture;
        _rawMouse.IsActive = _trackballActive && (_cursorLocked || !App.Library.Settings.TrackballExclusiveCapture);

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

        string launchRomPath = game.RomPath;
        if (string.Equals(system.Id, "apple2gs", StringComparison.OrdinalIgnoreCase))
        {
            launchRomPath = BuildAppleIigsMameCmdFile(game.RomPath, biosDir, savesDir, options);
        }

        bool loadedState = false;
        await Task.Run(() =>
        {
            _host.LoadAndStart(
                coreDllPath,
                launchRomPath,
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
        else if (_cursorLocked)
            ShowToast("Mouse catturato — premi F8 per liberarlo (HUD)");

        if (_psxDualShockActive || isArcade)
        {
            _host.SetControllerPortDevice(0, LibretroNative.RETRO_DEVICE_ANALOG);
            _host.SetControllerPortDevice(1, LibretroNative.RETRO_DEVICE_ANALOG);
        }

        if (!string.IsNullOrEmpty(game.RomPath))
        {
            game.LastPlayed = DateTime.Now;
            game.PlayCount++;
            App.Library.RecordPlayedGame(game);
            App.Library.Save();
        }

        var diskStatus = _host.GetDiskStatus();
        DiskBtn.Visibility = diskStatus.HasControl ? Visibility.Visible : Visibility.Collapsed;
        InitSlotDiskNames(game.RomPath, game.Title);
        InitSystemLeds(system, game, diskStatus);

        bool supportsCrtTvAudio = !system.IsVectorDisplay
            && system.DefaultVideoFilter != VideoFilterMode.LcdGrid
            && system.DefaultVideoFilter != VideoFilterMode.CrtArcade
            && system.Id is not ("dos" or "scummvm");
        CrtAudioBtn.Visibility = supportsCrtTvAudio ? Visibility.Visible : Visibility.Collapsed;
        _host.SetCrtAudioFilter(supportsCrtTvAudio && App.Library.Settings.CrtAudioFilter);
        UpdateCrtAudioButtonVisuals();

        UpdatePauseVisuals(false);
        TriggerCrtWarmupIfEligible();
        _fpsTimer.Start();
        if (SystemLedsBezel.Visibility == Visibility.Visible)
            _ledTimer.Start();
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
        _ledTimer.Stop();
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
        HwConfigBtn.Visibility = Visibility.Collapsed;
        _pcKeyboardActive = false;
        _host.PcKeyboardMode = false;
        _slotDiskNames.Clear();
        Array.Clear(_amigaDrivePaths);
        Array.Clear(_amigaDriveLabels);
        _amigaHddPath = null;
        _amigaHddLabel = null;
        _selectedAmigaDrive = 0;
        _amigaDrivesDirty = false;
        if (!_isReloadingInPlace)
            CleanupAmigaTempFiles();
        DiskBtn.Visibility = Visibility.Collapsed;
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
        _bezelReflection.Reset();
        _bezelReflectionKey = null;
        BezelReflectionImage.Source = null;
        BezelReflectionImage.Visibility = Visibility.Collapsed;
        _crtScreenEffects.Reset();
        CrtBloomImage.Source = null;
        CrtBloomImage.Visibility = Visibility.Collapsed;
        CrtGlassGlareImage.Source = null;
        CrtGlassGlareImage.Visibility = Visibility.Collapsed;
        _activeBezelLayout = null;
        _activeOverlayPath = null;
        _activeDeviceBezelImage = null;
        ResetGameImageLayout();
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
        _rfTuning = Math.Clamp(s.RfTuning, 0.0, 1.0);
        _rfNoise = Math.Clamp(s.RfNoise, 0.0, 1.0);
        _rfChromaGhost = Math.Clamp(s.RfChromaGhost, 0.0, 1.0);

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

    private void OnHostVideoFrameAvailable()
    {
        if (Interlocked.Exchange(ref _framePending, 1) == 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Render, PresentPendingFrame);
    }

    private void PresentPendingFrame()
    {
        Interlocked.Exchange(ref _framePending, 0);
        if (!_host.IsRunning) return;

        if (!_host.TryAcquireDisplayFrame(out byte[]? uiBgra, out int width, out int height) || uiBgra == null)
            return;

        try
        {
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
                if (_activeBezelLayout is { Kind: BezelKind.CabinetBezel } &&
                    _currentSystem?.Id == "arcade" &&
                    _currentGame != null &&
                    !string.Equals(_activeBezelLayout.SourceName, "Custom", StringComparison.OrdinalIgnoreCase))
                {
                    bool isVert = _bitmapAspect < 0.95;
                    if (_activeBezelLayout.IsVerticalScreen != isVert)
                    {
                        _activeBezelLayout = App.Library.Overlays.ResolveBezelLayout(_currentGame, App.Library.Settings, isVert);
                        _activeOverlayPath = _activeBezelLayout?.ImagePath;
                        ApplyOverlayVisualState();
                    }
                    else
                    {
                        SyncOverlayImageBounds();
                    }
                }
                else
                {
                    SyncShaderSizes();
                }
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
                    Marshal.Copy(uiBgra, 0, wb.BackBuffer, totalBytes);
                }
                else
                {
                    IntPtr dst = wb.BackBuffer;
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(uiBgra, y * srcStride, IntPtr.Add(dst, y * dstStride), srcStride);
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

            if (_bezelReflection.IsReady && BezelReflectionImage.Visibility == Visibility.Visible)
                _bezelReflection.UpdateFromFrame(uiBgra, width, height, _bezelReflectionIntensity, _bezelReflectionSoftness);

            if (CrtBloomImage.Visibility == Visibility.Visible)
                _crtScreenEffects.UpdateBloomFromFrame(uiBgra, width, height, _crtBloom, _crtBloomSpread);

            if (_isVectorActive && _activeShader != null &&
                _currentVectorStyle != VectorDisplayStyle.VectorClean &&
                _beamFlicker > 0.001)
            {
                _vectorFlickerPhase = (_vectorFlickerPhase + 1.13) % 6283.185;
                _activeShader.FlickerPhase = _vectorFlickerPhase;
            }
            else if (!_isVectorActive && _currentFilter == VideoFilterMode.CrtRfAntenna && _activeShader != null)
            {
                _rfPhase = (_rfPhase + 0.09) % 6283.185;
                _activeShader.FlickerPhase = _rfPhase;
            }
            else if (!_isVectorActive && _currentFilter == VideoFilterMode.CrtScanlines && _activeShader != null && IsAmigaNativeRowsActive())
            {
                _interlaceField = -_interlaceField;
                _activeShader.OverlayParams = new Point(_interlaceField, _interlaceFlicker);
            }
        }
        finally
        {
            _host.ReleaseDisplayFrame();
        }
    }

    private void GameImage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SyncShaderSizes();
        SyncCrtScreenEffectBounds();
        SyncOverlayImageBounds();
    }

    private void SyncCrtScreenEffectBounds()
    {
        if (GameImage.ActualWidth > 1 && GameImage.ActualHeight > 1)
        {
            CrtBloomImage.Width = GameImage.ActualWidth;
            CrtBloomImage.Height = GameImage.ActualHeight;
            CrtGlassGlareImage.Width = GameImage.ActualWidth;
            CrtGlassGlareImage.Height = GameImage.ActualHeight;
        }
    }

    private void SyncShaderSizes()
    {
        if (_activeShader == null) return;
        double dpiX = 1.0, dpiY = 1.0;
        var ps = PresentationSource.FromVisual(this);
        if (ps?.CompositionTarget != null)
        {
            dpiX = ps.CompositionTarget.TransformToDevice.M11;
            dpiY = ps.CompositionTarget.TransformToDevice.M22;
        }
        double srcW = _bitmap?.PixelWidth > 0 ? _bitmap.PixelWidth : 256;
        double srcH = _bitmap?.PixelHeight > 0 ? _bitmap.PixelHeight : 224;
        double dipW = GameImage.ActualWidth > 1 ? GameImage.ActualWidth : Math.Max(ActualWidth, 800);
        double dipH = GameImage.ActualHeight > 1 ? GameImage.ActualHeight : Math.Max(ActualHeight, 600);
        double outW = Math.Max(1.0, Math.Round(dipW * dpiX));
        double outH = Math.Max(1.0, Math.Round(dipH * dpiY));
        _activeShader.SourceSize = new Point(srcW, srcH);
        _activeShader.OutputSize = new Point(outW, outH);
    }

    private void GameRenderSurface_SizeChanged(object sender, SizeChangedEventArgs e) =>
        SyncOverlayImageBounds();

    private void ResetGameImageLayout()
    {
        GameViewportBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        GameViewportBox.VerticalAlignment = VerticalAlignment.Stretch;
        GameViewportBox.Margin = new Thickness(0);
        GameViewportBox.ClearValue(WidthProperty);
        GameViewportBox.ClearValue(HeightProperty);

        GameImage.HorizontalAlignment = HorizontalAlignment.Center;
        GameImage.VerticalAlignment = VerticalAlignment.Center;
        GameImage.Margin = new Thickness(0);
        GameImage.ClearValue(WidthProperty);
        GameImage.ClearValue(HeightProperty);
        GameImage.Stretch = App.Library.Settings.MaintainAspectRatio ? Stretch.Uniform : Stretch.Fill;
    }

    private void SyncOverlayImageBounds()
    {
        if (GameOverlayImage.Visibility != Visibility.Visible || GameOverlayImage.Source == null)
        {
            ResetGameImageLayout();
            return;
        }

        if (_activeBezelLayout is { Kind: BezelKind.CabinetBezel } bezel && !_suppressBezelFrameInWindow)
        {
            double availW = GameRenderSurface.ActualWidth > 1 ? GameRenderSurface.ActualWidth : ActualWidth;
            double availH = GameRenderSurface.ActualHeight > 1 ? GameRenderSurface.ActualHeight : ActualHeight;
            if (availW <= 1 || availH <= 1) return;

            double bezelAspect = bezel.BezelAspectRatio;
            double bezelW, bezelH;
            if (availW / availH > bezelAspect)
            {
                bezelH = availH;
                bezelW = bezelH * bezelAspect;
            }
            else
            {
                bezelW = availW;
                bezelH = bezelW / bezelAspect;
            }

            double bezelLeft = (availW - bezelW) * 0.5;
            double bezelTop = (availH - bezelH) * 0.5;

            GameOverlayImage.Stretch = Stretch.Uniform;
            GameOverlayImage.Width = bezelW;
            GameOverlayImage.Height = bezelH;
            GameOverlayImage.HorizontalAlignment = HorizontalAlignment.Center;
            GameOverlayImage.VerticalAlignment = VerticalAlignment.Center;

            BezelReflectionImage.Stretch = Stretch.Uniform;
            BezelReflectionImage.Width = bezelW;
            BezelReflectionImage.Height = bezelH;
            BezelReflectionImage.HorizontalAlignment = HorizontalAlignment.Center;
            BezelReflectionImage.VerticalAlignment = VerticalAlignment.Center;

            double winLeft = bezelLeft + bezel.ScreenRect.X * bezelW;
            double winTop = bezelTop + bezel.ScreenRect.Y * bezelH;
            double winW = Math.Max(1, bezel.ScreenRect.Width * bezelW);
            double winH = Math.Max(1, bezel.ScreenRect.Height * bezelH);

            GameViewportBox.HorizontalAlignment = HorizontalAlignment.Left;
            GameViewportBox.VerticalAlignment = VerticalAlignment.Top;
            GameViewportBox.Margin = new Thickness(winLeft, winTop, 0, 0);
            GameViewportBox.Width = winW;
            GameViewportBox.Height = winH;

            GameImage.HorizontalAlignment = HorizontalAlignment.Center;
            GameImage.VerticalAlignment = VerticalAlignment.Center;
            GameImage.Margin = new Thickness(0);
            GameImage.ClearValue(WidthProperty);
            GameImage.ClearValue(HeightProperty);
            GameImage.Stretch = App.Library.Settings.MaintainAspectRatio ? Stretch.Uniform : Stretch.Fill;
            SyncShaderSizes();
            return;
        }

        ResetGameImageLayout();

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
        DiskPopup.Visibility = Visibility.Collapsed;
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
            bool withEffects = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 || App.Library.Settings.CaptureFilteredScreenshots;
            TakeScreenshot(withEffects);
            e.Handled = true;
            return;
        }
        if (key == Key.F8 && _trackballActive)
        {
            _cursorLocked = !_cursorLocked;
            UpdateCursorCaptureState();
            ShowToast(_cursorLocked
                ? "Cursore catturato — tracking mouse attivo (F8 per rilasciare)"
                : "Cursore rilasciato — tracking mouse in pausa (F8 per riattivare)");
            e.Handled = true;
            return;
        }
        if (key == Key.F9 && DiskBtn.Visibility == Visibility.Visible)
        {
            DiskMenu_Click(this, new RoutedEventArgs());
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
        bool withEffects = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 || App.Library.Settings.CaptureFilteredScreenshots;
        TakeScreenshot(withEffects);
    }

    private void TakeScreenshot(bool withEffects)
    {
        CloseAllPopups();
        if (_currentGame == null) return;
        var frame = withEffects
            ? (CaptureRenderedViewportFrame() ?? _host.CaptureCurrentFrame())
            : _host.CaptureCurrentFrame();
        var shot = App.Library.SaveScreenshot(_currentGame, frame);
        string okMsg = withEffects ? "✓ Screenshot (con effetti CRT) salvato" : "✓ Screenshot salvato in Libreria";
        ShowToast(shot != null ? okMsg : "Impossibile catturare screenshot", isError: shot == null);
        Focus();
    }

    private (byte[] bgra, int width, int height)? CaptureRenderedViewportFrame()
    {
        int w = Math.Max(1, (int)Math.Round(GameRenderSurface.ActualWidth));
        int h = Math.Max(1, (int)Math.Round(GameRenderSurface.ActualHeight));
        if (w <= 1 || h <= 1) return null;

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(GameRenderSurface);
        var bgra = new byte[w * h * 4];
        rtb.CopyPixels(bgra, w * 4, 0);
        for (int i = 3; i < bgra.Length; i += 4)
            bgra[i] = 255;
        return (bgra, w, h);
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
            if (IsBezelReflectionEligible() && GameOverlayImage.Visibility == Visibility.Visible)
                AppendBezelReflectionEditorToFilterPopup();
            return;
        }

        var options = new (VideoFilterMode mode, string title, string subtitle)[]
        {
            (VideoFilterMode.NearestPixel,   "Pixel Perfetto",     "Scalatura grezza senza sfocature"),
            (VideoFilterMode.SmoothBilinear, "Sharp Bilinear",     "Pixel nitidi anti-sfarfallio (GPU)"),
            (VideoFilterMode.Bicubic,        "Bicubico HD",        "Upscaling morbido Catmull-Rom 16-tap"),
            (VideoFilterMode.CrtScanlines,   "CRT Trinitron",      "Scanlines Gaussiane + Aperture Grille"),
            (VideoFilterMode.CrtArcade,      "CRT Arcade PVM",     "Slot Mask + Curvatura + Bloom"),
            (VideoFilterMode.CrtRfAntenna,   "CRT Antenna RF",     "Cavo coassiale + Neve + Ghosting"),
            (VideoFilterMode.LcdGrid,        "LCD Portatile",      "Griglia pixel + subpixel RGB"),
            (VideoFilterMode.LedVisor,       "Visore LED",         "Micro-spaziatura 224 LED + alone ottico")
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

        if (_currentFilter == VideoFilterMode.CrtRfAntenna)
            AppendRfEditorToFilterPopup();
        else if (_currentFilter == VideoFilterMode.CrtScanlines && IsAmigaNativeRowsActive())
            AppendInterlaceEditorToFilterPopup();

        if (IsCrtRasterFilterActive() || IsLedVisorFilterActive())
            AppendCrtTubeEffectsEditorToFilterPopup();

        if (IsBezelReflectionEligible() && GameOverlayImage.Visibility == Visibility.Visible)
            AppendBezelReflectionEditorToFilterPopup();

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

    private void AppendRfEditorToFilterPopup()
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
            Text = "Calibrazione Segnale Antenna RF",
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

        var (tuningSlider, _) = AddPopupBeamRow("Sintonia Fine (Deriva)", 0.00, 1.00, 0.02, _rfTuning,
            v => $"{Math.Round(v * 100):0}%",
            v =>
            {
                _rfTuning = v;
                App.Library.Settings.RfTuning = v;
                ApplyLiveRfParameters();
            });

        var (noiseSlider, _) = AddPopupBeamRow("Neve / Rumore RF", 0.00, 1.00, 0.02, _rfNoise,
            v => $"{Math.Round(v * 100):0}%",
            v =>
            {
                _rfNoise = v;
                App.Library.Settings.RfNoise = v;
                ApplyLiveRfParameters();
            });

        var (chromaSlider, _) = AddPopupBeamRow("Sbavatura & Ghost", 0.00, 1.00, 0.02, _rfChromaGhost,
            v => $"{Math.Round(v * 100):0}%",
            v =>
            {
                _rfChromaGhost = v;
                App.Library.Settings.RfChromaGhost = v;
                ApplyLiveRfParameters();
            });

        resetBtn.Click += (_, _) =>
        {
            _rfTuning = AppSettings.DefaultRfTuning;
            _rfNoise = AppSettings.DefaultRfNoise;
            _rfChromaGhost = AppSettings.DefaultRfChromaGhost;
            App.Library.Settings.RfTuning = _rfTuning;
            App.Library.Settings.RfNoise = _rfNoise;
            App.Library.Settings.RfChromaGhost = _rfChromaGhost;
            tuningSlider.Value = _rfTuning;
            noiseSlider.Value = _rfNoise;
            chromaSlider.Value = _rfChromaGhost;
            ApplyLiveRfParameters();
            App.Library.Save();
        };
    }

    private void ApplyLiveRfParameters()
    {
        if (_activeShader != null && !_isVectorActive && _currentFilter == VideoFilterMode.CrtRfAntenna)
            _activeShader.BeamSettings = new Point3D(_rfTuning, _rfNoise, _rfChromaGhost);
        App.Library.ScheduleSave();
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

    private static string BuildAppleIigsMameCmdFile(
        string romPath,
        string biosDir,
        string savesDir,
        Dictionary<string, string> options)
    {
        if (!string.IsNullOrWhiteSpace(romPath) &&
            string.Equals(Path.GetExtension(romPath), ".cmd", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(romPath))
            return romPath;

        string driver = "apple2gs";
        if (options.TryGetValue("openemu_apple2gs_model", out string? drv) && !string.IsNullOrWhiteSpace(drv))
            driver = drv.Trim();

        string ram = "4m";
        if (options.TryGetValue("openemu_apple2gs_ram", out string? rVal) && !string.IsNullOrWhiteSpace(rVal))
            ram = rVal.Trim();

        // Strip OpenEmuWin-only keys before passing core options to MAME
        options.Remove("openemu_apple2gs_model");
        options.Remove("openemu_apple2gs_ram");
        options.Remove("openemu_apple2gs_bezel");

        var args = new List<string>
        {
            driver,
            "-rp", $"\"{biosDir}\"",
            "-ramsize", ram
        };

        if (!string.IsNullOrWhiteSpace(romPath) && File.Exists(romPath))
        {
            string ext = Path.GetExtension(romPath).ToLowerInvariant();
            long sizeBytes = 0;
            try { sizeBytes = new FileInfo(romPath).Length; } catch { }

            if (ext is ".dsk" or ".do")
            {
                args.Add("-flop1");
                args.Add($"\"{romPath}\"");
            }
            else if (ext == ".hdv" || ((ext is ".po" or ".2mg") && sizeBytes > 1_200_000))
            {
                args.Add("-sl7");
                args.Add("cffa2");
                args.Add("-hard1");
                args.Add($"\"{romPath}\"");
            }
            else
            {
                args.Add("-flop3");
                args.Add($"\"{romPath}\"");
            }
        }

        string cmdDir = Path.Combine(savesDir, "_mame_cmd");
        Directory.CreateDirectory(cmdDir);
        string cmdPath = Path.Combine(cmdDir, "apple2gs_launch.cmd");
        File.WriteAllText(cmdPath, string.Join(" ", args));
        return cmdPath;
    }

    private static void EnsureMameCurrentNoArtworkConfig(string biosDir)
    {
        try
        {
            string iniDir = Path.Combine(biosDir, "mame", "ini");
            Directory.CreateDirectory(iniDir);
            File.WriteAllText(Path.Combine(iniDir, "mame.ini"),
                "use_bezels 0\nuse_overlays 0\nuse_backdrops 0\nuse_cpanel 0\nuse_marquee 0\n");
        }
        catch { }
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
            UpdateCrtScreenEffectsVisualState();
            return;
        }

        _host.SetSeparateStaticBackdrop(false);
        _host.SetVectorPersistence(false);

        FilterLabel.Text = _currentFilter switch
        {
            VideoFilterMode.NearestPixel => "Pixel",
            VideoFilterMode.SmoothBilinear => "Sharp",
            VideoFilterMode.Bicubic => "Bicubico",
            VideoFilterMode.CrtScanlines => "CRT",
            VideoFilterMode.CrtArcade => "PVM",
            VideoFilterMode.CrtRfAntenna => "RF",
            VideoFilterMode.LcdGrid => "LCD",
            VideoFilterMode.LedVisor => "LED",
            _ => "Pixel"
        };

        // Keep WPF input surface unblurred (NearestNeighbor) for raster shaders so s0 preserves exact texel values
        // and each ps_3_0 shader performs its own linear-light subpixel/cubic/CRT reconstruction cleanly.
        RenderOptions.SetBitmapScalingMode(GameImage, BitmapScalingMode.NearestNeighbor);

        try
        {
            _activeShader = RetroShaderEffect.CreateForMode(_currentFilter);
            if (_activeShader != null && _currentFilter == VideoFilterMode.CrtRfAntenna)
            {
                _activeShader.BeamSettings = new Point3D(_rfTuning, _rfNoise, _rfChromaGhost);
                _activeShader.FlickerPhase = _rfPhase;
            }
            else if (_activeShader != null && _currentFilter == VideoFilterMode.CrtScanlines)
            {
                bool nativeRows = IsNativeRowsComputerActive();
                bool amigaInterlace = IsAmigaNativeRowsActive();
                _interlaceFlicker = Math.Clamp(App.Library.Settings.InterlaceFlicker, 0.0, 1.0);
                _activeShader.FlickerPhase = nativeRows ? 1.0 : 0.0;
                _activeShader.OverlayParams = new Point(_interlaceField, amigaInterlace ? _interlaceFlicker : 0.0);
            }
            GameImage.Effect = _activeShader;
            SyncShaderSizes();
        }
        catch
        {
            _activeShader = null;
            GameImage.Effect = null;
        }
        UpdateCrtScreenEffectsVisualState();
    }

    private bool IsCrtRasterFilterActive()
    {
        return !_isVectorActive &&
               (_currentFilter == VideoFilterMode.CrtScanlines ||
                _currentFilter == VideoFilterMode.CrtArcade ||
                _currentFilter == VideoFilterMode.CrtRfAntenna);
    }

    private bool IsLedVisorFilterActive()
    {
        return !_isVectorActive && _currentFilter == VideoFilterMode.LedVisor;
    }

    private void UpdateCrtScreenEffectsVisualState()
    {
        string? gameId = _currentGame?.Id;
        bool isLed = IsLedVisorFilterActive();
        bool isCrt = IsCrtRasterFilterActive();

        _crtBloom = isLed
            ? App.Library.Settings.GetEffectiveLedVisorGlow(gameId)
            : App.Library.Settings.GetEffectiveCrtBloom(gameId);
        _crtBloomSpread = isLed
            ? App.Library.Settings.GetEffectiveLedVisorSpread(gameId)
            : App.Library.Settings.GetEffectiveCrtBloomSpread(gameId);
        _crtGlassGlare = isCrt ? App.Library.Settings.GetEffectiveCrtGlassGlare(gameId) : 0.0;

        if (isCrt || isLed)
        {
            CrtBloomImage.Source = _crtScreenEffects.BloomBitmap;
            CrtBloomImage.Visibility = _crtBloom > 0.005 ? Visibility.Visible : Visibility.Collapsed;
            if (_crtBloom <= 0.005)
                _crtScreenEffects.ClearBloom();

            if (isCrt)
            {
                CrtGlassGlareImage.Source = CrtScreenEffectsEngine.GetGlassGlareBitmap();
                CrtGlassGlareImage.Opacity = _crtGlassGlare;
                CrtGlassGlareImage.Visibility = _crtGlassGlare > 0.005 ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                CrtGlassGlareImage.Visibility = Visibility.Collapsed;
            }
            SyncCrtScreenEffectBounds();
        }
        else
        {
            CrtBloomImage.Visibility = Visibility.Collapsed;
            _crtScreenEffects.ClearBloom();
            CrtGlassGlareImage.Visibility = Visibility.Collapsed;
        }
    }

    private void AppendCrtTubeEffectsEditorToFilterPopup()
    {
        FilterOptionsPanel.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Height = 1,
            Fill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            Margin = new Thickness(6, 8, 6, 6)
        });

        string? gameId = _currentGame?.Id;
        bool isLed = IsLedVisorFilterActive();
        bool hasOverride = App.Library.Settings.HasGameCrtOverride(gameId);
        string sectionBase = isLed ? "Visore LED" : "Tubo CRT";

        var headerGrid = new Grid { Margin = new Thickness(8, 0, 8, 6) };
        var titleBlock = new TextBlock
        {
            Text = hasOverride ? $"{sectionBase} (Personalizzato)" : $"{sectionBase} (Predefinito)",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(hasOverride ? Color.FromRgb(120, 184, 255) : Color.FromRgb(220, 226, 238)),
            VerticalAlignment = VerticalAlignment.Center
        };
        headerGrid.Children.Add(titleBlock);
        var resetBtn = new Button
        {
            Content = "Usa globali",
            Focusable = false,
            Style = (Style)FindResource("ToolbarButtonStyle"),
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 10.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            ToolTip = "Rimuove la personalizzazione di questo gioco e usa i valori globali di Preferenze → Gioco"
        };
        headerGrid.Children.Add(resetBtn);
        FilterOptionsPanel.Children.Add(headerGrid);

        _crtBloom = isLed
            ? App.Library.Settings.GetEffectiveLedVisorGlow(gameId)
            : App.Library.Settings.GetEffectiveCrtBloom(gameId);
        _crtBloomSpread = isLed
            ? App.Library.Settings.GetEffectiveLedVisorSpread(gameId)
            : App.Library.Settings.GetEffectiveCrtBloomSpread(gameId);
        _crtGlassGlare = isLed ? 0.0 : App.Library.Settings.GetEffectiveCrtGlassGlare(gameId);

        void MarkCustomHeader()
        {
            titleBlock.Text = $"{sectionBase} (Personalizzato)";
            titleBlock.Foreground = new SolidColorBrush(Color.FromRgb(120, 184, 255));
        }

        var (bloomSlider, _) = AddPopupBeamRow(isLed ? "Alone / Glow LED" : "Bloom / Glow Fosfori", 0.00, 1.00, 0.01, _crtBloom,
            v => v <= 0.005 ? "Spento" : $"{Math.Round(v * 100):0}%",
            v =>
            {
                _crtBloom = v;
                if (!string.IsNullOrEmpty(gameId))
                {
                    App.Library.Settings.SetGameCrtOverride(gameId, ov => ov.CrtBloom = v);
                    MarkCustomHeader();
                }
                else
                {
                    App.Library.Settings.CrtBloom = v;
                }
                UpdateCrtScreenEffectsVisualState();
                App.Library.ScheduleSave();
            });

        var (bloomSpreadSlider, _) = AddPopupBeamRow(isLed ? "Diffusione Alone LED" : "Diffusione Bloom", 0.00, 1.00, 0.05, _crtBloomSpread,
            v => v <= 0.15 ? "Stretto" : (v >= 0.85 ? "Ampio" : $"{Math.Round(v * 100):0}%"),
            v =>
            {
                _crtBloomSpread = v;
                if (!string.IsNullOrEmpty(gameId))
                {
                    App.Library.Settings.SetGameCrtOverride(gameId, ov => ov.CrtBloomSpread = v);
                    MarkCustomHeader();
                }
                else
                {
                    App.Library.Settings.CrtBloomSpread = v;
                }
                App.Library.ScheduleSave();
            });

        Slider? glareSlider = null;
        if (!isLed)
        {
            (glareSlider, _) = AddPopupBeamRow("Riflesso Vetro CRT", 0.00, 1.00, 0.05, _crtGlassGlare,
                v => v <= 0.01 ? "Spento" : $"{Math.Round(v * 100):0}%",
                v =>
                {
                    _crtGlassGlare = v;
                    if (!string.IsNullOrEmpty(gameId))
                    {
                        App.Library.Settings.SetGameCrtOverride(gameId, ov => ov.CrtGlassGlare = v);
                        MarkCustomHeader();
                    }
                    else
                    {
                        App.Library.Settings.CrtGlassGlare = v;
                    }
                    UpdateCrtScreenEffectsVisualState();
                    App.Library.ScheduleSave();
                });
        }

        resetBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(gameId))
                App.Library.Settings.ClearGameCrtOverride(gameId);
            else if (isLed)
            {
                App.Library.Settings.LedVisorGlow = AppSettings.DefaultLedVisorGlow;
                App.Library.Settings.LedVisorSpread = AppSettings.DefaultLedVisorSpread;
            }
            else
            {
                App.Library.Settings.CrtBloom = AppSettings.DefaultCrtBloom;
                App.Library.Settings.CrtBloomSpread = AppSettings.DefaultCrtBloomSpread;
                App.Library.Settings.CrtGlassGlare = AppSettings.DefaultCrtGlassGlare;
            }
            _crtBloom = isLed
                ? App.Library.Settings.GetEffectiveLedVisorGlow(gameId)
                : App.Library.Settings.GetEffectiveCrtBloom(gameId);
            _crtBloomSpread = isLed
                ? App.Library.Settings.GetEffectiveLedVisorSpread(gameId)
                : App.Library.Settings.GetEffectiveCrtBloomSpread(gameId);
            _crtGlassGlare = isLed ? 0.0 : App.Library.Settings.GetEffectiveCrtGlassGlare(gameId);
            bloomSlider.Value = _crtBloom;
            bloomSpreadSlider.Value = _crtBloomSpread;
            if (glareSlider != null)
                glareSlider.Value = _crtGlassGlare;
            titleBlock.Text = $"{sectionBase} (Predefinito)";
            titleBlock.Foreground = new SolidColorBrush(Color.FromRgb(220, 226, 238));
            UpdateCrtScreenEffectsVisualState();
            App.Library.ScheduleSave();
        };
    }

    private void AppendInterlaceEditorToFilterPopup()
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
            Text = "CRT Interlacciato (512i)",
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

        _interlaceFlicker = Math.Clamp(App.Library.Settings.InterlaceFlicker, 0.0, 1.0);
        var (flickerSlider, _) = AddPopupBeamRow("Vibrazione / Flicker", 0.00, 1.00, 0.05, _interlaceFlicker,
            v => v <= 0.01 ? "Spento" : $"{Math.Round(v * 100):0}%",
            v =>
            {
                _interlaceFlicker = v;
                App.Library.Settings.InterlaceFlicker = v;
                if (_activeShader != null && _currentFilter == VideoFilterMode.CrtScanlines)
                    _activeShader.OverlayParams = new Point(_interlaceField, _interlaceFlicker);
                App.Library.ScheduleSave();
            });

        resetBtn.Click += (_, _) =>
        {
            _interlaceFlicker = AppSettings.DefaultInterlaceFlicker;
            App.Library.Settings.InterlaceFlicker = _interlaceFlicker;
            flickerSlider.Value = _interlaceFlicker;
            if (_activeShader != null && _currentFilter == VideoFilterMode.CrtScanlines)
                _activeShader.OverlayParams = new Point(_interlaceField, _interlaceFlicker);
            App.Library.ScheduleSave();
        };
    }

    private bool IsBezelReflectionEligible()
    {
        return _activeBezelLayout is { Kind: BezelKind.CabinetBezel } &&
               !_suppressBezelFrameInWindow &&
               _currentSystem != null &&
               _currentSystem.DefaultVideoFilter != VideoFilterMode.LcdGrid &&
               !string.Equals(_currentSystem.Id, "virtualboy", StringComparison.OrdinalIgnoreCase) &&
               _currentFilter != VideoFilterMode.LcdGrid;
    }

    private void RebuildBezelReflectionNow()
    {
        if (GameOverlayImage.Source is not BitmapSource bmp || _activeBezelLayout == null || !IsBezelReflectionEligible())
            return;
        var family = BezelReflectionEngine.DetectFamily(_activeBezelLayout.SourceName, _activeOverlayPath, _currentSystem?.Id == "arcade");
        string key = $"{(_activeOverlayPath ?? "_device")}|{bmp.PixelWidth}x{bmp.PixelHeight}|{_activeBezelLayout.ScreenRect.X:F3},{_activeBezelLayout.ScreenRect.Y:F3},{_activeBezelLayout.ScreenRect.Width:F3},{_activeBezelLayout.ScreenRect.Height:F3}|q{_bezelReflectionQuality}|s{_bezelReflectionSpread:F2}|f{family}";
        _bezelReflection.PrepareForBezel(bmp, _activeBezelLayout.ScreenRect, _bezelReflectionQuality, _bezelReflectionSpread, family);
        _bezelReflectionKey = key;
        BezelReflectionImage.Source = _bezelReflection.ReflectionBitmap;
        BezelReflectionImage.Visibility = _bezelReflection.IsReady && _bezelReflectionIntensity > 0.005
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (_bezelReflectionIntensity <= 0.005)
            _bezelReflection.ClearOutput();
    }

    private void AppendBezelReflectionEditorToFilterPopup()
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
            Text = "Riflesso Cornice Bezel",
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

        _bezelReflectionIntensity = Math.Clamp(App.Library.Settings.BezelReflectionIntensity, 0.0, 1.0);
        _bezelReflectionSoftness = Math.Clamp(App.Library.Settings.BezelReflectionSoftness, 0.0, 1.0);
        _bezelReflectionSpread = Math.Clamp(App.Library.Settings.BezelReflectionSpread, 0.50, 1.50);
        _bezelReflectionQuality = Math.Clamp(App.Library.Settings.BezelReflectionQuality, 0, 3);

        var (reflSlider, _) = AddPopupBeamRow("Luminosità", 0.00, 1.00, 0.05, _bezelReflectionIntensity,
            v => v <= 0.01 ? "Spento" : $"{Math.Round(v * 100):0}%",
            v =>
            {
                _bezelReflectionIntensity = v;
                App.Library.Settings.BezelReflectionIntensity = v;
                if (_bezelReflection.IsReady)
                {
                    BezelReflectionImage.Visibility = v > 0.005 ? Visibility.Visible : Visibility.Collapsed;
                    if (v <= 0.005)
                        _bezelReflection.ClearOutput();
                }
                App.Library.ScheduleSave();
            });

        var (softSlider, _) = AddPopupBeamRow("Sfocatura plastica", 0.00, 1.00, 0.05, _bezelReflectionSoftness,
            v => v <= 0.15 ? "Lucida" : (v >= 0.85 ? "Opaca" : $"{Math.Round(v * 100):0}%"),
            v =>
            {
                _bezelReflectionSoftness = v;
                App.Library.Settings.BezelReflectionSoftness = v;
                App.Library.ScheduleSave();
            });

        var (spreadSlider, _) = AddPopupBeamRow("Ampiezza", 0.50, 1.50, 0.05, _bezelReflectionSpread,
            v => $"{Math.Round(v * 100):0}%",
            v =>
            {
                _bezelReflectionSpread = v;
                App.Library.Settings.BezelReflectionSpread = v;
                RebuildBezelReflectionNow();
                App.Library.ScheduleSave();
            });

        // Quality / resolution pill bar (384p / 576p / 768p / 1024p)
        var qualRow = new StackPanel { Margin = new Thickness(8, 2, 8, 4) };
        qualRow.Children.Add(new TextBlock
        {
            Text = "Risoluzione mappa riflessi",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(185, 192, 206)),
            Margin = new Thickness(0, 0, 0, 4)
        });
        var qualGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5 };
        string[] qualLabels = { "384p", "576p", "768p", "1024p", "2048p" };
        var qualBtns = new Button[5];

        void StyleQualityButtons()
        {
            for (int q = 0; q < 5; q++)
            {
                bool active = q == _bezelReflectionQuality;
                qualBtns[q].Background = new SolidColorBrush(active ? Color.FromRgb(45, 118, 218) : Color.FromRgb(38, 42, 54));
                qualBtns[q].BorderBrush = new SolidColorBrush(active ? Color.FromRgb(95, 165, 255) : Color.FromRgb(64, 70, 86));
                qualBtns[q].Foreground = Brushes.White;
            }
        }

        for (int q = 0; q < 5; q++)
        {
            int chosenQ = q;
            var qb = new Button
            {
                Content = qualLabels[q],
                Focusable = false,
                FontSize = 10,
                Height = 24,
                Margin = new Thickness(q == 0 ? 0 : 1.5, 0, q == 4 ? 0 : 1.5, 0),
                Padding = new Thickness(0),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            qb.Click += (_, _) =>
            {
                if (_bezelReflectionQuality == chosenQ) return;
                _bezelReflectionQuality = chosenQ;
                App.Library.Settings.BezelReflectionQuality = chosenQ;
                StyleQualityButtons();
                RebuildBezelReflectionNow();
                App.Library.ScheduleSave();
            };
            qualBtns[q] = qb;
            qualGrid.Children.Add(qb);
        }
        StyleQualityButtons();
        qualRow.Children.Add(qualGrid);
        FilterOptionsPanel.Children.Add(qualRow);

        resetBtn.Click += (_, _) =>
        {
            _bezelReflectionIntensity = AppSettings.DefaultBezelReflectionIntensity;
            _bezelReflectionSoftness = AppSettings.DefaultBezelReflectionSoftness;
            _bezelReflectionSpread = AppSettings.DefaultBezelReflectionSpread;
            _bezelReflectionQuality = AppSettings.DefaultBezelReflectionQuality;
            App.Library.Settings.BezelReflectionIntensity = _bezelReflectionIntensity;
            App.Library.Settings.BezelReflectionSoftness = _bezelReflectionSoftness;
            App.Library.Settings.BezelReflectionSpread = _bezelReflectionSpread;
            App.Library.Settings.BezelReflectionQuality = _bezelReflectionQuality;
            reflSlider.Value = _bezelReflectionIntensity;
            softSlider.Value = _bezelReflectionSoftness;
            spreadSlider.Value = _bezelReflectionSpread;
            StyleQualityButtons();
            RebuildBezelReflectionNow();
            App.Library.ScheduleSave();
        };
    }

    private bool IsNativeRowsComputerActive()
    {
        if (_currentSystem == null) return false;
        if (_currentSystem.Id == "amiga") return IsAmigaNativeRowsActive();
        return _currentSystem.Id is "atarist" or "x68000" or "dos" or "apple2" or "apple2gs";
    }

    private bool IsAmigaNativeRowsActive()
    {
        if (_currentSystem?.Id != "amiga" || _currentGame == null)
            return false;
        var opts = new Dictionary<string, string>(_currentSystem.CoreOptions, StringComparer.OrdinalIgnoreCase);
        App.Library.Settings.ApplyHardwareOverrides(_currentSystem.Id, _currentGame.Id, opts);
        return !opts.TryGetValue("puae_video_vresolution", out string? vres) ||
               !string.Equals(vres, "single", StringComparison.OrdinalIgnoreCase);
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
            ShowToast("Menu diagnostico FBNeo (Hold Start) — su cabinati senza menu software usa MAME");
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

    private void CrtAudioToggle_Click(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        bool next = !App.Library.Settings.CrtAudioFilter;
        App.Library.Settings.CrtAudioFilter = next;
        App.Library.Save();
        _host.SetCrtAudioFilter(next);
        UpdateCrtAudioButtonVisuals();
        ShowToast(next ? "Audio TV CRT attivo" : "Audio TV CRT disattivato");
        Focus();
    }

    private void UpdateCrtAudioButtonVisuals()
    {
        if (CrtAudioLabel == null || CrtAudioBtn == null) return;
        bool on = App.Library.Settings.CrtAudioFilter;
        CrtAudioLabel.Text = on ? "TV ON" : "TV";
        CrtAudioLabel.Foreground = on
            ? new SolidColorBrush(Color.FromRgb(120, 184, 255))
            : new SolidColorBrush(Color.FromRgb(212, 216, 226));
    }

    private void TriggerCrtWarmupIfEligible()
    {
        if (!App.Library.Settings.EnableCrtWarmup) return;
        bool isCrtLike = _isVectorActive ||
            _currentFilter is VideoFilterMode.CrtScanlines or VideoFilterMode.CrtArcade or VideoFilterMode.CrtRfAntenna;
        if (!isCrtLike) return;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();

        GameImageWarmupScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.02, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        GameImageWarmupScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1.08, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        CrtWarmupFlash.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.65, 0.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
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
        _isFullscreen = isFullscreen;
        if (FullscreenLabel != null)
            FullscreenLabel.Text = isFullscreen ? "Finestra" : "Schermo";
        if (FullscreenBtn != null)
            FullscreenBtn.ToolTip = isFullscreen
                ? "Esci da schermo intero (F11 / Alt+Invio)"
                : "Schermo intero (F11 / Alt+Invio)";
        ApplyOverlayVisualState();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            SyncOverlayImageBounds();
            UpdateCursorCaptureState();
        });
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
        bool canTrack = _host.IsRunning && _trackballActive && _windowActive && !_host.IsPaused && !IsAnyPopupOpen;
        bool shouldCapture = canTrack && _cursorLocked;
        _rawMouse.IsActive = canTrack && (_cursorLocked || !App.Library.Settings.TrackballExclusiveCapture);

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

    private static readonly HashSet<string> MidwayMcr30HzPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "tron", "dotron", "solarfox", "kick", "tapper", "timber", "domino", "shollow",
        "twotiger", "journey", "kroozr", "demoderb", "spyhunt", "crater", "rampage",
        "maxrpm", "powerdrv", "stargrds", "sarge", "turbotag"
    };

    private static bool IsMidwayMcr30HzGame(string romStem)
    {
        if (string.IsNullOrWhiteSpace(romStem)) return false;
        foreach (string prefix in MidwayMcr30HzPrefixes)
        {
            if (romStem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Selects historically accurate hardware bezel variants based on the configured hardware model
    /// (Amiga, MSX, ZX Spectrum, Amstrad CPC, MS-DOS) or release year (Commodore 64: Breadbin vs C64C).
    /// </summary>
    private static string? ResolveSystemBezelOverrideKey(GameEntry game, ConsoleSystem system)
    {
        string sysId = system.Id.ToLowerInvariant();
        if (sysId == "c64")
        {
            int? year = TryResolveGameReleaseYear(game);
            return (year is >= 1975 and < 1986) ? "c64_breadbin" : null;
        }

        // Resolve effective hardware options (game override -> system default -> core default)
        var hwOpts = new Dictionary<string, string>(system.CoreOptions, StringComparer.OrdinalIgnoreCase);
        App.Library.Settings.ApplyHardwareOverrides(system.Id, game.Id, hwOpts);

        switch (sysId)
        {
            case "amiga":
            {
                if (hwOpts.TryGetValue("openemu_amiga_machine", out string? amigaMachine) &&
                    string.Equals(amigaMachine, "A1000", StringComparison.OrdinalIgnoreCase))
                    return "amiga_a1000";
                if (hwOpts.TryGetValue("puae_model", out string? model) && !string.IsNullOrWhiteSpace(model))
                {
                    if (model.StartsWith("A600", StringComparison.OrdinalIgnoreCase)) return "amiga_a600";
                    if (model.StartsWith("A40", StringComparison.OrdinalIgnoreCase)) return "amiga_a4000";
                    if (model.StartsWith("A1200", StringComparison.OrdinalIgnoreCase)) return "amiga_a1200";
                    if (model.Contains("CD32", StringComparison.OrdinalIgnoreCase)) return "amiga_cd32";
                }
                return null;
            }
            case "msx":
            {
                if (hwOpts.TryGetValue("bluemsx_msxtype", out string? msxType) && !string.IsNullOrWhiteSpace(msxType))
                {
                    if (msxType.Contains("MSX2", StringComparison.OrdinalIgnoreCase) ||
                        msxType.Contains("turbo", StringComparison.OrdinalIgnoreCase))
                        return "msx2";
                }
                return null;
            }
            case "zxspectrum":
            {
                if (hwOpts.TryGetValue("fuse_machine", out string? mach) && !string.IsNullOrWhiteSpace(mach))
                {
                    if (mach.Contains("+3", StringComparison.OrdinalIgnoreCase)) return "zxspectrum_p3";
                    if (mach.Contains("+2", StringComparison.OrdinalIgnoreCase)) return "zxspectrum_p2";
                }
                return null;
            }
            case "amstradcpc":
            {
                if (hwOpts.TryGetValue("cap32_model", out string? cpc) && !string.IsNullOrWhiteSpace(cpc))
                {
                    if (cpc.Contains("464", StringComparison.OrdinalIgnoreCase)) return "amstradcpc_464";
                }
                return null;
            }
            case "apple2":
            {
                if (hwOpts.TryGetValue("openemu_apple2_machine", out string? a2m) &&
                    string.Equals(a2m, "iic", StringComparison.OrdinalIgnoreCase))
                    return "apple2_iic";
                if (hwOpts.TryGetValue("applewin_video_mode", out string? vmode) &&
                    !string.IsNullOrWhiteSpace(vmode) &&
                    vmode.Contains("Monochrome", StringComparison.OrdinalIgnoreCase))
                    return "apple2_mono";
                if (hwOpts.TryGetValue("applewin_machine", out string? mach) &&
                    !string.IsNullOrWhiteSpace(mach) &&
                    (mach.Contains("original", StringComparison.OrdinalIgnoreCase) && !mach.Contains("//e", StringComparison.OrdinalIgnoreCase) ||
                     mach.Contains("Plus", StringComparison.OrdinalIgnoreCase)))
                    return "apple2_orig";
                return null;
            }
            case "apple2gs":
            {
                if (hwOpts.TryGetValue("openemu_apple2gs_bezel", out string? bzl) &&
                    string.Equals(bzl, "woz", StringComparison.OrdinalIgnoreCase))
                    return "apple2gs_woz";
                if (hwOpts.TryGetValue("openemu_apple2gs_model", out string? mdl) &&
                    string.Equals(mdl, "apple2gsr1", StringComparison.OrdinalIgnoreCase))
                    return "apple2gs_woz";
                return null;
            }
            case "atari800":
            {
                if (hwOpts.TryGetValue("atari800_system", out string? sys) &&
                    !string.IsNullOrWhiteSpace(sys) &&
                    sys.Contains("XE", StringComparison.OrdinalIgnoreCase))
                    return "atari800_xe";
                return null;
            }
            case "x68000":
            {
                if ((hwOpts.TryGetValue("px68k_cpuspeed", out string? spd) && !string.IsNullOrWhiteSpace(spd) && !spd.StartsWith("10", StringComparison.OrdinalIgnoreCase)) ||
                    (hwOpts.TryGetValue("px68k_ramsize", out string? ram) && !string.IsNullOrWhiteSpace(ram) && !ram.StartsWith("1", StringComparison.OrdinalIgnoreCase) && !ram.StartsWith("2", StringComparison.OrdinalIgnoreCase)))
                    return "x68000_expert";
                return null;
            }
            case "dos":
            {
                if (hwOpts.TryGetValue("openemu_dos_machine", out string? machine) && !string.IsNullOrWhiteSpace(machine))
                {
                    if (string.Equals(machine, "xt", StringComparison.OrdinalIgnoreCase))
                        return "dos_xt";
                    if (string.Equals(machine, "486", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(machine, "pentium", StringComparison.OrdinalIgnoreCase))
                        return "dos_300gl";
                    return null;
                }
                if (hwOpts.TryGetValue("dosbox_pure_cpu_type", out string? cpu) &&
                    (cpu.Contains("486", StringComparison.OrdinalIgnoreCase) ||
                     cpu.Contains("pentium", StringComparison.OrdinalIgnoreCase)))
                    return "dos_300gl";
                return null;
            }
            default:
                return null;
        }
    }

    private static int? TryResolveGameReleaseYear(GameEntry game)
    {
        try
        {
            string infoPath = Path.Combine(App.Library.BaseDataDir, "Cache", "GameInfo", $"{game.Id}.json");
            if (File.Exists(infoPath))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(infoPath));
                var root = doc.RootElement;
                foreach (string prop in new[] { "Year", "ReleaseDate" })
                {
                    if (root.TryGetProperty(prop, out var el) && el.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(el.GetString() ?? "", @"\b(19[7-9]\d|20[0-2]\d)\b");
                        if (m.Success && int.TryParse(m.Value, out int parsed))
                            return parsed;
                    }
                }
            }
        }
        catch { }

        // Fallback: look for a 4-digit year in game title or ROM filename
        foreach (string text in new[] { game.Title, Path.GetFileNameWithoutExtension(game.RomPath) })
        {
            var m = System.Text.RegularExpressions.Regex.Match(text ?? "", @"\b(19[7-9]\d|20[0-2]\d)\b");
            if (m.Success && int.TryParse(m.Value, out int parsed))
                return parsed;
        }

        return null;
    }

    private async Task LoadAndPrepareOverlayForCurrentGameAsync(GameEntry game, ConsoleSystem system)
    {
        bool? isVert = _bitmapAspect > 0.1 ? _bitmapAspect < 0.95 : (bool?)null;
        _activeBezelLayout = App.Library.Overlays.ResolveBezelLayout(game, App.Library.Settings, isVert);
        _activeOverlayPath = _activeBezelLayout?.ImagePath;
        _activeDeviceBezelImage = null;

        bool canAutoFetch = App.Library.Settings.AutoFetchOverlays &&
                            (system.Id == "vectrex" ||
                             system.Id == "odyssey2" ||
                             system.Id == "arcade");

        if (_activeOverlayPath == null && canAutoFetch)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                var res = await App.Library.Overlays.EnsureOverlayForGameAsync(game, system, forceRefresh: false, cts.Token, isVert);
                _activeOverlayPath = res.LocalImagePath;
                _activeBezelLayout = App.Library.Overlays.ResolveBezelLayout(game, App.Library.Settings, isVert);
            }
            catch { }
        }

        // Fallback to Duimon / TheNamec 4K photorealistic system/TV bezel (or procedural 3D frame if offline)
        if (_activeOverlayPath == null && App.Library.Settings.EnableDeviceBezels)
        {
            string? systemBezelKey = ResolveSystemBezelOverrideKey(game, system);
            string? duimonPath = App.Library.Overlays.FindCachedSystemDuimonBezel(system, systemBezelKey);
            if (duimonPath == null && App.Library.Settings.AutoFetchOverlays)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    duimonPath = await App.Library.Overlays.EnsureSystemDuimonBezelAsync(system, systemBezelKey, cts.Token);
                }
                catch { }
            }

            if (duimonPath != null)
            {
                _activeOverlayPath = duimonPath;
                NormalizedRect? known = string.Equals(system.Id, "vectrex", StringComparison.OrdinalIgnoreCase)
                    ? BezelLayoutParser.GceVectrexZoomedScreenRect
                    : null;
                string sourceLabel = systemBezelKey switch
                {
                    "c64_breadbin" => "C64 Breadbin (TheNamec 4K)",
                    "amiga_a1000" => "Amiga 1000 (TheNamec 4K)",
                    "amiga_a600" => "Amiga 600 (TheNamec 4K)",
                    "amiga_a1200" => "Amiga 1200 (TheNamec 4K)",
                    "amiga_a4000" => "Amiga 4000 (Custom 4K)",
                    "amiga_cd32" => "Amiga CD32 (TheNamec 4K)",
                    "msx2" => "MSX2 (Duimon 4K)",
                    "zxspectrum_p2" => "ZX Spectrum +2 (Duimon 4K)",
                    "zxspectrum_p3" => "ZX Spectrum +3 (Duimon 4K)",
                    "amstradcpc_464" => "Amstrad CPC 464 (Duimon 4K)",
                    "apple2_iic" => "Apple Monitor //c 9\" (Custom 4K)",
                    "apple2_orig" => "Apple II / II+ (Duimon 4K)",
                    "apple2_mono" => "Apple IIe Monochrome (Duimon 4K)",
                    "apple2gs_woz" => "Apple IIGS Woz Edition (Duimon 4K)",
                    "atari800_xe" => "Atari XE (Duimon 4K)",
                    "x68000_expert" => "Sharp X68000 Expert (Duimon 4K)",
                    "dos_300gl" => "IBM PC 300GL (Custom 4K)",
                    "dos_xt" => "IBM PC 5153 XT/286 (Duimon 4K)",
                    _ => system.Id is "vic20" or "plus4" ? "TheNamec 4K" : "Duimon 4K"
                };
                _activeBezelLayout = BezelLayoutParser.LoadForImage(duimonPath, forceScreenFilm: false, sourceName: sourceLabel, knownScreenRect: known);
            }
            else
            {
                var devBezel = DeviceBezelService.GetOrRender(system);
                if (devBezel != null)
                {
                    _activeBezelLayout = devBezel.Layout;
                    _activeDeviceBezelImage = devBezel.Image;
                }
            }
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
        bool hasDeviceBezel = !hasExternal && _activeDeviceBezelImage != null && _activeBezelLayout != null;
        if (hasExternal && (_activeBezelLayout == null || !string.Equals(_activeBezelLayout.ImagePath, _activeOverlayPath, StringComparison.OrdinalIgnoreCase)))
        {
            NormalizedRect? known = string.Equals(sys.Id, "vectrex", StringComparison.OrdinalIgnoreCase) &&
                                    !App.Library.Settings.GameCustomOverlays.ContainsKey(game.Id)
                ? BezelLayoutParser.GceVectrexZoomedScreenRect
                : null;
            _activeBezelLayout = BezelLayoutParser.LoadForImage(_activeOverlayPath!, forceScreenFilm: false, knownScreenRect: known);
        }

        bool isCabinetBezel = _activeBezelLayout?.Kind == BezelKind.CabinetBezel;
        bool isVectrexWithFilm = sys.Id == "vectrex" && hasExternal;
        bool showBezelFrame = App.Library.Settings.EnableDeviceBezels &&
                              (!App.Library.Settings.BezelOnlyInFullscreen || _isFullscreen);
        bool cropVectrexFilmOnly = isVectrexWithFilm && isCabinetBezel && !showBezelFrame;
        _suppressBezelFrameInWindow = cropVectrexFilmOnly;

        bool isPlainScreenFilm = (hasExternal || hasDeviceBezel) && !isCabinetBezel;
        bool hasScreenOverlay = isVectrexWithFilm || isPlainScreenFilm || _hasInternalMameBackdrop;

        bool defaultOverlayOn = (hasExternal && (sys.Id == "vectrex" || sys.Id == "odyssey2" || isPlainScreenFilm))
                                || _hasInternalMameBackdrop;
        bool overlayEnabled = App.Library.Settings.GameOverlayOverrides.TryGetValue(game.Id, out bool ovEn) ? ovEn : defaultOverlayOn;

        bool isBezelFrame = isCabinetBezel && !cropVectrexFilmOnly;
        bool showAnyImage = isBezelFrame
            ? showBezelFrame
            : (hasScreenOverlay && overlayEnabled);

        bool supportsFilmOpacity = isPlainScreenFilm || isVectrexWithFilm || _hasInternalMameBackdrop;
        double defaultOp = (_hasInternalMameBackdrop && !hasExternal) ? 1.0 : 0.85;
        double opacity = !supportsFilmOpacity
            ? 1.0
            : (App.Library.Settings.GameOverlayOpacityOverrides.TryGetValue(game.Id, out double ovOp)
                ? Math.Clamp(ovOp, 0.10, 1.0)
                : defaultOp);

        if (showAnyImage && (hasExternal || hasDeviceBezel))
        {
            try
            {
                BitmapSource bmp;
                if (hasExternal)
                {
                    var fileBmp = new BitmapImage();
                    fileBmp.BeginInit();
                    fileBmp.CacheOption = BitmapCacheOption.OnLoad;
                    fileBmp.DecodePixelWidth = 1920;
                    fileBmp.UriSource = new Uri(_activeOverlayPath!, UriKind.Absolute);
                    fileBmp.EndInit();
                    fileBmp.Freeze();
                    bmp = fileBmp;
                }
                else
                {
                    bmp = _activeDeviceBezelImage!;
                }

                if (cropVectrexFilmOnly && _activeBezelLayout != null)
                {
                    int rx = Math.Clamp((int)Math.Round(_activeBezelLayout.ScreenRect.X * bmp.PixelWidth), 0, Math.Max(0, bmp.PixelWidth - 2));
                    int ry = Math.Clamp((int)Math.Round(_activeBezelLayout.ScreenRect.Y * bmp.PixelHeight), 0, Math.Max(0, bmp.PixelHeight - 2));
                    int rw = Math.Clamp((int)Math.Round(_activeBezelLayout.ScreenRect.Width * bmp.PixelWidth), 1, bmp.PixelWidth - rx);
                    int rh = Math.Clamp((int)Math.Round(_activeBezelLayout.ScreenRect.Height * bmp.PixelHeight), 1, bmp.PixelHeight - ry);
                    var cropped = new CroppedBitmap(bmp, new Int32Rect(rx, ry, rw, rh));
                    cropped.Freeze();
                    bmp = cropped;
                }
                else if (isBezelFrame && isVectrexWithFilm && _activeBezelLayout != null)
                {
                    // Outer bezel stays 100% solid; inner colored film respects overlayEnabled + opacity slider
                    double innerOp = overlayEnabled ? opacity : 0.0;
                    if (innerOp < 0.995)
                        bmp = ApplyInnerScreenOpacity(bmp, _activeBezelLayout.ScreenRect, innerOp);
                }

                double overlayAspect = bmp.PixelHeight > 0 ? bmp.PixelWidth / (double)bmp.PixelHeight : 1.0;
                double gameAspect = _bitmapAspect > 0.1 ? _bitmapAspect : (sys.Id == "vectrex" ? 0.75 : 1.333);
                _overlayFullViewport = !isCabinetBezel && !cropVectrexFilmOnly && Math.Abs(overlayAspect - gameAspect) > 0.25 && overlayAspect >= 1.5;

                GameOverlayImage.Source = bmp;
                GameOverlayImage.Opacity = isBezelFrame ? 1.0 : opacity;
                GameOverlayImage.Visibility = Visibility.Visible;

                _bezelReflectionIntensity = Math.Clamp(App.Library.Settings.BezelReflectionIntensity, 0.0, 1.0);
                _bezelReflectionSoftness = Math.Clamp(App.Library.Settings.BezelReflectionSoftness, 0.0, 1.0);
                _bezelReflectionSpread = Math.Clamp(App.Library.Settings.BezelReflectionSpread, 0.50, 1.50);
                _bezelReflectionQuality = Math.Clamp(App.Library.Settings.BezelReflectionQuality, 0, 4);
                if (isBezelFrame && _activeBezelLayout != null && IsBezelReflectionEligible())
                {
                    var family = BezelReflectionEngine.DetectFamily(_activeBezelLayout.SourceName, _activeOverlayPath, _currentSystem?.Id == "arcade");
                    string key = $"{(_activeOverlayPath ?? "_device")}|{bmp.PixelWidth}x{bmp.PixelHeight}|{_activeBezelLayout.ScreenRect.X:F3},{_activeBezelLayout.ScreenRect.Y:F3},{_activeBezelLayout.ScreenRect.Width:F3},{_activeBezelLayout.ScreenRect.Height:F3}|q{_bezelReflectionQuality}|s{_bezelReflectionSpread:F2}|f{family}";
                    if (!string.Equals(_bezelReflectionKey, key, StringComparison.Ordinal) || !_bezelReflection.IsReady)
                    {
                        _bezelReflection.PrepareForBezel(bmp, _activeBezelLayout.ScreenRect, _bezelReflectionQuality, _bezelReflectionSpread, family);
                        _bezelReflectionKey = key;
                    }
                    BezelReflectionImage.Source = _bezelReflection.ReflectionBitmap;
                    BezelReflectionImage.Visibility = _bezelReflection.IsReady && _bezelReflectionIntensity > 0.005
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    if (_bezelReflectionIntensity <= 0.005)
                        _bezelReflection.ClearOutput();
                }
                else
                {
                    _bezelReflection.Reset();
                    _bezelReflectionKey = null;
                    BezelReflectionImage.Source = null;
                    BezelReflectionImage.Visibility = Visibility.Collapsed;
                }

                SyncOverlayImageBounds();
            }
            catch
            {
                GameOverlayImage.Source = null;
                GameOverlayImage.Visibility = Visibility.Collapsed;
                _bezelReflection.Reset();
                _bezelReflectionKey = null;
                BezelReflectionImage.Source = null;
                BezelReflectionImage.Visibility = Visibility.Collapsed;
                ResetGameImageLayout();
            }
        }
        else
        {
            GameOverlayImage.Source = null;
            GameOverlayImage.Visibility = Visibility.Collapsed;
            _bezelReflection.Reset();
            _bezelReflectionKey = null;
            BezelReflectionImage.Source = null;
            BezelReflectionImage.Visibility = Visibility.Collapsed;
            ResetGameImageLayout();
        }

        SyncShaderBackdrop();

        if (OverlayBtnLabel != null)
        {
            bool active = (hasScreenOverlay && overlayEnabled) || (_hasInternalMameBackdrop && overlayEnabled);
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
            bool canToggleOverlay = hasScreenOverlay || isMameOverlayDisabledByOverride;

            if (OverlayEnabledCheck != null)
            {
                OverlayEnabledCheck.IsChecked = hasScreenOverlay && overlayEnabled;
                OverlayEnabledCheck.IsEnabled = canToggleOverlay;
            }
            if (OverlayOpacitySlider != null)
            {
                OverlayOpacitySlider.Value = Math.Round(opacity * 100.0);
                OverlayOpacitySlider.IsEnabled = hasScreenOverlay && overlayEnabled && supportsFilmOpacity;
            }
            if (OverlayOpacityText != null)
                OverlayOpacityText.Text = $"{Math.Round(opacity * 100.0):0}%";
            if (OverlayStatusText != null)
            {
                OverlayStatusText.Text = hasExternal
                    ? $"File: {Path.GetFileName(_activeOverlayPath)}"
                    : (hasDeviceBezel
                        ? $"Bezel dispositivo: {_activeBezelLayout?.SourceName ?? "Automatico"} (gestito da Preferenze)"
                        : (_hasInternalMameBackdrop
                            ? "Overlay MAME integrato (separato dagli effetti Vector CRT)"
                            : (isMameOverlayDisabledByOverride
                                ? "Overlay MAME disattivato (vettori puri — riattiva qui sopra)"
                                : "Nessun overlay trovato (puoi cercarlo online o scegliere un PNG)")));
                OverlayStatusText.Foreground = new SolidColorBrush((hasExternal || hasDeviceBezel || _hasInternalMameBackdrop)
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
        bool isBezelFrame = _activeBezelLayout?.Kind == BezelKind.CabinetBezel && !_suppressBezelFrameInWindow;
        if (isBezelFrame && _currentSystem?.Id == "vectrex")
            ApplyOverlayVisualState();
        else if (!isBezelFrame)
            GameOverlayImage.Opacity = op;
        SyncShaderBackdrop();
        App.Library.ScheduleSave();
    }

    private static BitmapSource ApplyInnerScreenOpacity(BitmapSource source, NormalizedRect screenRect, double opacity)
    {
        int w = source.PixelWidth;
        int h = source.PixelHeight;
        if (w <= 0 || h <= 0) return source;

        BitmapSource pbgra = source.Format == PixelFormats.Pbgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);

        int stride = w * 4;
        byte[] pixels = new byte[stride * h];
        pbgra.CopyPixels(pixels, stride, 0);

        int x0 = Math.Clamp((int)Math.Round(screenRect.X * w), 0, w - 1);
        int y0 = Math.Clamp((int)Math.Round(screenRect.Y * h), 0, h - 1);
        int x1 = Math.Clamp((int)Math.Round((screenRect.X + screenRect.Width) * w), x0, w);
        int y1 = Math.Clamp((int)Math.Round((screenRect.Y + screenRect.Height) * h), y0, h);

        for (int y = y0; y < y1; y++)
        {
            int row = y * stride;
            for (int x = x0; x < x1; x++)
            {
                int idx = row + x * 4;
                pixels[idx] = (byte)(pixels[idx] * opacity);
                pixels[idx + 1] = (byte)(pixels[idx + 1] * opacity);
                pixels[idx + 2] = (byte)(pixels[idx + 2] * opacity);
                pixels[idx + 3] = (byte)(pixels[idx + 3] * opacity);
            }
        }

        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    private async void OverlayFetchOnline_Click(object sender, RoutedEventArgs e)
    {
        if (_currentGame == null || _currentSystem == null) return;
        ShowToast("Ricerca overlay online...");
        try
        {
            bool? isVert = _bitmapAspect > 0.1 ? _bitmapAspect < 0.95 : (bool?)null;
            var res = await App.Library.Overlays.EnsureOverlayForGameAsync(_currentGame, _currentSystem, forceRefresh: true, isVerticalGame: isVert);
            if (res.LocalImagePath != null)
                App.Library.Settings.GameCustomOverlays.Remove(_currentGame.Id);

            _activeBezelLayout = App.Library.Overlays.ResolveBezelLayout(_currentGame, App.Library.Settings, isVert);
            _activeOverlayPath = _activeBezelLayout?.ImagePath ?? res.LocalImagePath;
            if (_activeOverlayPath != null)
            {
                _activeDeviceBezelImage = null;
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
            _activeBezelLayout = App.Library.Overlays.ResolveBezelLayout(_currentGame, App.Library.Settings);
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
        GpMenuResumeBtn, GpMenuSaveBtn, GpMenuLoadBtn, GpMenuSlotBtn, GpMenuFilterBtn, GpMenuResetBtn, GpMenuExitBtn
    };

    private void OnInGameGamepadUiAction(GamepadUiAction action)
    {
        if (GamepadMenuOverlay.Visibility != Visibility.Visible)
        {
            if (action == GamepadUiAction.MenuCombo)
                OpenGamepadQuickMenu();
            return;
        }

        int count = GetGamepadMenuButtons().Length;
        switch (action)
        {
            case GamepadUiAction.Up:
                UpdateGamepadMenuSelection((_gpMenuIndex - 1 + count) % count);
                break;
            case GamepadUiAction.Down:
                UpdateGamepadMenuSelection((_gpMenuIndex + 1) % count);
                break;
            case GamepadUiAction.Left:
                if (_gpMenuIndex == 3) CycleGamepadSaveSlot(-1);
                else if (_gpMenuIndex == 4) CycleGamepadVideoFilter(-1);
                break;
            case GamepadUiAction.Right:
                if (_gpMenuIndex == 3) CycleGamepadSaveSlot(1);
                else if (_gpMenuIndex == 4) CycleGamepadVideoFilter(1);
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
        RefreshGamepadMenuLabels();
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

    private void RefreshGamepadMenuLabels()
    {
        GpMenuSlotBtn.Content = $"🎚   Slot stato: Slot {_gpSaveSlot}";
        GpMenuFilterBtn.Content = $"🖥   Filtro video: {FilterLabel.Text}";
    }

    private void CycleGamepadSaveSlot(int step)
    {
        _gpSaveSlot = ((_gpSaveSlot - 1 + step + 5) % 5) + 1;
        RefreshGamepadMenuLabels();
    }

    private void CycleGamepadVideoFilter(int step)
    {
        if (_isVectorActive)
        {
            var styles = new[]
            {
                VectorDisplayStyle.VectorCrtColor,
                VectorDisplayStyle.VectorCrtP4,
                VectorDisplayStyle.VectorCrtGreen,
                VectorDisplayStyle.VectorCrtAmber,
                VectorDisplayStyle.VectorClean
            };
            int cur = Array.IndexOf(styles, _currentVectorStyle);
            if (cur < 0) cur = 0;
            ApplyVectorStyle(styles[(cur + step + styles.Length) % styles.Length]);
        }
        else
        {
            var modes = new[]
            {
                VideoFilterMode.NearestPixel,
                VideoFilterMode.SmoothBilinear,
                VideoFilterMode.Bicubic,
                VideoFilterMode.CrtScanlines,
                VideoFilterMode.CrtArcade,
                VideoFilterMode.CrtRfAntenna,
                VideoFilterMode.LcdGrid
            };
            int cur = Array.IndexOf(modes, _currentFilter);
            if (cur < 0) cur = 0;
            ApplyVideoFilter(modes[(cur + step + modes.Length) % modes.Length]);
        }
        RefreshGamepadMenuLabels();
    }

    private void UpdateGamepadMenuSelection(int index)
    {
        var btns = GetGamepadMenuButtons();
        _gpMenuIndex = Math.Clamp(index, 0, btns.Length - 1);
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
                PerformQuickSave($"Slot {_gpSaveSlot}");
                break;
            case 2:
                CloseGamepadQuickMenu(resumeGame: true);
                if (_currentGame != null)
                {
                    string slotName = $"Slot {_gpSaveSlot}";
                    var slotMatch = App.Library.SaveStates
                        .Where(s => s.GameId == _currentGame.Id && s.Name == slotName && File.Exists(s.StatePath))
                        .OrderByDescending(s => s.CreatedAt)
                        .FirstOrDefault();
                    if (slotMatch != null && _host.LoadState(slotMatch.StatePath))
                        ShowToast($"Stato caricato: {slotName}");
                    else
                        PerformQuickLoadLatest();
                }
                break;
            case 3:
                CycleGamepadSaveSlot(1);
                break;
            case 4:
                CycleGamepadVideoFilter(1);
                break;
            case 5:
                CloseGamepadQuickMenu(resumeGame: true);
                _host.Reset();
                ShowToast("Console riavviata");
                break;
            case 6:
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
    private void GpMenuSlot_Click(object sender, RoutedEventArgs e) => ExecuteGamepadMenuOption(3);
    private void GpMenuFilter_Click(object sender, RoutedEventArgs e) => ExecuteGamepadMenuOption(4);
    private void GpMenuReset_Click(object sender, RoutedEventArgs e) => ExecuteGamepadMenuOption(5);
    private void GpMenuExit_Click(object sender, RoutedEventArgs e) => ExecuteGamepadMenuOption(6);

    private void DiskMenu_Click(object sender, RoutedEventArgs e)
    {
        if (DiskPopup.Visibility == Visibility.Visible)
        {
            CloseAllPopups();
            RestoreFocus();
            return;
        }
        CloseAllPopups();
        if (ActualHeight > 200)
            DiskPopup.MaxHeight = Math.Max(260, ActualHeight - 115);
        RefreshDiskPopup();
        PopupBackdrop.Visibility = Visibility.Visible;
        DiskPopup.Visibility = Visibility.Visible;
        UpdateCursorCaptureState();
    }

    private void InitSlotDiskNames(string? romPath, string title)
    {
        _slotDiskNames.Clear();
        Array.Clear(_amigaDrivePaths);
        Array.Clear(_amigaDriveLabels);
        _amigaHddPath = null;
        _amigaHddLabel = null;
        _selectedAmigaDrive = 0;
        _amigaDrivesDirty = false;
        if (!_isReloadingInPlace)
            CleanupAmigaTempFiles();
        if (string.IsNullOrEmpty(romPath)) return;
        string ext = System.IO.Path.GetExtension(romPath).ToLowerInvariant();
        if (ext == ".m3u" && System.IO.File.Exists(romPath))
        {
            try
            {
                string? m3uDir = System.IO.Path.GetDirectoryName(romPath);
                int dIdx = 0;
                foreach (var line in System.IO.File.ReadAllLines(romPath))
                {
                    var trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#')) continue;
                    string lbl = System.IO.Path.GetFileNameWithoutExtension(trimmed);
                    _slotDiskNames.Add(lbl);
                    if (dIdx < 4 && m3uDir != null)
                    {
                        string resolved = System.IO.Path.GetFullPath(
                            System.IO.Path.IsPathRooted(trimmed) ? trimmed : System.IO.Path.Combine(m3uDir, trimmed));
                        _amigaDrivePaths[dIdx] = resolved;
                        _amigaDriveLabels[dIdx] = lbl;
                    }
                    dIdx++;
                }
            }
            catch { }
        }
        else if (ext == ".uae" && System.IO.File.Exists(romPath))
        {
            try
            {
                foreach (var line in System.IO.File.ReadAllLines(romPath))
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("floppy", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 8 && char.IsDigit(trimmed[6]) && trimmed[7] == '=')
                    {
                        int dIdx = trimmed[6] - '0';
                        string pathVal = trimmed[8..].Trim();
                        if (dIdx >= 0 && dIdx < 4 && !string.IsNullOrEmpty(pathVal))
                        {
                            string lbl = System.IO.Path.GetFileNameWithoutExtension(pathVal);
                            _amigaDrivePaths[dIdx] = pathVal;
                            _amigaDriveLabels[dIdx] = lbl;
                            _slotDiskNames.Add(lbl);
                        }
                    }
                    else if (trimmed.StartsWith("hardfile2=", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = trimmed[10..].Split(',');
                        if (parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]))
                        {
                            _amigaHddPath = parts[2].Trim();
                            _amigaHddLabel = System.IO.Path.GetFileNameWithoutExtension(_amigaHddPath);
                        }
                    }
                }
            }
            catch { }
        }
        else if (ext == ".hdf")
        {
            string lbl = string.IsNullOrWhiteSpace(title) ? System.IO.Path.GetFileNameWithoutExtension(romPath) : title;
            _amigaHddPath = romPath;
            _amigaHddLabel = lbl;
        }
        else
        {
            string lbl = string.IsNullOrWhiteSpace(title) ? System.IO.Path.GetFileNameWithoutExtension(romPath) : title;
            _slotDiskNames.Add(lbl);
            _amigaDrivePaths[0] = romPath;
            _amigaDriveLabels[0] = lbl;
        }
    }

    private void UpdateSlotDiskName(int index, string filePath, string? displayLabel = null)
    {
        if (index < 0) return;
        while (_slotDiskNames.Count <= index)
            _slotDiskNames.Add($"Disco {_slotDiskNames.Count + 1}");
        _slotDiskNames[index] = !string.IsNullOrWhiteSpace(displayLabel)
            ? displayLabel
            : System.IO.Path.GetFileNameWithoutExtension(filePath);
    }

    private void CleanupAmigaTempFiles()
    {
        foreach (string tmp in _amigaTempFiles)
        {
            try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch { }
        }
        _amigaTempFiles.Clear();
    }

    private void RefreshDiskPopup()
    {
        if (ActualHeight > 240)
            DiskPopup.MaxHeight = Math.Max(360, ActualHeight - 116);
        var st = _host.GetDiskStatus();
        bool isAmiga = _currentSystem?.Id == "amiga";
        DiskPopupTitleText.Text = isAmiga
            ? "Gestione Dischi — Amiga"
            : $"Gestione Dischi — {_currentSystem?.ShortName ?? "Sistema"}";
        DiskLiveHeaderText.Text = isAmiga
            ? "DF0: ATTIVO ORA (CAMBIO A CALDO)"
            : "DISCO ATTIVO ORA (CAMBIO A CALDO)";
        DiskEjectBtn.Content = isAmiga
            ? (st.IsEjected ? "⏏ Inserisci DF0:" : "⏏ Espelli DF0:")
            : (st.IsEjected ? "⏏ Inserisci" : "⏏ Espelli");

        if (isAmiga)
        {
            int floppyCount = _amigaDrivePaths.Count(p => !string.IsNullOrEmpty(p));
            bool hasHd = !string.IsNullOrEmpty(_amigaHddPath);
            string floppyWord = floppyCount == 1 ? "1 floppy montato" : $"{floppyCount} floppy montati";
            DiskStatusText.Text = (floppyCount, hasHd) switch
            {
                (0, false) => "Nessun supporto montato",
                ( > 0, true) => $"{floppyWord} • HD0 montato • Stato live PUAE",
                ( > 0, false) => $"{floppyWord} • Stato live PUAE",
                (0, true) => "HD0 montato (boot da Hard Disk)",
                _ => "Nessun supporto montato"
            };
        }
        else
        {
            DiskStatusText.Text = st.Count == 0
                ? "Nessun disco inserito"
                : st.IsEjected
                    ? $"Sportello aperto ({st.Count} dischi)"
                    : $"Disco attivo: {st.CurrentIndex + 1} / {st.Count}";
        }

        // Update live DF0:/active disc indicator box
        if (st.Count == 0 || st.IsEjected)
        {
            DiskLiveDot.Fill = new SolidColorBrush(Color.FromRgb(235, 168, 72));
            DiskLiveNameText.Text = st.Count == 0 ? "(Nessun disco)" : "(Sportello aperto)";
        }
        else
        {
            DiskLiveDot.Fill = new SolidColorBrush(Color.FromRgb(80, 225, 140));
            int curIdx = (int)st.CurrentIndex;
            string curLabel = curIdx >= 0 && curIdx < st.Labels.Count ? st.Labels[curIdx] : $"Disco {curIdx + 1}";
            if (curLabel.StartsWith("Disco ", StringComparison.OrdinalIgnoreCase) && curIdx < _slotDiskNames.Count && !string.IsNullOrWhiteSpace(_slotDiskNames[curIdx]))
                curLabel = _slotDiskNames[curIdx];
            DiskLiveNameText.Text = curLabel;
        }

        DiskListPanel.Children.Clear();
        for (int i = 0; i < st.Labels.Count; i++)
        {
            uint idx = (uint)i;
            bool isCurrent = !st.IsEjected && idx == st.CurrentIndex;
            string slotName = st.Labels[i];
            if (slotName.StartsWith("Disco ", StringComparison.OrdinalIgnoreCase) && i < _slotDiskNames.Count && !string.IsNullOrWhiteSpace(_slotDiskNames[i]))
                slotName = $"{i + 1}. {_slotDiskNames[i]}";

            var btn = new Button
            {
                Focusable = false,
                Height = 27,
                Margin = new Thickness(0, 0, 0, 4),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 0, 10, 0),
                Content = isCurrent ? $"●  {slotName}  (inserito)" : $"    {slotName}",
                Foreground = new SolidColorBrush(isCurrent ? Color.FromRgb(135, 200, 255) : Color.FromRgb(230, 234, 242)),
                Background = new SolidColorBrush(isCurrent ? Color.FromRgb(38, 58, 84) : Color.FromRgb(34, 38, 49)),
                BorderBrush = new SolidColorBrush(isCurrent ? Color.FromRgb(90, 150, 225) : Color.FromRgb(62, 68, 84)),
                BorderThickness = new Thickness(1),
                FontSize = 11,
                ToolTip = slotName
            };
            string toastName = slotName;
            btn.Click += (_, _) =>
            {
                if (_host.SwitchDisk(idx))
                {
                    if (isAmiga && idx < 4 && !string.IsNullOrEmpty(toastName))
                    {
                        _amigaDriveLabels[0] = toastName;
                    }
                    RefreshDiskPopup();
                    ShowToast($"Inserito in DF0: {toastName}");
                }
            };
            DiskListPanel.Children.Add(btn);
        }

        RefreshAmigaMultiDriveSection();
        RefreshDiskLibraryList();
    }

    private void RefreshAmigaMultiDriveSection()
    {
        bool isAmiga = _currentSystem?.Id == "amiga";
        bool showHotSwapList = !isAmiga || DiskListPanel.Children.Count > 1;
        DiskListHeader.Visibility = (isAmiga && showHotSwapList) ? Visibility.Visible : Visibility.Collapsed;
        DiskListScroll.Visibility = showHotSwapList ? Visibility.Visible : Visibility.Collapsed;
        AmigaMultiDrivePanel.Visibility = isAmiga ? Visibility.Visible : Visibility.Collapsed;
        if (!isAmiga) return;

        ApplyMultiDriveBtn.Background = _amigaDrivesDirty
            ? new SolidColorBrush(Color.FromRgb(37, 99, 235))
            : new SolidColorBrush(Color.FromRgb(42, 46, 58));
        ApplyMultiDriveBtn.BorderBrush = _amigaDrivesDirty
            ? new SolidColorBrush(Color.FromRgb(96, 165, 250))
            : new SolidColorBrush(Color.FromRgb(64, 70, 86));
        ApplyMultiDriveBtn.Foreground = Brushes.White;
        ApplyMultiDriveBtn.Content = _amigaDrivesDirty
            ? (_amigaDirtyCount == 1 ? "▶ Applica unità e riavvia  (1 modifica)" : $"▶ Applica unità e riavvia  ({_amigaDirtyCount} modifiche)")
            : "▶ Applica unità e riavvia";

        AmigaDrivesListPanel.Children.Clear();
        for (int d = 0; d < 4; d++)
        {
            int driveIdx = d;
            bool isSelected = _selectedAmigaDrive == driveIdx;
            string? label = _amigaDriveLabels[driveIdx];
            bool hasDisk = !string.IsNullOrEmpty(_amigaDrivePaths[driveIdx]);

            var row = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var slotBtn = new Button
            {
                Focusable = false,
                Height = 25,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 0, 8, 0),
                Content = $"DF{driveIdx}:  {(hasDisk ? label : "(Vuoto)")}",
                Foreground = new SolidColorBrush(isSelected
                    ? Color.FromRgb(120, 184, 255)
                    : hasDisk ? Color.FromRgb(230, 234, 242) : Color.FromRgb(130, 136, 148)),
                Background = new SolidColorBrush(isSelected ? Color.FromRgb(38, 52, 76) : Color.FromRgb(32, 35, 44)),
                BorderBrush = new SolidColorBrush(isSelected ? Color.FromRgb(82, 136, 220) : Color.FromRgb(54, 59, 72)),
                BorderThickness = new Thickness(1),
                FontSize = 11,
                ToolTip = hasDisk ? _amigaDrivePaths[driveIdx] : $"Seleziona DF{driveIdx}: e clicca un disco sotto"
            };
            slotBtn.Click += (_, _) =>
            {
                _selectedAmigaDrive = driveIdx;
                RefreshAmigaMultiDriveSection();
            };
            Grid.SetColumn(slotBtn, 0);
            row.Children.Add(slotBtn);

            if (hasDisk)
            {
                var clearBtn = new Button
                {
                    Focusable = false,
                    Width = 25,
                    Height = 25,
                    Margin = new Thickness(4, 0, 0, 0),
                    Content = "✕",
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(210, 140, 140)),
                    Background = new SolidColorBrush(Color.FromRgb(42, 34, 38)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(78, 54, 60)),
                    BorderThickness = new Thickness(1),
                    ToolTip = $"Svuota DF{driveIdx}:"
                };
                clearBtn.Click += (_, _) =>
                {
                    _amigaDrivePaths[driveIdx] = null;
                    _amigaDriveLabels[driveIdx] = null;
                    _amigaDrivesDirty = true;
                    RefreshAmigaMultiDriveSection();
                };
                Grid.SetColumn(clearBtn, 1);
                row.Children.Add(clearBtn);
            }

            AmigaDrivesListPanel.Children.Add(row);
        }

        // HD0: Hard Disk slot (.hdf)
        {
            bool isSelected = _selectedAmigaDrive == 4;
            bool hasHd = !string.IsNullOrEmpty(_amigaHddPath);
            var row = new Grid { Margin = new Thickness(0, 3, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var hdBtn = new Button
            {
                Focusable = false,
                Height = 25,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 0, 8, 0),
                Content = $"HD0:  {(hasHd ? _amigaHddLabel : "(Vuoto — Hard Disk .hdf)")}",
                Foreground = new SolidColorBrush(isSelected
                    ? Color.FromRgb(120, 184, 255)
                    : hasHd ? Color.FromRgb(255, 196, 140) : Color.FromRgb(130, 136, 148)),
                Background = new SolidColorBrush(isSelected ? Color.FromRgb(46, 44, 62) : Color.FromRgb(34, 32, 42)),
                BorderBrush = new SolidColorBrush(isSelected ? Color.FromRgb(130, 160, 230) : Color.FromRgb(74, 60, 72)),
                BorderThickness = new Thickness(1),
                FontSize = 11,
                ToolTip = hasHd ? _amigaHddPath : "Seleziona HD0: e clicca un Hard Disk (.hdf) sotto"
            };
            hdBtn.Click += (_, _) =>
            {
                _selectedAmigaDrive = 4;
                RefreshAmigaMultiDriveSection();
            };
            Grid.SetColumn(hdBtn, 0);
            row.Children.Add(hdBtn);

            if (hasHd)
            {
                var clearBtn = new Button
                {
                    Focusable = false,
                    Width = 25,
                    Height = 25,
                    Margin = new Thickness(4, 0, 0, 0),
                    Content = "✕",
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(210, 140, 140)),
                    Background = new SolidColorBrush(Color.FromRgb(42, 34, 38)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(78, 54, 60)),
                    BorderThickness = new Thickness(1),
                    ToolTip = "Rimuovi HD0:"
                };
                clearBtn.Click += (_, _) =>
                {
                    _amigaHddPath = null;
                    _amigaHddLabel = null;
                    _amigaDrivesDirty = true;
                    RefreshAmigaMultiDriveSection();
                };
                Grid.SetColumn(clearBtn, 1);
                row.Children.Add(clearBtn);
            }

            AmigaDrivesListPanel.Children.Add(row);
        }
    }

    private async void ApplyMultiDrive_Click(object sender, RoutedEventArgs e)
    {
        if (_isReloadingInPlace || _currentGame == null || _currentSystem == null || string.IsNullOrEmpty(_currentCoreDllPath))
            return;

        var assigned = new List<(int Slot, string Path, string Label)>();
        for (int i = 0; i < 4; i++)
        {
            if (!string.IsNullOrEmpty(_amigaDrivePaths[i]) && System.IO.File.Exists(_amigaDrivePaths[i]))
                assigned.Add((i, _amigaDrivePaths[i]!, _amigaDriveLabels[i] ?? System.IO.Path.GetFileNameWithoutExtension(_amigaDrivePaths[i]!)));
        }
        bool hasHd = !string.IsNullOrEmpty(_amigaHddPath) && System.IO.File.Exists(_amigaHddPath);

        string targetRomPath = "";
        if (hasHd)
        {
            string tempUae = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"openemuwin_amiga_cfg_{Guid.NewGuid():N}.uae");
            _amigaTempFiles.Add(tempUae);
            var uaeLines = new List<string>
            {
                $"hardfile2=rw,DH0:{_amigaHddPath},32,1,2,512,0,,uae0"
            };
            for (int i = 0; i < 4; i++)
            {
                if (!string.IsNullOrEmpty(_amigaDrivePaths[i]) && System.IO.File.Exists(_amigaDrivePaths[i]))
                {
                    uaeLines.Add($"floppy{i}={_amigaDrivePaths[i]}");
                    uaeLines.Add($"floppy{i}type=0");
                }
                else
                {
                    uaeLines.Add($"floppy{i}type=-1");
                }
            }
            uaeLines.Add($"nr_floppies={Math.Max(1, assigned.Count)}");
            System.IO.File.WriteAllLines(tempUae, uaeLines);
            targetRomPath = tempUae;
        }
        else if (assigned.Count == 1)
        {
            targetRomPath = assigned[0].Path;
        }
        else if (assigned.Count > 1)
        {
            string tempM3u = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"openemuwin_amiga_drives_{Guid.NewGuid():N}.m3u");
            _amigaTempFiles.Add(tempM3u);
            System.IO.File.WriteAllLines(tempM3u, assigned.Select(a => a.Path));
            targetRomPath = tempM3u;
        }

        _isReloadingInPlace = true;
        var baseGame = _currentGame;
        var launchGame = new GameEntry
        {
            Id = baseGame.Id,
            SystemId = baseGame.SystemId,
            Title = baseGame.Title,
            RomPath = targetRomPath,
            CoverArtPath = baseGame.CoverArtPath
        };
        var system = _currentSystem;
        var coreDll = _currentCoreDllPath;
        var coreOpts = _currentCoreOptions != null
            ? new Dictionary<string, string>(_currentCoreOptions)
            : new Dictionary<string, string>();
        coreOpts["puae_floppy_multidrive"] = "enabled";

        try
        {
            CloseAllPopups();
            ShowToast(hasHd
                ? $"Avvio Amiga con HD0 ({_amigaHddLabel}) e {assigned.Count} floppy..."
                : assigned.Count > 0
                    ? $"Avvio Amiga con {assigned.Count} unità floppy..."
                    : "Riavvio Amiga senza dischi...");
            StopGame();
            await StartGameAsync(launchGame, system, coreDll, null, coreOpts);
            _currentGame = baseGame;
        }
        catch (Exception ex)
        {
            ShowToast($"Errore avvio unità floppy: {ex.Message}");
        }
        finally
        {
            _isReloadingInPlace = false;
        }
    }

    private void RefreshDiskLibraryList()
    {
        DiskLibraryListPanel.Children.Clear();
        if (_currentSystem == null) return;

        string filter = DiskLibrarySearchBox.Text?.Trim() ?? "";
        DiskLibrarySearchPlaceholder.Visibility = string.IsNullOrEmpty(filter) ? Visibility.Visible : Visibility.Collapsed;

        var candidates = new List<(string Label, string FilePath, bool IsMultiDiscChild)>();
        foreach (var g in App.Library.Games
            .Where(g => g.SystemId == _currentSystem.Id && !string.IsNullOrEmpty(g.RomPath))
            .OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(filter) && !g.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;

            string ext = System.IO.Path.GetExtension(g.RomPath).ToLowerInvariant();
            if (ext == ".m3u" && System.IO.File.Exists(g.RomPath))
            {
                string? m3uDir = System.IO.Path.GetDirectoryName(g.RomPath);
                if (m3uDir == null) continue;
                var lines = System.IO.File.ReadAllLines(g.RomPath)
                    .Select(l => l.Trim())
                    .Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith('#'))
                    .ToList();
                for (int d = 0; d < lines.Count; d++)
                {
                    string resolved = System.IO.Path.GetFullPath(
                        System.IO.Path.IsPathRooted(lines[d]) ? lines[d] : System.IO.Path.Combine(m3uDir, lines[d]));
                    if (System.IO.File.Exists(resolved))
                        candidates.Add(($"{g.Title} — Disco {d + 1}", resolved, true));
                }
            }
            else if (ext != ".lha" && System.IO.File.Exists(g.RomPath))
            {
                candidates.Add((g.Title, g.RomPath, false));
            }
        }

        bool isAmiga = _currentSystem?.Id == "amiga";
        if (isAmiga)
        {
            string slotLabel = _selectedAmigaDrive == 4 ? "HD0:" : $"DF{Math.Clamp(_selectedAmigaDrive, 0, 3)}:";
            DiskLibraryHintText.Text = $"Clic = {slotLabel} • Tasto blu = DF0: a caldo";
        }
        else
        {
            DiskLibraryHintText.Text = "Clic = inserisci subito";
        }

        if (candidates.Count == 0)
        {
            DiskLibraryCountText.Visibility = Visibility.Collapsed;
            DiskLibraryListPanel.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(filter)
                    ? "Nessun disco in libreria per questo sistema.\nTrascina i file qui sotto per aggiungerli."
                    : "Nessun risultato per il filtro.",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(142, 147, 158)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 4, 2, 4)
            });
            return;
        }

        const int maxShown = 80;
        if (candidates.Count > maxShown)
        {
            DiskLibraryCountText.Text = $"Mostrati {maxShown} di {candidates.Count} file • usa la ricerca per filtrare";
            DiskLibraryCountText.Visibility = Visibility.Visible;
        }
        else
        {
            DiskLibraryCountText.Text = $"{candidates.Count} file disponibili";
            DiskLibraryCountText.Visibility = Visibility.Visible;
        }

        foreach (var item in candidates.Take(maxShown))
        {
            bool isHdf = item.FilePath.EndsWith(".hdf", StringComparison.OrdinalIgnoreCase);
            bool showQuickHotSwap = _currentSystem?.Id == "amiga" && !isHdf;

            var rowGrid = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (showQuickHotSwap)
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btn = new Button
            {
                Focusable = false,
                Height = 27,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(9, 0, 9, 0),
                Content = isHdf ? $"🗄  {item.Label} (HDF)" : item.IsMultiDiscChild ? $"📀  {item.Label}" : $"💾  {item.Label}",
                Foreground = new SolidColorBrush(Color.FromRgb(230, 234, 242)),
                Background = new SolidColorBrush(Color.FromRgb(34, 37, 46)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 61, 76)),
                BorderThickness = new Thickness(1),
                FontSize = 11,
                ToolTip = item.FilePath
            };
            string targetPath = item.FilePath;
            string targetLabel = item.Label;
            btn.Click += (_, _) =>
            {
                if (_currentSystem?.Id == "amiga")
                {
                    if (isHdf || _selectedAmigaDrive == 4)
                    {
                        if (!isHdf)
                        {
                            ShowToast("HD0: accetta solo file Hard Disk (.hdf) — seleziona DF0:..DF3:");
                            return;
                        }
                        _amigaHddPath = targetPath;
                        _amigaHddLabel = targetLabel;
                        _selectedAmigaDrive = 4;
                        _amigaDrivesDirty = true;
                        RefreshAmigaMultiDriveSection();
                        ShowToast($"Assegnato a HD0: {targetLabel} — premi Applica per riavviare");
                        return;
                    }
                    int slot = Math.Clamp(_selectedAmigaDrive, 0, 3);
                    _amigaDrivePaths[slot] = targetPath;
                    _amigaDriveLabels[slot] = targetLabel;
                    _amigaDrivesDirty = true;
                    RefreshAmigaMultiDriveSection();
                    ShowToast($"Assegnato a DF{slot}: {targetLabel} — premi Applica per riavviare");
                    return;
                }

                if (_host.InsertDiskFile(targetPath))
                {
                    var cur = _host.GetDiskStatus();
                    UpdateSlotDiskName((int)cur.CurrentIndex, targetPath, targetLabel);
                    RefreshDiskPopup();
                    ShowToast($"Inserito: {targetLabel}");
                    CloseAllPopups();
                    RestoreFocus();
                }
                else
                {
                    ShowToast("Impossibile inserire il disco selezionato");
                }
            };
            Grid.SetColumn(btn, 0);
            rowGrid.Children.Add(btn);

            if (showQuickHotSwap)
            {
                var zapBtn = new Button
                {
                    Focusable = false,
                    Width = 76,
                    Height = 27,
                    Margin = new Thickness(4, 0, 0, 0),
                    Content = "DF0: rapido",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(145, 208, 255)),
                    Background = new SolidColorBrush(Color.FromRgb(28, 48, 72)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(72, 126, 190)),
                    BorderThickness = new Thickness(1),
                    ToolTip = "Inserisci subito a caldo in DF0: senza riavviare"
                };
                zapBtn.Click += (_, _) =>
                {
                    if (_host.InsertDiskFile(targetPath))
                    {
                        var cur = _host.GetDiskStatus();
                        UpdateSlotDiskName((int)cur.CurrentIndex, targetPath, targetLabel);
                        _amigaDrivePaths[0] = targetPath;
                        _amigaDriveLabels[0] = targetLabel;
                        RefreshDiskPopup();
                        ShowToast($"Inserito a caldo in DF0: {targetLabel}");
                        CloseAllPopups();
                        RestoreFocus();
                    }
                    else
                    {
                        ShowToast("Impossibile inserire a caldo in DF0:");
                    }
                };
                Grid.SetColumn(zapBtn, 1);
                rowGrid.Children.Add(zapBtn);
            }

            DiskLibraryListPanel.Children.Add(rowGrid);
        }
    }

    private void DiskLibrarySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshDiskLibraryList();
    }

    private void DiskEject_Click(object sender, RoutedEventArgs e)
    {
        var st = _host.GetDiskStatus();
        bool next = !st.IsEjected;
        if (_host.SetDiskEjected(next))
        {
            RefreshDiskPopup();
            ShowToast(next ? "Disco espulso" : "Disco inserito");
        }
    }

    // ── Hardware System LEDs (Power, Error Blink, Floppy, Hard Disk) ────────
    private readonly DispatcherTimer _ledTimer;
    private readonly int[] _ledRawStates = new int[16];
    private readonly List<LedSlot> _ledSlots = new();
    private bool _ledsVisible = true;
    private uint _lastLedSeenMask;
    private int _ledRefreshTickCount;
    private bool _hasAmigaHdd;
    private bool _hasC64Tape;
    private bool _hasC64Disk;
    private bool _hasDosFloppy;
    private bool _hasDosCd;
    private bool _hasDosHdd;

    private enum LedPalette { Green, Red, Amber, Cyan }

    private sealed class LedSlot
    {
        public required string Key { get; init; }
        public required string Label { get; init; }
        public required int LedIndex { get; init; }
        public required bool IsRound { get; init; }
        public required LedPalette Palette { get; init; }
        public required bool AlwaysOnPower { get; init; }
        public required bool SupportsDim { get; init; }
        public required bool ErrorBlinkOnRapidToggle { get; init; }
        public required Border Dot { get; init; }
        public required DropShadowEffect Glow { get; init; }
        public int LastRawState { get; set; } = -1;
        public int TransitionCount { get; set; }
        public DateTime WindowStartUtc { get; set; }
        public DateTime ErrorLatchUntilUtc { get; set; }
    }

    private void InitSystemLeds(ConsoleSystem system, GameEntry game, LibretroHost.DiskStatus diskStatus)
    {
        _ledTimer.Stop();
        _ledSlots.Clear();
        SystemLedsPanel.Children.Clear();
        Array.Clear(_ledRawStates);
        _lastLedSeenMask = 0;
        _ledRefreshTickCount = 0;

        bool isComputer = system.IsHomeComputer;
        LedsBtn.Visibility = isComputer ? Visibility.Visible : Visibility.Collapsed;
        if (!isComputer)
        {
            SystemLedsBezel.Visibility = Visibility.Collapsed;
            return;
        }

        string ext = System.IO.Path.GetExtension(game.RomPath ?? "").ToLowerInvariant();
        bool isNoDisk = game.Id.EndsWith("__nodisk", StringComparison.OrdinalIgnoreCase);

        _hasAmigaHdd = ext is ".hdf" or ".lha" || !string.IsNullOrEmpty(_amigaHddPath);
        _hasC64Tape = ext is ".tap" or ".t64";
        _hasC64Disk = !isNoDisk && ext is ".d64" or ".g64" or ".d81" or ".m3u" or ".prg" or ".crt";
        _hasDosFloppy = !isNoDisk && ext is ".img" or ".ima" or ".dsk";
        _hasDosCd = !isNoDisk && ext is ".iso" or ".cue";
        _hasDosHdd = !isNoDisk && !_hasDosFloppy && !_hasDosCd;

        if (ext == ".m3u" && System.IO.File.Exists(game.RomPath))
        {
            try
            {
                var lines = System.IO.File.ReadAllLines(game.RomPath);
                foreach (var l in lines)
                {
                    string le = System.IO.Path.GetExtension(l.Trim()).ToLowerInvariant();
                    if (le is ".hdf" or ".lha") _hasAmigaHdd = true;
                    if (le is ".tap" or ".t64") _hasC64Tape = true;
                    if (le is ".d64" or ".g64" or ".d81") _hasC64Disk = true;
                    if (le is ".img" or ".ima" or ".dsk") _hasDosFloppy = true;
                    if (le is ".iso" or ".cue") _hasDosCd = true;
                }
            }
            catch { }
        }

        RebuildSystemLedPanel(system.Id, diskStatus);
        UpdateLedsButtonVisuals();
        SystemLedsBezel.Visibility = (_ledsVisible && _ledSlots.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RebuildSystemLedPanel(string systemId, LibretroHost.DiskStatus diskStatus)
    {
        _ledSlots.Clear();
        SystemLedsPanel.Children.Clear();

        switch (systemId)
        {
            case "amiga":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: false, LedPalette.Green, alwaysOnPower: true, supportsDim: true, errorBlinkOnRapidToggle: true);
                AddLedSlot("df0", "DF0", 3, isRound: false, LedPalette.Amber, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);

                int extraDrives = Math.Max(0, _amigaDrivePaths.Count(p => !string.IsNullOrEmpty(p)) - 1);
                if (diskStatus.HasControl && diskStatus.Count > 1)
                    extraDrives = Math.Max(extraDrives, Math.Min(3, (int)diskStatus.Count - 1));
                for (int d = 1; d <= 3; d++)
                {
                    if (d <= extraDrives)
                        AddLedSlot($"df{d}", $"DF{d}", 3 + d, isRound: false, LedPalette.Amber, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                }

                if (_hasAmigaHdd)
                    AddLedSlot("hd", "HD", 2, isRound: false, LedPalette.Red, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "c64":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: true, LedPalette.Red, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                if (_hasC64Disk || (_lastLedSeenMask & (1u << 1)) != 0)
                    AddLedSlot("d8", "D8", 1, isRound: false, LedPalette.Green, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: true);
                if ((_lastLedSeenMask & (1u << 2)) != 0)
                    AddLedSlot("d9", "D9", 2, isRound: false, LedPalette.Green, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: true);
                if (_hasC64Tape || (_lastLedSeenMask & (1u << 3)) != 0)
                    AddLedSlot("tape", "TAPE", 3, isRound: false, LedPalette.Amber, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "dos":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: false, LedPalette.Green, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                if (_hasDosFloppy || (_lastLedSeenMask & (1u << 1)) != 0)
                    AddLedSlot("fdd", "FDD", 1, isRound: false, LedPalette.Amber, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                if (_hasDosHdd || (_lastLedSeenMask & (1u << 2)) != 0)
                    AddLedSlot("hdd", "HDD", 2, isRound: false, LedPalette.Red, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                if (_hasDosCd || (_lastLedSeenMask & (1u << 3)) != 0)
                    AddLedSlot("cd", "CD", 3, isRound: false, LedPalette.Cyan, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "atarist":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: false, LedPalette.Green, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: true);
                AddLedSlot("fdda", "FDD A", 1, isRound: false, LedPalette.Amber, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                if ((diskStatus.HasControl && diskStatus.Count > 1) || (_lastLedSeenMask & (1u << 2)) != 0)
                    AddLedSlot("fddb", "FDD B", 2, isRound: false, LedPalette.Amber, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                if ((_lastLedSeenMask & (1u << 3)) != 0)
                    AddLedSlot("acsi", "ACSI", 3, isRound: false, LedPalette.Red, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "msx":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: false, LedPalette.Red, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                if (_hasDosFloppy || (_lastLedSeenMask & (1u << 1)) != 0)
                    AddLedSlot("fdda", "FDD A", 1, isRound: false, LedPalette.Green, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                if ((_lastLedSeenMask & (1u << 2)) != 0)
                    AddLedSlot("fddb", "FDD B", 2, isRound: false, LedPalette.Green, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "amstradcpc":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: true, LedPalette.Red, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                AddLedSlot("disc", "DISC", 1, isRound: false, LedPalette.Red, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "zxspectrum":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: false, LedPalette.Red, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                AddLedSlot("tape", "TAPE", 1, isRound: false, LedPalette.Amber, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "apple2":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: false, LedPalette.Amber, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                AddLedSlot("d1", "DISK 1", 1, isRound: false, LedPalette.Red, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                if (diskStatus.HasControl && diskStatus.Count > 1)
                    AddLedSlot("d2", "DISK 2", 2, isRound: false, LedPalette.Red, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "apple2gs":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: false, LedPalette.Green, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                AddLedSlot("f35", "3.5\"", 1, isRound: false, LedPalette.Amber, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                AddLedSlot("hdd", "HDD", 2, isRound: false, LedPalette.Red, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "vic20":
            case "plus4":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: true, LedPalette.Red, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                AddLedSlot("d8", "DRV 8", 1, isRound: false, LedPalette.Green, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                if ((_lastLedSeenMask & (1u << 3)) != 0)
                    AddLedSlot("tape", "TAPE", 3, isRound: false, LedPalette.Amber, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "atari800":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: false, LedPalette.Red, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                AddLedSlot("d1", "D1:", 1, isRound: false, LedPalette.Amber, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            case "x68000":
            {
                AddLedSlot("pwr", "PWR", 0, isRound: false, LedPalette.Green, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                AddLedSlot("fdd0", "FDD 0", 1, isRound: false, LedPalette.Green, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                AddLedSlot("fdd1", "FDD 1", 2, isRound: false, LedPalette.Green, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                if ((_lastLedSeenMask & (1u << 3)) != 0)
                    AddLedSlot("hdd", "HDD", 3, isRound: false, LedPalette.Red, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
            default:
            {
                AddLedSlot("pwr", "PWR", 0, isRound: false, LedPalette.Green, alwaysOnPower: true, supportsDim: false, errorBlinkOnRapidToggle: false);
                if ((_lastLedSeenMask & (1u << 1)) != 0)
                    AddLedSlot("hdd", "HDD", 1, isRound: false, LedPalette.Red, alwaysOnPower: false, supportsDim: false, errorBlinkOnRapidToggle: false);
                break;
            }
        }
    }

    private void AddLedSlot(string key, string label, int ledIndex, bool isRound, LedPalette palette, bool alwaysOnPower, bool supportsDim, bool errorBlinkOnRapidToggle)
    {
        var glow = new DropShadowEffect
        {
            Color = Colors.Transparent,
            BlurRadius = 0,
            ShadowDepth = 0,
            Opacity = 0
        };

        var dot = new Border
        {
            Width = isRound ? 9 : 14,
            Height = isRound ? 9 : 6,
            CornerRadius = isRound ? new CornerRadius(5) : new CornerRadius(2),
            Background = new SolidColorBrush(Color.FromRgb(0x22, 0x27, 0x2E)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Effect = glow,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var txt = new TextBlock
        {
            Text = label,
            FontSize = 8.5,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xD1, 0xD9)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0)
        };

        var unit = new StackPanel
        {
            Orientation = Orientation.Vertical,
            MinWidth = 26,
            Margin = SystemLedsPanel.Children.Count > 0 ? new Thickness(8, 0, 0, 0) : new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        unit.Children.Add(dot);
        unit.Children.Add(txt);
        SystemLedsPanel.Children.Add(unit);

        _ledSlots.Add(new LedSlot
        {
            Key = key,
            Label = label,
            LedIndex = ledIndex,
            IsRound = isRound,
            Palette = palette,
            AlwaysOnPower = alwaysOnPower,
            SupportsDim = supportsDim,
            ErrorBlinkOnRapidToggle = errorBlinkOnRapidToggle,
            Dot = dot,
            Glow = glow
        });
    }

    private void TickSystemLeds()
    {
        if (!_host.IsRunning || _currentSystem == null || !_currentSystem.IsHomeComputer || !_ledsVisible)
            return;

        uint seenMask = _host.GetLedSnapshot(_ledRawStates);
        _ledRefreshTickCount++;
        if (seenMask != _lastLedSeenMask && (_ledRefreshTickCount % 4 == 0 || _lastLedSeenMask == 0))
        {
            _lastLedSeenMask = seenMask;
            RebuildSystemLedPanel(_currentSystem.Id, _host.GetDiskStatus());
        }

        var now = DateTime.UtcNow;
        foreach (var slot in _ledSlots)
        {
            bool seen = (seenMask & (1u << slot.LedIndex)) != 0;
            int raw = (slot.LedIndex >= 0 && slot.LedIndex < _ledRawStates.Length) ? _ledRawStates[slot.LedIndex] : 0;

            if (slot.LastRawState != -1 && raw != slot.LastRawState)
            {
                if ((now - slot.WindowStartUtc).TotalSeconds > 1.4)
                {
                    slot.WindowStartUtc = now;
                    slot.TransitionCount = 1;
                }
                else
                {
                    slot.TransitionCount++;
                    if (slot.ErrorBlinkOnRapidToggle && slot.TransitionCount >= 4)
                        slot.ErrorLatchUntilUtc = now.AddSeconds(2.0);
                }
            }
            slot.LastRawState = raw;

            bool isErrorBlink = slot.ErrorBlinkOnRapidToggle && now < slot.ErrorLatchUntilUtc;
            bool isTurbo = slot.AlwaysOnPower && _host.IsFastForward && _currentSystem.Id == "dos";

            if (isErrorBlink)
            {
                // Rapid error blink: bright red when active, dim dark red when off
                bool pulse = raw != 0 || ((now.Millisecond / 120) % 2 == 0);
                ApplyLedVisual(slot, pulse ? Color.FromRgb(0xFF, 0x3B, 0x30) : Color.FromRgb(0x45, 0x12, 0x12),
                    pulse ? Color.FromRgb(0xFF, 0x99, 0x99) : Color.FromRgb(0x7A, 0x26, 0x26),
                    pulse ? 9 : 2, pulse ? 0.95 : 0.35);
                continue;
            }

            if (isTurbo)
            {
                ApplyLedVisual(slot, Color.FromRgb(0xF0, 0x88, 0x3E), Color.FromRgb(0xFF, 0xA6, 0x57), 8, 0.9);
                continue;
            }

            if (slot.AlwaysOnPower)
            {
                if (!seen || raw != 0)
                {
                    var (fill, border) = GetLedColors(slot.Palette);
                    ApplyLedVisual(slot, fill, border, 7, 0.85);
                }
                else if (slot.SupportsDim)
                {
                    // Amiga Power LED dimmed (audio low-pass filter active)
                    ApplyLedVisual(slot, Color.FromRgb(0x1F, 0x5C, 0x28), Color.FromRgb(0x2E, 0xA0, 0x43), 3, 0.45);
                }
                else
                {
                    var (fill, border) = GetLedColors(slot.Palette);
                    ApplyLedVisual(slot, fill, border, 7, 0.85);
                }
                continue;
            }

            if (raw != 0)
            {
                var (fill, border) = GetLedColors(slot.Palette);
                ApplyLedVisual(slot, fill, border, 8, 0.92);
            }
            else
            {
                ApplyLedVisual(slot, Color.FromRgb(0x22, 0x27, 0x2E), Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), 0, 0);
            }
        }
    }

    private static (Color fill, Color border) GetLedColors(LedPalette palette) => palette switch
    {
        LedPalette.Green => (Color.FromRgb(0x3F, 0xB9, 0x50), Color.FromRgb(0x7E, 0xE7, 0x87)),
        LedPalette.Red => (Color.FromRgb(0xF8, 0x51, 0x49), Color.FromRgb(0xFF, 0x7B, 0x72)),
        LedPalette.Amber => (Color.FromRgb(0xF0, 0x88, 0x3E), Color.FromRgb(0xFF, 0xA6, 0x57)),
        LedPalette.Cyan => (Color.FromRgb(0x39, 0xC5, 0xCF), Color.FromRgb(0x56, 0xD4, 0xDD)),
        _ => (Color.FromRgb(0x3F, 0xB9, 0x50), Color.FromRgb(0x7E, 0xE7, 0x87))
    };

    private static void ApplyLedVisual(LedSlot slot, Color fill, Color border, double glowRadius, double glowOpacity)
    {
        if (slot.Dot.Background is SolidColorBrush curFill && curFill.Color == fill &&
            slot.Dot.BorderBrush is SolidColorBrush curBorder && curBorder.Color == border &&
            Math.Abs(slot.Glow.Opacity - glowOpacity) < 0.01)
            return;

        slot.Dot.Background = new SolidColorBrush(fill);
        slot.Dot.BorderBrush = new SolidColorBrush(border);
        slot.Glow.Color = glowOpacity > 0 ? fill : Colors.Transparent;
        slot.Glow.BlurRadius = glowRadius;
        slot.Glow.Opacity = glowOpacity;
    }

    private void UpdateLedsButtonVisuals()
    {
        LedsLabel.Text = _ledsVisible ? "LED ON" : "LED OFF";
        LedsLabel.Foreground = _ledsVisible
            ? new SolidColorBrush(Color.FromRgb(0x7E, 0xE7, 0x87))
            : new SolidColorBrush(Color.FromRgb(0xD4, 0xD8, 0xE2));
    }

    private void LedsToggle_Click(object sender, RoutedEventArgs e)
    {
        _ledsVisible = !_ledsVisible;
        UpdateLedsButtonVisuals();
        if (_ledsVisible && _ledSlots.Count > 0)
        {
            SystemLedsBezel.Visibility = Visibility.Visible;
            _ledTimer.Start();
            TickSystemLeds();
        }
        else
        {
            SystemLedsBezel.Visibility = Visibility.Collapsed;
            _ledTimer.Stop();
        }
        RestoreFocus();
    }

    private async void HwConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_currentSystem == null || _currentGame == null || !AppSettings.SupportsHardwareConfig(_currentSystem.Id))
            return;

        CloseAllPopups();
        bool wasPaused = _host.IsPaused;
        _host.SetPaused(true);
        ReleaseCursorCapture();

        var win = new Views.HardwareConfigWindow(_currentSystem, _currentGame, inGameRestart: true)
        {
            Owner = Window.GetWindow(this)
        };
        if (win.ShowDialog() == true && win.Saved)
        {
            await ReloadInPlaceWithMessageAsync(
                "Riavvio con nuova configurazione hardware…",
                "Configurazione hardware applicata");
        }
        else
        {
            _host.SetPaused(wasPaused);
            RestoreFocus();
            UpdateCursorCaptureState();
        }
    }
}
