using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OpenEmuWin.Models;

namespace OpenEmuWin.Views;

public partial class GamePlayerWindow : Window
{
    private readonly string _gameId;
    private readonly string? _initialSaveStatePath;
    private bool _isFullscreen;
    private WindowStyle _prevWindowStyle;
    private WindowState _prevWindowState;
    private ResizeMode _prevResizeMode;
    private FileSystemWatcher? _settingsWatcher;
    private readonly DispatcherTimer _settingsDebounce;

    public GamePlayerWindow(string gameId, string? initialSaveStatePath = null)
    {
        _gameId = gameId;
        _initialSaveStatePath = initialSaveStatePath;

        InitializeComponent();

        var game = App.Library.Games.FirstOrDefault(g => g.Id == _gameId);
        var system = game != null ? ConsoleSystem.GetById(game.SystemId) : null;
        if (game != null && system != null)
        {
            Title = $"{game.Title} — {system.ShortName} — OpenEmuWin";
            ApplyInitialWindowSize(system);
        }

        GameCanvas.StopRequested += Close;
        GameCanvas.FullscreenToggleRequested += ToggleFullscreen;
        GameCanvas.OpenControlsRequested += sysId =>
        {
            var pref = new PreferencesWindow("Controls", sysId) { Owner = this };
            pref.SettingsUpdated += () =>
            {
                GameCanvas.RefreshInputProfile();
                GameCanvas.RefreshVideoFilter();
            };
            pref.ShowDialog();
            GameCanvas.RestoreFocus();
        };

        _settingsDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _settingsDebounce.Tick += (_, _) =>
        {
            _settingsDebounce.Stop();
            App.Library.ReloadExternalChanges();
            GameCanvas.RefreshInputProfile();
            GameCanvas.RefreshVideoFilter();
        };
        StartSettingsWatcher();

        Loaded += async (_, _) => await LaunchPlayerAsync();
    }

    private void ApplyInitialWindowSize(ConsoleSystem system)
    {
        if (system.AspectRatio > 1.55)
        {
            Width = 1040;
            Height = 620;
        }
        else if (system.AspectRatio < 0.72)
        {
            Width = 560;
            Height = 820;
        }
        else if (system.AspectRatio < 0.90)
        {
            Width = 660;
            Height = 820;
        }
        else
        {
            Width = 960;
            Height = 740;
        }
    }

    private void StartSettingsWatcher()
    {
        try
        {
            _settingsWatcher = new FileSystemWatcher(App.Library.BaseDataDir, "settings.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true
            };
            void OnFsEvent(object? s, FileSystemEventArgs e)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    _settingsDebounce.Stop();
                    _settingsDebounce.Start();
                });
            }
            _settingsWatcher.Changed += OnFsEvent;
            _settingsWatcher.Created += OnFsEvent;
            _settingsWatcher.Renamed += OnFsEvent;
        }
        catch { }
    }

    private async Task LaunchPlayerAsync()
    {
        var game = App.Library.Games.FirstOrDefault(g => g.Id == _gameId);
        if (game == null && _gameId.EndsWith("__nodisk", StringComparison.Ordinal))
        {
            string sysId = _gameId[..^"__nodisk".Length];
            var nodiskSys = ConsoleSystem.GetById(sysId);
            if (nodiskSys != null)
            {
                game = new GameEntry
                {
                    Id = _gameId,
                    SystemId = nodiskSys.Id,
                    Title = $"{nodiskSys.ShortName} (Senza disco)",
                    RomPath = ""
                };
            }
        }
        var system = game != null ? ConsoleSystem.GetById(game.SystemId) : null;
        if (game == null || system == null)
        {
            MessageBox.Show(this, "Gioco non trovato nella libreria OpenEmuWin.", "OpenEmuWin", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
            return;
        }

        if (!string.IsNullOrEmpty(game.RomPath) && !File.Exists(game.RomPath))
        {
            MessageBox.Show(this, $"File ROM non trovato:\n{game.RomPath}", "OpenEmuWin", MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }

        var activeCore = system.GetEffectiveCore(App.Library.Settings, game.Id);
        string coreDll;
        try
        {
            if (!App.Cores.IsCoreInstalled(activeCore))
            {
                LoadingOverlay.Visibility = Visibility.Visible;
                LoadingTitleText.Text = $"Download core {activeCore.Name}";
                LoadingSubText.Text = $"Scaricamento automatico per {system.Name}...";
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
            Close();
            return;
        }
        finally
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }

        try
        {
            LoadingOverlay.Visibility = Visibility.Visible;
            LoadingTitleText.Text = $"Avvio di {game.Title}";
            LoadingSubText.Text = $"Caricamento con {activeCore.Name}...";
            LoadingProgress.IsIndeterminate = true;

            await GameCanvas.StartWithFallbackAsync(
                game,
                system,
                App.Cores,
                activeCore,
                coreDll,
                _initialSaveStatePath,
                msg => LoadingSubText.Text = msg);

            Title = $"{game.Title} — {system.ShortName} — OpenEmuWin";
            if (App.Library.Settings.StartGamesInFullscreen && !_isFullscreen)
                ToggleFullscreen();
            GameCanvas.RestoreFocus();
        }
        catch (Exception ex)
        {
            GameCanvas.StopGame();
            string extraHint = system.Id == "arcade"
                ? $"\n\nPer i giochi Arcade/MAME assicurati che il romset sia compatibile e che eventuali parent/BIOS (es. neogeo.zip) siano nella stessa cartella delle ROM o in BIOS. Puoi cambiare core Arcade in Preferenze → Gioco o Core."
                : "";
            MessageBox.Show(this, $"Errore durante l'avvio di {game.Title}:\n{ex.Message}{extraHint}", "OpenEmuWin", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
        finally
        {
            LoadingProgress.IsIndeterminate = false;
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _prevWindowStyle = WindowStyle;
            _prevWindowState = WindowState;
            _prevResizeMode = ResizeMode;

            // Reset to Normal first so WPF recalculates true borderless fullscreen above the taskbar even if already Maximized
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

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        GameCanvas.SyncWindowFocusState(this, true);
        if (LoadingOverlay.Visibility != Visibility.Visible)
            GameCanvas.RestoreFocus();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        GameCanvas.SyncWindowFocusState(this, false);
        GameCanvas.ClearInputState();
        base.OnDeactivated(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _settingsDebounce.Stop();
        _settingsWatcher?.Dispose();
        _settingsWatcher = null;
        GameCanvas.StopGame();
        App.Library.Save();
        base.OnClosed(e);
    }
}
