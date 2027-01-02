using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenEmuWin.Core;
using OpenEmuWin.Models;

namespace OpenEmuWin.Views;

public partial class PreferencesWindow : Window
{
    private static readonly HashSet<string> SinglePlayerHandheldIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "gb", "gba", "gg", "nds", "psp", "lynx", "ngp", "wonderswan", "virtualboy"
    };

    private bool _isInitializing = true;
    private bool _syncingRaApiKey;
    private bool _isDownloadingCore;
    private readonly List<Button> _coreActionButtons = new();

    public event Action? SettingsUpdated;

    public PreferencesWindow(string? initialTab = null, string? initialControlsSystemId = null)
    {
        InitializeComponent();
        PopulateLibraryTab();
        PopulateGameplayTab(initialControlsSystemId);
        PopulateControlsTab(initialControlsSystemId);
        PopulateCoresTab();
        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        if (ver != null)
            AboutVersionText.Text = $"v{ver.Major}.{ver.Minor}.{ver.Build}";
        _isInitializing = false;

        if (initialTab == "Controls")
            TabControlsBtn.IsChecked = true;
        else if (initialTab == "Cores")
            TabCoresBtn.IsChecked = true;
        else if (initialTab == "Gameplay")
            TabGameplayBtn.IsChecked = true;
        else if (initialTab == "About")
            TabAboutBtn.IsChecked = true;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        SaveRetroAchievementsSettings();
    }

    private void TabChanged(object sender, RoutedEventArgs e)
    {
        if (PanelLibrary == null) return;
        PanelLibrary.Visibility = TabLibraryBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelGameplay.Visibility = TabGameplayBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelControls.Visibility = TabControlsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCores.Visibility = TabCoresBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelAbout.Visibility = TabAboutBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenExternalLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && !string.IsNullOrWhiteSpace(url))
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { }
        }
    }

    // =========================================================================
    // 1. LIBRARY TAB
    // =========================================================================

    private void PopulateLibraryTab()
    {
        SystemsToggleGrid.Children.Clear();
        foreach (var sys in ConsoleSystem.AllSystems.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var contentPanel = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
            var iconBmp = sys.LoadIconBitmap();
            if (iconBmp != null)
            {
                var img = new Image
                {
                    Source = iconBmp,
                    Width = 18,
                    Height = 18,
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                DockPanel.SetDock(img, Dock.Left);
                contentPanel.Children.Add(img);
            }
            contentPanel.Children.Add(new TextBlock
            {
                Text = sys.Name,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var cb = new CheckBox
            {
                Content = contentPanel,
                IsChecked = App.Library.Settings.EnabledSystems.Contains(sys.Id),
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                FontSize = 12,
                Margin = new Thickness(4, 5, 4, 5),
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = sys.Name,
                Tag = sys.Id
            };
            cb.Checked += SystemToggle_Changed;
            cb.Unchecked += SystemToggle_Changed;
            SystemsToggleGrid.Children.Add(cb);
        }

        AutoBoxArtCheck.IsChecked = App.Library.Settings.AutoFetchBoxArt;
        ScanOnStartupCheck.IsChecked = App.Library.Settings.ScanOnStartup;
        string regionPref = App.Library.Settings.CoverRegionPriority ?? "eu_us_jp";
        foreach (ComboBoxItem item in CoverRegionCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), regionPref, StringComparison.OrdinalIgnoreCase))
            {
                CoverRegionCombo.SelectedItem = item;
                break;
            }
        }
        if (CoverRegionCombo.SelectedIndex < 0) CoverRegionCombo.SelectedIndex = 0;
        string shelfPref = App.Library.Settings.ShelfTheme ?? "walnut";
        foreach (ComboBoxItem item in ShelfThemeCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), shelfPref, StringComparison.OrdinalIgnoreCase))
            {
                ShelfThemeCombo.SelectedItem = item;
                break;
            }
        }
        if (ShelfThemeCombo.SelectedIndex < 0) ShelfThemeCombo.SelectedIndex = 0;
        SteamGridDbKeyBox.Text = App.Library.Settings.SteamGridDbApiKey ?? "";
        UpdateToggleAllSystemsButton();
        RefreshRomFoldersList();
        RefreshLibraryLocationText();
        RefreshConsolidateRow();
    }

    private void RefreshConsolidateRow()
    {
        if (ConsolidateRomsRow == null || ConsolidateRomsDivider == null || ConsolidateRomsDescText == null || ConsolidateRomsBtn == null)
            return;

        var (consolidatable, missing) = App.Library.GetExternalGamesBreakdown();
        if (consolidatable == 0 && missing == 0)
        {
            ConsolidateRomsRow.Visibility = Visibility.Collapsed;
            ConsolidateRomsDivider.Visibility = Visibility.Collapsed;
        }
        else if (consolidatable == 0 && missing > 0)
        {
            ConsolidateRomsRow.Visibility = Visibility.Visible;
            ConsolidateRomsDivider.Visibility = Visibility.Visible;
            ConsolidateRomsDescText.Text = $"{missing} giochi esterni non trovati su disco (collega l'unità esterna o usa Pulisci libreria).";
            ConsolidateRomsBtn.IsEnabled = false;
        }
        else
        {
            ConsolidateRomsRow.Visibility = Visibility.Visible;
            ConsolidateRomsDivider.Visibility = Visibility.Visible;
            string label = consolidatable == 1 ? "1 gioco punta" : $"{consolidatable} giochi puntano";
            string extra = missing > 0 ? $" ({missing} non trovati su disco)" : "";
            ConsolidateRomsDescText.Text = $"{label} a cartelle esterne{extra}: apri Sposta libreria per copiarli o spostarli in Game Library.";
            ConsolidateRomsBtn.IsEnabled = true;
        }
    }

    private void RefreshLibraryLocationText()
    {
        if (LibraryLocationText == null) return;
        var loc = App.Library.Location;
        string modeBadgeText = loc.Mode switch
        {
            Services.StorageLocationMode.Portable => "Portable (path relativo)",
            Services.StorageLocationMode.Custom => "Cartella personalizzata",
            _ => "Predefinita (AppData)"
        };

        if (LibraryModeBadge != null)
            LibraryModeBadge.Text = modeBadgeText;
        if (ImportModeBadge != null)
            ImportModeBadge.Text = modeBadgeText;

        LibraryLocationText.Text = loc.Mode == Services.StorageLocationMode.Portable
            ? $"{loc.DisplayPath}  ({loc.ResolvedPath})"
            : loc.ResolvedPath;
        LibraryLocationText.ToolTip = loc.ResolvedPath;
    }

    private void RefreshRomFoldersList()
    {
        RomFoldersList.Items.Clear();
        foreach (var f in App.Library.Settings.RomFolders)
            RomFoldersList.Items.Add(f);
        UpdateRemoveRomFolderButton();
    }

    private void UpdateRemoveRomFolderButton()
    {
        if (RemoveRomFolderBtn != null)
            RemoveRomFolderBtn.IsEnabled = RomFoldersList.SelectedItem != null;
    }

    private void RomFoldersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateRemoveRomFolderButton();
    }

    private void AddRomFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Seleziona una cartella ROM esterna" };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrEmpty(dlg.FolderName))
        {
            string selectedNorm = Services.StorageLocationService.NormalizeDirPath(dlg.FolderName);
            string romsNorm = Services.StorageLocationService.NormalizeDirPath(App.Library.RomsDir);
            if (string.Equals(selectedNorm, romsNorm, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this,
                    "La cartella interna Game Library è già gestita e scansionata automaticamente da OpenEmuWin: non è necessario aggiungerla qui.",
                    "Cartella già gestita", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!App.Library.Settings.RomFolders.Contains(selectedNorm, StringComparer.OrdinalIgnoreCase))
            {
                App.Library.Settings.RomFolders.Add(selectedNorm);
                App.Library.Save();
                RefreshRomFoldersList();
                ScanNow_Click(sender, e);
            }
        }
    }

    private void RemoveRomFolder_Click(object sender, RoutedEventArgs e)
    {
        if (RomFoldersList.SelectedItem is string f)
        {
            int linkedGames = App.Library.CountGamesUnderFolder(f);
            App.Library.Settings.RomFolders.Remove(f);
            App.Library.Save();
            RefreshRomFoldersList();

            if (linkedGames > 0)
            {
                string msg = linkedGames == 1
                    ? "C'è 1 gioco nella libreria ancora collegato a questa cartella esterna.\n\nVuoi rimuoverlo dalla libreria? (Il file ROM su disco non verrà eliminato.)"
                    : $"Ci sono {linkedGames} giochi nella libreria ancora collegati a questa cartella esterna.\n\nVuoi rimuoverli dalla libreria? (I file ROM su disco non verranno eliminati.)";
                if (MessageBox.Show(this, msg, "Rimuovi cartella ROM", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    App.Library.RemoveGamesUnderFolder(f);
                    SettingsUpdated?.Invoke();
                }
            }
            RefreshConsolidateRow();
        }
    }

    private async void ScanNow_Click(object sender, RoutedEventArgs e)
    {
        AddRomFolderBtn.IsEnabled = false;
        ScanNowBtn.IsEnabled = false;
        RemoveRomFolderBtn.IsEnabled = false;
        RomScanStatusText.Visibility = Visibility.Visible;
        RomScanStatusText.Foreground = new SolidColorBrush(Color.FromRgb(64, 156, 255));
        RomScanStatusText.Text = "Scansione di Game Library e cartelle ROM esterne in corso...";

        int beforeCount = App.Library.Games.Count;
        try
        {
            await App.Library.CleanupLibraryAsync(includeOfflineVolumes: false);
            await System.Threading.Tasks.Task.Run(() => App.Library.ScanFoldersAsync());
            int afterCount = App.Library.Games.Count;
            int delta = afterCount - beforeCount;
            string deltaNote = delta > 0 ? $" (+{delta} nuovi)" : delta < 0 ? $" ({delta} rimossi)" : "";
            RomScanStatusText.Foreground = new SolidColorBrush(Color.FromRgb(76, 195, 138));
            RomScanStatusText.Text = $"Scansione completata • {afterCount} giochi in libreria{deltaNote}.";
        }
        catch (Exception ex)
        {
            RomScanStatusText.Foreground = new SolidColorBrush(Color.FromRgb(255, 105, 105));
            RomScanStatusText.Text = $"Errore durante la scansione: {ex.Message}";
        }
        finally
        {
            AddRomFolderBtn.IsEnabled = true;
            ScanNowBtn.IsEnabled = true;
            UpdateRemoveRomFolderButton();
            RefreshConsolidateRow();
            SettingsUpdated?.Invoke();
        }
    }

    private void ConsolidateRoms_Click(object sender, RoutedEventArgs e)
    {
        // Unified consolidation path: MoveLibraryWindow handles both move-vs-copy verification and in-place consolidation
        OpenMoveLibraryDialog();
    }

    private async void CleanupLibrary_Click(object sender, RoutedEventArgs e)
    {
        CleanupLibraryBtn.IsEnabled = false;
        LibraryActionStatusText.Visibility = Visibility.Visible;
        LibraryActionStatusText.Text = "Verifica dei file ROM in corso...";
        try
        {
            var result = await App.Library.CleanupLibraryAsync(includeOfflineVolumes: true);
            if (result.TotalRemoved == 0 && result.RemovedStaleExclusions == 0)
            {
                LibraryActionStatusText.Text = $"Libreria già allineata: tutti i {App.Library.Games.Count} giochi sono presenti su disco.";
            }
            else
            {
                var parts = new List<string>();
                if (result.RemovedMissing > 0) parts.Add($"{result.RemovedMissing} non più presenti");
                if (result.RemovedDuplicates > 0) parts.Add($"{result.RemovedDuplicates} duplicati");
                if (result.RemovedJunk > 0) parts.Add($"{result.RemovedJunk} file di sistema macOS");
                if (result.RemovedStaleExclusions > 0) parts.Add($"{result.RemovedStaleExclusions} esclusioni obsolete");
                LibraryActionStatusText.Text = $"Pulizia completata: rimossi {string.Join(", ", parts)} • {App.Library.Games.Count} giochi in libreria.";

                if (result.RemovedTitles.Count > 0)
                {
                    var preview = string.Join("\n  • ", result.RemovedTitles.Take(25));
                    string more = result.RemovedTitles.Count > 25 ? $"\n  … e altri {result.RemovedTitles.Count - 25}" : "";
                    MessageBox.Show(this,
                        $"Rimossi dalla libreria {result.TotalRemoved} giochi:\n\n  • {preview}{more}\n\nNessun file è stato eliminato dal disco; stati salvati e screenshot sono stati conservati.",
                        "Pulizia libreria", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
        }
        catch (Exception ex)
        {
            LibraryActionStatusText.Text = $"Errore durante la pulizia: {ex.Message}";
        }
        finally
        {
            CleanupLibraryBtn.IsEnabled = true;
            RefreshConsolidateRow();
            SettingsUpdated?.Invoke();
        }
    }

    private async void FetchMissingArt_Click(object sender, RoutedEventArgs e)
    {
        FetchMissingArtBtn.IsEnabled = false;
        LibraryActionStatusText.Visibility = Visibility.Visible;
        LibraryActionStatusText.Text = "Preparazione database copertine...";
        try
        {
            var progress = new Progress<(int done, int total, int found)>(p =>
            {
                LibraryActionStatusText.Text = $"Ricerca copertine: {p.done}/{p.total} ({p.found} trovate)...";
            });
            var (found, total) = await System.Threading.Tasks.Task.Run(() =>
                App.Library.FetchMissingBoxArtAsync(retryPreviouslyAttempted: true, progress));
            LibraryActionStatusText.Text = total == 0
                ? "Tutte le copertine sono già presenti!"
                : $"Completato: {found} nuove copertine scaricate su {total} mancanti.";
            SettingsUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            LibraryActionStatusText.Text = $"Errore: {ex.Message}";
        }
        finally
        {
            FetchMissingArtBtn.IsEnabled = true;
        }
    }

    private void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new DiagnosticsWindow { Owner = this };
        dlg.ShowDialog();
        PopulateCoresTab();
    }

    private async void GroupMultiDisc_Click(object sender, RoutedEventArgs e)
    {
        GroupMultiDiscBtn.IsEnabled = false;
        LibraryActionStatusText.Visibility = Visibility.Visible;
        LibraryActionStatusText.Text = "Ricerca giochi multi-disco (CD/DVD)...";
        try
        {
            var res = await App.Library.DetectAndGroupMultiDiscAsync();
            if (res.GroupsCreated == 0)
            {
                LibraryActionStatusText.Text = "Nessun set multi-disco (Disc 1/2...) da raggruppare trovato.";
            }
            else
            {
                LibraryActionStatusText.Text = $"Raggruppati {res.GroupsCreated} giochi multi-disco ({res.DiscsMerged} dischi uniti in playlist .m3u).";
                SettingsUpdated?.Invoke();
            }
        }
        catch (Exception ex)
        {
            LibraryActionStatusText.Text = $"Errore multi-disco: {ex.Message}";
        }
        finally
        {
            GroupMultiDiscBtn.IsEnabled = true;
        }
    }

    private async void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        var ans = MessageBox.Show(this,
            "Vuoi svuotare anche la cache delle copertine e delle schede info (oltre alle cartelle temporanee _extracted non più usate)?\n\n" +
            "• Sì = Svuota _extracted orfane + copertine + schede info\n" +
            "• No = Pulisci solo le cartelle temporanee _extracted orfane\n" +
            "• Annulla = Non fare nulla",
            "Pulizia cache", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

        if (ans == MessageBoxResult.Cancel) return;
        bool clearAll = ans == MessageBoxResult.Yes;

        ClearCacheBtn.IsEnabled = false;
        LibraryActionStatusText.Visibility = Visibility.Visible;
        LibraryActionStatusText.Text = "Pulizia cache in corso...";
        try
        {
            var res = await App.Library.ClearUnusedCacheAsync(clearBoxArt: clearAll, clearGameInfo: clearAll, clearOrphanExtracted: true);
            double mb = res.BytesFreed / (1024.0 * 1024.0);
            LibraryActionStatusText.Text =
                $"Cache pulita ({mb:0.1} MB liberati): {res.OrphanExtractedRemoved} cartelle _extracted, " +
                $"{res.BoxArtFilesRemoved} copertine, {res.GameInfoFilesRemoved} schede info.";
            if (clearAll) SettingsUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            LibraryActionStatusText.Text = $"Errore pulizia cache: {ex.Message}";
        }
        finally
        {
            ClearCacheBtn.IsEnabled = true;
        }
    }

    private void SystemToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || sender is not CheckBox cb || cb.Tag is not string id) return;

        if (cb.IsChecked == true)
        {
            if (!App.Library.Settings.EnabledSystems.Contains(id))
                App.Library.Settings.EnabledSystems.Add(id);
        }
        else
        {
            App.Library.Settings.EnabledSystems.Remove(id);
        }

        App.Library.Save();
        UpdateToggleAllSystemsButton();
        SettingsUpdated?.Invoke();
    }

    private void UpdateToggleAllSystemsButton()
    {
        if (ToggleAllSystemsBtn == null) return;
        bool allSelected = ConsoleSystem.AllSystems.All(s => App.Library.Settings.EnabledSystems.Contains(s.Id));
        ToggleAllSystemsBtn.Content = allSelected ? "Deseleziona tutto" : "Seleziona tutto";
    }

    private void ToggleAllSystems_Click(object sender, RoutedEventArgs e)
    {
        bool allSelected = ConsoleSystem.AllSystems.All(s => App.Library.Settings.EnabledSystems.Contains(s.Id));
        bool enableAll = !allSelected;

        bool prev = _isInitializing;
        _isInitializing = true;
        try
        {
            App.Library.Settings.EnabledSystems.Clear();
            if (enableAll)
            {
                foreach (var sys in ConsoleSystem.AllSystems)
                    App.Library.Settings.EnabledSystems.Add(sys.Id);
            }

            foreach (var child in SystemsToggleGrid.Children.OfType<CheckBox>())
                child.IsChecked = enableAll;
        }
        finally
        {
            _isInitializing = prev;
        }

        App.Library.Save();
        UpdateToggleAllSystemsButton();
        SettingsUpdated?.Invoke();
    }

    private void LibraryOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        App.Library.Settings.CopyRomsToLibrary = true;
        App.Library.Settings.AutoFetchBoxArt = AutoBoxArtCheck.IsChecked == true;
        App.Library.Settings.ScanOnStartup = ScanOnStartupCheck.IsChecked == true;
        App.Library.Save();
        SettingsUpdated?.Invoke();
    }

    private void CoverRegionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CoverRegionCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            App.Library.Settings.CoverRegionPriority = tag;
            App.Library.SyncBoxArtSettings();
            App.Library.Save();
            SettingsUpdated?.Invoke();
        }
    }

    private void ShelfThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (ShelfThemeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            App.Library.Settings.ShelfTheme = tag;
            App.Library.Save();
            SettingsUpdated?.Invoke();
        }
    }

    private void SteamGridDbKeyBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        string val = SteamGridDbKeyBox.Text.Trim();
        if (!string.Equals(App.Library.Settings.SteamGridDbApiKey, val, StringComparison.Ordinal))
        {
            App.Library.Settings.SteamGridDbApiKey = val;
            App.Library.SyncBoxArtSettings();
            App.Library.Save();
            SettingsUpdated?.Invoke();
        }
    }

    // =========================================================================
    // 2. GAMEPLAY TAB
    // =========================================================================

    private void PopulateGameplayTab(string? initialSystemId = null)
    {
        bool prevInit = _isInitializing;
        _isInitializing = true;
        try
        {
            GameplaySystemCombo.Items.Clear();
            ComboBoxItem? toSelect = null;
            ComboBoxItem? firstEnabled = null;
            foreach (var sys in ConsoleSystem.AllSystems.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var item = new ComboBoxItem { Content = sys.Name, Tag = sys.Id };
                GameplaySystemCombo.Items.Add(item);
                if (sys.Id == initialSystemId)
                    toSelect = item;
                if (firstEnabled == null && App.Library.Settings.EnabledSystems.Contains(sys.Id))
                    firstEnabled = item;
            }
            GameplaySystemCombo.SelectedItem = toSelect ?? firstEnabled ?? (GameplaySystemCombo.Items.Count > 0 ? GameplaySystemCombo.Items[0] : null);

            RaEnabledCheck.IsChecked = App.Library.Settings.RetroAchievementsEnabled;
            RaUsernameBox.Text = App.Library.Settings.RetroAchievementsUsername ?? "";
            string savedKey = App.Library.Settings.RetroAchievementsApiKey ?? "";
            _syncingRaApiKey = true;
            RaApiKeyPasswordBox.Password = savedKey;
            RaApiKeyPlainBox.Text = savedKey;
            _syncingRaApiKey = false;
            UpdateRaPanelState();
        }
        finally
        {
            _isInitializing = prevInit;
        }

        PopulateFilterComboForSelectedSystem();
        PopulateVectorBeamControls();
        PopulateCrtRasterControls();
        AspectRatioCheck.IsChecked = App.Library.Settings.MaintainAspectRatio;
        AutoSaveCheck.IsChecked = App.Library.Settings.AutoSaveOnExit;
        SeparateWindowCheck.IsChecked = App.Library.Settings.SeparateGameWindow;
        StartFullscreenCheck.IsChecked = App.Library.Settings.StartGamesInFullscreen;
        FilteredScreenshotCheck.IsChecked = App.Library.Settings.CaptureFilteredScreenshots;
        CrtWarmupCheck.IsChecked = App.Library.Settings.EnableCrtWarmup;
        CrtAudioCheck.IsChecked = App.Library.Settings.CrtAudioFilter;
        DeviceBezelsCheck.IsChecked = App.Library.Settings.EnableDeviceBezels;
        BezelOnlyFullscreenCheck.IsChecked = App.Library.Settings.BezelOnlyInFullscreen;
        double reflPct = Math.Round(Math.Clamp(App.Library.Settings.BezelReflectionIntensity, 0.0, 1.0) * 100.0);
        BezelReflectionSlider.Value = reflPct;
        BezelReflectionValueText.Text = reflPct <= 0.5 ? "Spento" : $"{reflPct:0}%";
        double softPct = Math.Round(Math.Clamp(App.Library.Settings.BezelReflectionSoftness, 0.0, 1.0) * 100.0);
        BezelReflectionSoftnessSlider.Value = softPct;
        BezelReflectionSoftnessText.Text = softPct <= 15 ? "Lucida" : (softPct >= 85 ? "Opaca" : $"{softPct:0}%");
        double spreadPct = Math.Round(Math.Clamp(App.Library.Settings.BezelReflectionSpread, 0.50, 1.50) * 100.0);
        BezelReflectionSpreadSlider.Value = spreadPct;
        BezelReflectionSpreadText.Text = $"{spreadPct:0}%";
        int reflQual = Math.Clamp(App.Library.Settings.BezelReflectionQuality, 0, 3);
        BezelReflectionQualityCombo.SelectedIndex = reflQual;
    }

    private ConsoleSystem? GetSelectedGameplaySystem()
    {
        if (GameplaySystemCombo.SelectedItem is ComboBoxItem item && item.Tag is string id)
            return ConsoleSystem.GetById(id);
        return null;
    }

    private void PopulateFilterComboForSelectedSystem()
    {
        var sys = GetSelectedGameplaySystem();
        if (sys == null) return;

        bool prevInit = _isInitializing;
        _isInitializing = true;
        try
        {
            FilterCombo.Items.Clear();
            ComboBoxItem? toSelect = null;

            if (sys.IsVectorDisplay)
            {
                var vectorItems = new (VectorDisplayStyle style, string label)[]
                {
                    (VectorDisplayStyle.VectorCrtP4,    "Vector CRT (Originale P4)"),
                    (VectorDisplayStyle.VectorCrtGreen, "Vector CRT (Verde)"),
                    (VectorDisplayStyle.VectorCrtAmber, "Vector CRT (Ambra)"),
                    (VectorDisplayStyle.VectorClean,    "Vector Nitido")
                };
                var activeStyle = App.Library.Settings.VectorStyle;
                foreach (var (style, label) in vectorItems)
                {
                    string text = style == VectorDisplayStyle.VectorCrtP4 ? $"{label} (Predefinito)" : label;
                    var item = new ComboBoxItem { Content = text, Tag = style.ToString() };
                    FilterCombo.Items.Add(item);
                    if (style == activeStyle) toSelect = item;
                }
            }
            else
            {
                var rasterItems = new (VideoFilterMode mode, string label)[]
                {
                    (VideoFilterMode.NearestPixel,   "Pixel Perfetto (Nearest Neighbor)"),
                    (VideoFilterMode.SmoothBilinear, "Sharp Bilinear (Pixel Nitidi)"),
                    (VideoFilterMode.Bicubic,        "Bicubico HD (Catmull-Rom Morbido)"),
                    (VideoFilterMode.CrtScanlines,   "CRT Trinitron (Aperture Grille + Scanlines)"),
                    (VideoFilterMode.CrtArcade,      "CRT Arcade PVM (Slot Mask + Curvatura)"),
                    (VideoFilterMode.CrtRfAntenna,   "CRT Antenna RF (Cavo Coassiale + Disturbi)"),
                    (VideoFilterMode.LcdGrid,        "LCD Portatile (Matrice Subpixel RGB)"),
                    (VideoFilterMode.LedVisor,       "Visore LED (Micro-griglia LED + Alone)")
                };
                var activeMode = App.Library.Settings.GetVideoFilterFor(sys);
                foreach (var (mode, label) in rasterItems)
                {
                    string text = mode == sys.DefaultVideoFilter ? $"{label} (Predefinito)" : label;
                    var item = new ComboBoxItem { Content = text, Tag = mode.ToString() };
                    FilterCombo.Items.Add(item);
                    if (mode == activeMode) toSelect = item;
                }
            }

            FilterCombo.SelectedItem = toSelect ?? (FilterCombo.Items.Count > 0 ? FilterCombo.Items[0] : null);
            UpdateGameplayFilterHint(sys);
        }
        finally
        {
            _isInitializing = prevInit;
        }
    }

    private void UpdateGameplayFilterHint(ConsoleSystem sys)
    {
        if (GameplayFilterHintText == null) return;
        string hint = sys.NativeDisplayLabel;
        if (sys.IsVectorDisplay)
        {
            if (App.Library.Settings.VectorStyle != VectorDisplayStyle.VectorCrtP4)
                hint += " • Personalizzato";
        }
        else if (App.Library.Settings.SystemVideoFilters != null &&
                 App.Library.Settings.SystemVideoFilters.TryGetValue(sys.Id, out var ov) &&
                 ov != sys.DefaultVideoFilter)
        {
            hint += " • Personalizzato";
        }
        GameplayFilterHintText.Text = hint;
    }

    private void GameplaySystemCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        PopulateFilterComboForSelectedSystem();
        PopulateVectorBeamControls();
        PopulateCrtRasterControls();
    }

    private void PopulateVectorBeamControls()
    {
        var sys = GetSelectedGameplaySystem();
        if (VectorBeamSection == null || sys == null) return;

        bool isArcade = string.Equals(sys.Id, "arcade", StringComparison.OrdinalIgnoreCase);
        VectorBeamSection.Visibility = (sys.IsVectorDisplay || isArcade)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (VectorSectionTitleText != null)
            VectorSectionTitleText.Text = sys.IsVectorDisplay
                ? "Monitor Vector CRT (Vectrex)"
                : "Monitor Vector CRT (Giochi Arcade MAME X-Y)";

        // Show Arcade Vector X-Y style & resolution only on Arcade (Vectrex already selects its Vector style in FilterCombo above)
        if (ArcadeVectorStyleRow != null)
            ArcadeVectorStyleRow.Visibility = isArcade ? Visibility.Visible : Visibility.Collapsed;
        if (ArcadeVectorResRow != null)
            ArcadeVectorResRow.Visibility = isArcade ? Visibility.Visible : Visibility.Collapsed;

        bool prevInit = _isInitializing;
        _isInitializing = true;
        try
        {
            var s = App.Library.Settings;
            ArcadeVectorStyleCombo.Items.Clear();
            var arcadeStyles = new (VectorDisplayStyle style, string label)[]
            {
                (VectorDisplayStyle.VectorCrtColor, "Vector CRT (Colori X-Y Originali)"),
                (VectorDisplayStyle.VectorCrtP4,    "Vector CRT (Bianco P4)"),
                (VectorDisplayStyle.VectorCrtGreen, "Vector CRT (Verde P31)"),
                (VectorDisplayStyle.VectorCrtAmber, "Vector CRT (Ambra)"),
                (VectorDisplayStyle.VectorClean,    "Vector Nitido (Senza Shader)")
            };
            ComboBoxItem? sel = null;
            foreach (var (st, lbl) in arcadeStyles)
            {
                var item = new ComboBoxItem { Content = lbl, Tag = st.ToString() };
                ArcadeVectorStyleCombo.Items.Add(item);
                if (st == s.ArcadeVectorStyle) sel = item;
            }
            ArcadeVectorStyleCombo.SelectedItem = sel ?? ArcadeVectorStyleCombo.Items[0];

            if (ArcadeVectorResCombo != null)
            {
                ArcadeVectorResCombo.Items.Clear();
                string curRes = string.IsNullOrWhiteSpace(s.ArcadeVectorResolution)
                    ? AppSettings.DefaultArcadeVectorResolution
                    : s.ArcadeVectorResolution;
                ComboBoxItem? selRes = null;
                foreach (var (val, lbl) in AppSettings.ArcadeVectorResolutionChoices)
                {
                    var item = new ComboBoxItem { Content = lbl, Tag = val };
                    ArcadeVectorResCombo.Items.Add(item);
                    if (string.Equals(val, curRes, StringComparison.OrdinalIgnoreCase)) selRes = item;
                }
                ArcadeVectorResCombo.SelectedItem = selRes ?? ArcadeVectorResCombo.Items[0];
            }

            PrefBeamWidthSlider.Value = Math.Clamp(s.VectorBeamWidth, 0.35, 2.50);
            PrefBeamGlowSlider.Value = Math.Clamp(s.VectorGlow, 0.0, 2.00);
            PrefBeamFlickerSlider.Value = Math.Clamp(s.VectorFlicker, 0.0, 1.00);
            PrefBeamPersistenceSlider.Value = Math.Clamp(s.VectorPersistence, 0.0, 0.90);
            UpdatePrefBeamValueLabels();
        }
        finally
        {
            _isInitializing = prevInit;
        }
    }

    private void UpdatePrefBeamValueLabels()
    {
        if (PrefBeamWidthText == null) return;
        PrefBeamWidthText.Text = $"{PrefBeamWidthSlider.Value:0.00} px";
        PrefBeamGlowText.Text = $"{Math.Round(PrefBeamGlowSlider.Value * 100):0}%";
        PrefBeamFlickerText.Text = $"{Math.Round(PrefBeamFlickerSlider.Value * 100):0}%";
        PrefBeamPersistenceText.Text = $"{Math.Round(PrefBeamPersistenceSlider.Value * 100):0}%";
    }

    private void ArcadeVectorStyleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (ArcadeVectorStyleCombo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<VectorDisplayStyle>(item.Tag?.ToString(), out var style))
        {
            App.Library.Settings.ArcadeVectorStyle = style;
            App.Library.Save();
            SettingsUpdated?.Invoke();
        }
    }

    private void ArcadeVectorResCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (ArcadeVectorResCombo.SelectedItem is ComboBoxItem item && item.Tag is string res && !string.IsNullOrWhiteSpace(res))
        {
            App.Library.Settings.ArcadeVectorResolution = res;
            App.Library.Save();
            SettingsUpdated?.Invoke();
        }
    }

    private void VectorBeamSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing || App.Library == null) return;
        App.Library.Settings.VectorBeamWidth = PrefBeamWidthSlider.Value;
        App.Library.Settings.VectorGlow = PrefBeamGlowSlider.Value;
        App.Library.Settings.VectorFlicker = PrefBeamFlickerSlider.Value;
        App.Library.Settings.VectorPersistence = PrefBeamPersistenceSlider.Value;
        UpdatePrefBeamValueLabels();
        App.Library.ScheduleSave();
        SettingsUpdated?.Invoke();
    }

    private void ResetVectorBeam_Click(object sender, RoutedEventArgs e)
    {
        var sys = GetSelectedGameplaySystem();
        App.Library.Settings.ArcadeVectorStyle = VectorDisplayStyle.VectorCrtColor;
        App.Library.Settings.ArcadeVectorResolution = AppSettings.DefaultArcadeVectorResolution;
        if (sys?.IsVectorDisplay == true)
            App.Library.Settings.VectorStyle = VectorDisplayStyle.VectorCrtP4;
        App.Library.Settings.VectorBeamWidth = AppSettings.DefaultVectorBeamWidth;
        App.Library.Settings.VectorGlow = AppSettings.DefaultVectorGlow;
        App.Library.Settings.VectorFlicker = AppSettings.DefaultVectorFlicker;
        App.Library.Settings.VectorPersistence = AppSettings.DefaultVectorPersistence;
        App.Library.Save();
        PopulateFilterComboForSelectedSystem();
        PopulateVectorBeamControls();
        PopulateCrtRasterControls();
        SettingsUpdated?.Invoke();
    }

    private void FilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        var sys = GetSelectedGameplaySystem();
        if (sys == null || FilterCombo.SelectedItem is not ComboBoxItem item) return;

        if (sys.IsVectorDisplay)
        {
            if (Enum.TryParse<VectorDisplayStyle>(item.Tag?.ToString(), out var style))
            {
                App.Library.Settings.VectorStyle = style;
                App.Library.Save();
                UpdateGameplayFilterHint(sys);
                SettingsUpdated?.Invoke();
            }
        }
        else if (Enum.TryParse<VideoFilterMode>(item.Tag?.ToString(), out var mode))
        {
            App.Library.Settings.SetVideoFilterFor(sys.Id, mode);
            App.Library.Save();
            UpdateGameplayFilterHint(sys);
            PopulateCrtRasterControls();
            SettingsUpdated?.Invoke();
        }
    }

    private void ResetVideoFilters_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(this,
            "Ripristinare i filtri video predefiniti per tutte le console (incluso Vectrex)?",
            "Ripristina tutti i filtri",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        App.Library.Settings.SystemVideoFilters?.Clear();
        App.Library.Settings.VectorStyle = VectorDisplayStyle.VectorCrtP4;
        App.Library.Save();
        PopulateFilterComboForSelectedSystem();
        PopulateVectorBeamControls();
        PopulateCrtRasterControls();
        SettingsUpdated?.Invoke();
    }

    private void GameplayOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        App.Library.Settings.MaintainAspectRatio = AspectRatioCheck.IsChecked == true;
        App.Library.Settings.AutoSaveOnExit = AutoSaveCheck.IsChecked == true;
        App.Library.Settings.SeparateGameWindow = SeparateWindowCheck.IsChecked == true;
        App.Library.Settings.StartGamesInFullscreen = StartFullscreenCheck.IsChecked == true;
        App.Library.Settings.CaptureFilteredScreenshots = FilteredScreenshotCheck.IsChecked == true;
        App.Library.Settings.EnableCrtWarmup = CrtWarmupCheck.IsChecked == true;
        App.Library.Settings.CrtAudioFilter = CrtAudioCheck.IsChecked == true;
        App.Library.Settings.EnableDeviceBezels = DeviceBezelsCheck.IsChecked == true;
        App.Library.Settings.BezelOnlyInFullscreen = BezelOnlyFullscreenCheck.IsChecked == true;
        App.Library.Save();
        SettingsUpdated?.Invoke();
    }

    private void BezelReflectionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BezelReflectionValueText != null)
            BezelReflectionValueText.Text = e.NewValue <= 0.5 ? "Spento" : $"{Math.Round(e.NewValue):0}%";
        if (_isInitializing) return;
        App.Library.Settings.BezelReflectionIntensity = Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
        App.Library.ScheduleSave();
        SettingsUpdated?.Invoke();
    }

    private void BezelReflectionSoftnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BezelReflectionSoftnessText != null)
            BezelReflectionSoftnessText.Text = e.NewValue <= 15 ? "Lucida" : (e.NewValue >= 85 ? "Opaca" : $"{Math.Round(e.NewValue):0}%");
        if (_isInitializing) return;
        App.Library.Settings.BezelReflectionSoftness = Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
        App.Library.ScheduleSave();
        SettingsUpdated?.Invoke();
    }

    private void BezelReflectionSpreadSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BezelReflectionSpreadText != null)
            BezelReflectionSpreadText.Text = $"{Math.Round(e.NewValue):0}%";
        if (_isInitializing) return;
        App.Library.Settings.BezelReflectionSpread = Math.Clamp(e.NewValue / 100.0, 0.50, 1.50);
        App.Library.ScheduleSave();
        SettingsUpdated?.Invoke();
    }

    private void ResetBezelReflection_Click(object sender, RoutedEventArgs e)
    {
        bool prevInit = _isInitializing;
        _isInitializing = true;
        try
        {
            var s = App.Library.Settings;
            s.BezelReflectionIntensity = AppSettings.DefaultBezelReflectionIntensity;
            s.BezelReflectionSoftness = AppSettings.DefaultBezelReflectionSoftness;
            s.BezelReflectionSpread = AppSettings.DefaultBezelReflectionSpread;
            s.BezelReflectionQuality = AppSettings.DefaultBezelReflectionQuality;

            double reflPct = Math.Round(s.BezelReflectionIntensity * 100.0);
            BezelReflectionSlider.Value = reflPct;
            BezelReflectionValueText.Text = $"{reflPct:0}%";
            double softPct = Math.Round(s.BezelReflectionSoftness * 100.0);
            BezelReflectionSoftnessSlider.Value = softPct;
            BezelReflectionSoftnessText.Text = $"{softPct:0}%";
            double spreadPct = Math.Round(s.BezelReflectionSpread * 100.0);
            BezelReflectionSpreadSlider.Value = spreadPct;
            BezelReflectionSpreadText.Text = $"{spreadPct:0}%";
            BezelReflectionQualityCombo.SelectedIndex = s.BezelReflectionQuality;
        }
        finally
        {
            _isInitializing = prevInit;
        }
        App.Library.Save();
        SettingsUpdated?.Invoke();
    }

    private void BezelReflectionQualityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || BezelReflectionQualityCombo.SelectedIndex < 0) return;
        App.Library.Settings.BezelReflectionQuality = Math.Clamp(BezelReflectionQualityCombo.SelectedIndex, 0, 3);
        App.Library.ScheduleSave();
        SettingsUpdated?.Invoke();
    }

    private void PopulateCrtRasterControls()
    {
        var sys = GetSelectedGameplaySystem();
        if (CrtRasterSection != null && sys != null)
        {
            VideoFilterMode activeMode = App.Library.Settings.GetVideoFilterFor(sys);
            bool isCrtRaster = !sys.IsVectorDisplay &&
                               (activeMode == VideoFilterMode.CrtScanlines ||
                                activeMode == VideoFilterMode.CrtArcade ||
                                activeMode == VideoFilterMode.CrtRfAntenna);
            bool isRf = !sys.IsVectorDisplay && activeMode == VideoFilterMode.CrtRfAntenna;
            bool isLed = !sys.IsVectorDisplay && activeMode == VideoFilterMode.LedVisor;

            CrtRasterSection.Visibility = isCrtRaster ? Visibility.Visible : Visibility.Collapsed;
            if (RfSubSection != null)
                RfSubSection.Visibility = isRf ? Visibility.Visible : Visibility.Collapsed;
            if (LedVisorSection != null)
                LedVisorSection.Visibility = isLed ? Visibility.Visible : Visibility.Collapsed;

            if (CrtRasterFilterBadgeText != null)
            {
                CrtRasterFilterBadgeText.Text = activeMode switch
                {
                    VideoFilterMode.CrtArcade => "CRT Arcade PVM",
                    VideoFilterMode.CrtRfAntenna => "CRT Antenna RF",
                    _ => "CRT Trinitron"
                };
            }
        }

        bool prevInit = _isInitializing;
        _isInitializing = true;
        try
        {
            var s = App.Library.Settings;
            PrefCrtBloomSlider.Value = Math.Clamp(s.CrtBloom, 0.0, 1.0);
            PrefCrtBloomSpreadSlider.Value = Math.Clamp(s.CrtBloomSpread, 0.0, 1.0);
            PrefCrtGlassGlareSlider.Value = Math.Clamp(s.CrtGlassGlare, 0.0, 1.0);
            PrefRfTuningSlider.Value = Math.Clamp(s.RfTuning, 0.0, 1.0);
            PrefRfNoiseSlider.Value = Math.Clamp(s.RfNoise, 0.0, 1.0);
            PrefRfChromaSlider.Value = Math.Clamp(s.RfChromaGhost, 0.0, 1.0);
            if (PrefLedGlowSlider != null)
                PrefLedGlowSlider.Value = Math.Clamp(s.LedVisorGlow, 0.0, 1.0);
            if (PrefLedSpreadSlider != null)
                PrefLedSpreadSlider.Value = Math.Clamp(s.LedVisorSpread, 0.0, 1.0);
            UpdateCrtRasterValueLabels();
            UpdateLedVisorValueLabels();
        }
        finally
        {
            _isInitializing = prevInit;
        }
    }

    private void UpdateCrtRasterValueLabels()
    {
        if (PrefCrtBloomSlider == null || PrefCrtBloomSpreadSlider == null || PrefCrtGlassGlareSlider == null ||
            PrefRfTuningSlider == null || PrefRfNoiseSlider == null || PrefRfChromaSlider == null ||
            PrefCrtBloomText == null || PrefCrtBloomSpreadText == null || PrefCrtGlassGlareText == null ||
            PrefRfTuningText == null || PrefRfNoiseText == null || PrefRfChromaText == null ||
            PrefCrtOverridesHintText == null)
            return;

        double bloom = PrefCrtBloomSlider.Value;
        double spread = PrefCrtBloomSpreadSlider.Value;
        double glare = PrefCrtGlassGlareSlider.Value;
        PrefCrtBloomText.Text = bloom <= 0.005 ? "Spento" : $"{Math.Round(bloom * 100):0}%";
        PrefCrtBloomSpreadText.Text = spread <= 0.15 ? "Stretto" : (spread >= 0.85 ? "Ampio" : $"{Math.Round(spread * 100):0}%");
        PrefCrtGlassGlareText.Text = glare <= 0.01 ? "Spento" : $"{Math.Round(glare * 100):0}%";
        PrefRfTuningText.Text = $"{Math.Round(PrefRfTuningSlider.Value * 100):0}%";
        PrefRfNoiseText.Text = $"{Math.Round(PrefRfNoiseSlider.Value * 100):0}%";
        PrefRfChromaText.Text = $"{Math.Round(PrefRfChromaSlider.Value * 100):0}%";

        int ovCount = App.Library.Settings.GameCrtEffectOverrides?.Count ?? 0;
        PrefCrtOverridesHintText.Text = ovCount > 0
            ? $"Valori predefiniti globali per tutti i CRT raster (esclusi vettoriali). Attivi {ovCount} override per singolo gioco (usa 'Ripristina predefiniti CRT' per azzerarli tutti)."
            : "Valori predefiniti globali per tutti i CRT raster (esclusi vettoriali). Dall'HUD in gioco puoi personalizzare il singolo titolo.";
    }

    private void CrtRasterSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PrefCrtBloomText == null) return;
        UpdateCrtRasterValueLabels();
        if (_isInitializing) return;

        var s = App.Library.Settings;
        s.CrtBloom = Math.Clamp(PrefCrtBloomSlider.Value, 0.0, 1.0);
        s.CrtBloomSpread = Math.Clamp(PrefCrtBloomSpreadSlider.Value, 0.0, 1.0);
        s.CrtGlassGlare = Math.Clamp(PrefCrtGlassGlareSlider.Value, 0.0, 1.0);
        s.RfTuning = Math.Clamp(PrefRfTuningSlider.Value, 0.0, 1.0);
        s.RfNoise = Math.Clamp(PrefRfNoiseSlider.Value, 0.0, 1.0);
        s.RfChromaGhost = Math.Clamp(PrefRfChromaSlider.Value, 0.0, 1.0);
        App.Library.ScheduleSave();
        SettingsUpdated?.Invoke();
    }

    private void ResetCrtRasterDefaults_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Library.Settings;
        s.CrtBloom = AppSettings.DefaultCrtBloom;
        s.CrtBloomSpread = AppSettings.DefaultCrtBloomSpread;
        s.CrtGlassGlare = AppSettings.DefaultCrtGlassGlare;
        s.RfTuning = AppSettings.DefaultRfTuning;
        s.RfNoise = AppSettings.DefaultRfNoise;
        s.RfChromaGhost = AppSettings.DefaultRfChromaGhost;
        s.GameCrtEffectOverrides?.Clear();
        PopulateCrtRasterControls();
        App.Library.Save();
        SettingsUpdated?.Invoke();
    }

    private void UpdateLedVisorValueLabels()
    {
        if (PrefLedGlowSlider == null || PrefLedSpreadSlider == null ||
            PrefLedGlowText == null || PrefLedSpreadText == null)
            return;
        double g = PrefLedGlowSlider.Value;
        double sp = PrefLedSpreadSlider.Value;
        PrefLedGlowText.Text = g <= 0.005 ? "Spento" : $"{Math.Round(g * 100):0}%";
        PrefLedSpreadText.Text = sp <= 0.15 ? "Stretto" : (sp >= 0.85 ? "Ampio" : $"{Math.Round(sp * 100):0}%");
    }

    private void LedVisorSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateLedVisorValueLabels();
        if (_isInitializing) return;
        App.Library.Settings.LedVisorGlow = Math.Clamp(PrefLedGlowSlider.Value, 0.0, 1.0);
        App.Library.Settings.LedVisorSpread = Math.Clamp(PrefLedSpreadSlider.Value, 0.0, 1.0);
        App.Library.ScheduleSave();
        SettingsUpdated?.Invoke();
    }

    private void ResetLedVisorDefaults_Click(object sender, RoutedEventArgs e)
    {
        App.Library.Settings.LedVisorGlow = AppSettings.DefaultLedVisorGlow;
        App.Library.Settings.LedVisorSpread = AppSettings.DefaultLedVisorSpread;
        PopulateCrtRasterControls();
        App.Library.Save();
        SettingsUpdated?.Invoke();
    }

    // =========================================================================
    // 3. CONTROLS TAB
    // =========================================================================

    private void PopulateControlsTab(string? selectedSystemId)
    {
        bool prevInit = _isInitializing;
        _isInitializing = true;
        try
        {
            ControlsSystemCombo.Items.Clear();
            ComboBoxItem? toSelect = null;
            foreach (var sys in ConsoleSystem.AllSystems.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var item = new ComboBoxItem { Content = sys.Name, Tag = sys.Id };
                ControlsSystemCombo.Items.Add(item);
                if (sys.Id == selectedSystemId) toSelect = item;
            }

            ControlsSystemCombo.SelectedItem = toSelect ?? ControlsSystemCombo.Items[0];
            ControlsPortCombo.SelectedIndex = 0;
            ControlsDeviceCombo.SelectedIndex = (UsbJoystickReader.IsConnected() || XInputReader.IsConnected(0)) ? 1 : 0;

            PrefTrackballCaptureCheck.IsChecked = App.Library.Settings.TrackballExclusiveCapture;
            double defSens = Math.Clamp(App.Library.Settings.DefaultTrackballSensitivity, 0.25, 3.0);
            PrefTrackballSensSlider.Value = defSens;
            PrefTrackballSensText.Text = $"{defSens:0.0#}×";
        }
        finally
        {
            _isInitializing = prevInit;
        }

        ControllerDiagram.MappingChanged += () =>
        {
            App.Library.Save();
            SettingsUpdated?.Invoke();
        };

        UpdateControlsSystemContext();
        RefreshPortSourceCombo();
        LoadSelectedControlsSystem();
        UpdateControlsMismatchBanner();
    }

    private string? SelectedControlsSystemId =>
        ControlsSystemCombo.SelectedItem is ComboBoxItem item ? item.Tag as string : null;

    private bool IsSelectedControlsSinglePlayer =>
        SelectedControlsSystemId != null && SinglePlayerHandheldIds.Contains(SelectedControlsSystemId);

    private int SelectedControlsPort =>
        ControlsPortCombo.SelectedItem is ComboBoxItem pi && int.TryParse(pi.Tag?.ToString(), out int p) ? p : 0;

    private void UpdateControlsSystemContext()
    {
        string? sysId = SelectedControlsSystemId;
        bool isSinglePlayer = sysId != null && SinglePlayerHandheldIds.Contains(sysId);

        if (isSinglePlayer)
        {
            bool prev = _isInitializing;
            _isInitializing = true;
            ControlsPortCombo.SelectedIndex = 0;
            _isInitializing = prev;
            ControlsPortCombo.IsEnabled = false;
            ControlsPortCombo.ToolTip = "Console portatile a singolo giocatore (P1)";
        }
        else
        {
            ControlsPortCombo.IsEnabled = true;
            ControlsPortCombo.ToolTip = null;
        }

        if (TrackballSection != null)
        {
            bool isArcade = string.Equals(sysId, "arcade", StringComparison.OrdinalIgnoreCase);
            TrackballSection.Visibility = isArcade ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ControlsSystemCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        UpdateControlsSystemContext();
        RefreshPortSourceCombo();
        LoadSelectedControlsSystem();
        UpdateControlsMismatchBanner();
    }

    private void ControlsDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        LoadSelectedControlsSystem();
        UpdateControlsMismatchBanner();
    }

    private void ControlsPortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        RefreshPortSourceCombo();
        LoadSelectedControlsSystem();
        UpdateControlsMismatchBanner();
    }

    private void ControlsPortSourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (SelectedControlsSystemId is string sysId &&
            ControlsPortSourceCombo.SelectedItem is ComboBoxItem srcItem && srcItem.Tag is string devTag)
        {
            App.Library.Settings.SetPortDevice(sysId, SelectedControlsPort, devTag);
            App.Library.Save();

            // Smart-sync the edited mapping profile when user assigns a specific device type to the port
            bool prev = _isInitializing;
            _isInitializing = true;
            try
            {
                if (string.Equals(devTag, "keyboard", StringComparison.OrdinalIgnoreCase))
                    ControlsDeviceCombo.SelectedIndex = 0;
                else if (devTag.StartsWith("xinput:", StringComparison.OrdinalIgnoreCase) ||
                         devTag.StartsWith("usb:", StringComparison.OrdinalIgnoreCase))
                    ControlsDeviceCombo.SelectedIndex = 1;
            }
            finally
            {
                _isInitializing = prev;
            }

            LoadSelectedControlsSystem();
            UpdateControlsMismatchBanner();
            SettingsUpdated?.Invoke();
        }
    }

    private void UpdateControlsMismatchBanner()
    {
        if (ControlsMismatchBanner == null || ControlsMismatchText == null || SelectedControlsSystemId is not string sysId)
            return;

        string portDev = App.Library.Settings.GetPortDevice(sysId, SelectedControlsPort);
        bool editingGamepad = ControlsDeviceCombo.SelectedItem is ComboBoxItem dev && dev.Tag?.ToString() == "Gamepad";

        if (string.Equals(portDev, "keyboard", StringComparison.OrdinalIgnoreCase) && editingGamepad)
        {
            ControlsMismatchText.Text =
                "Nota: questa porta usa 'Solo Tastiera'. Le modifiche al profilo Gamepad non avranno effetto finché non imposti 'Input porta' su Automatico o su un controller.";
            ControlsMismatchBanner.Visibility = Visibility.Visible;
        }
        else if ((portDev.StartsWith("xinput:", StringComparison.OrdinalIgnoreCase) ||
                  portDev.StartsWith("usb:", StringComparison.OrdinalIgnoreCase)) && !editingGamepad)
        {
            ControlsMismatchText.Text =
                "Nota: questa porta è assegnata a un controller dedicato. Le modifiche al profilo Tastiera non avranno effetto finché non imposti 'Input porta' su Automatico o Solo Tastiera.";
            ControlsMismatchBanner.Visibility = Visibility.Visible;
        }
        else
        {
            ControlsMismatchBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshPortSourceCombo()
    {
        if (ControlsPortSourceCombo == null || SelectedControlsSystemId is not string sysId)
            return;

        bool prev = _isInitializing;
        _isInitializing = true;
        try
        {
            string current = App.Library.Settings.GetPortDevice(sysId, SelectedControlsPort);
            ControlsPortSourceCombo.Items.Clear();

            var options = new List<(string tag, string label)>
            {
                ("auto", "Automatico (consigliato)"),
                ("keyboard", "Solo Tastiera")
            };
            for (uint u = 0; u < 4; u++)
            {
                bool conn = XInputReader.IsConnected(u);
                options.Add(($"xinput:{u}", conn ? $"Controller XInput #{u + 1} (connesso)" : $"Controller XInput #{u + 1}"));
            }
            foreach (var (devId, name) in UsbJoystickReader.EnumerateConnectedDevices())
            {
                options.Add(($"usb:{devId}", $"USB #{devId + 1}: {name}"));
            }
            if (!options.Any(o => o.tag == current))
                options.Add((current, current));

            ComboBoxItem? sel = null;
            foreach (var (tag, label) in options)
            {
                var ci = new ComboBoxItem { Content = label, Tag = tag };
                ControlsPortSourceCombo.Items.Add(ci);
                if (string.Equals(tag, current, StringComparison.OrdinalIgnoreCase))
                    sel = ci;
            }
            ControlsPortSourceCombo.SelectedItem = sel ?? ControlsPortSourceCombo.Items[0];
        }
        finally
        {
            _isInitializing = prev;
        }
    }

    private void LoadSelectedControlsSystem()
    {
        if (SelectedControlsSystemId is string id)
        {
            var sys = ConsoleSystem.GetById(id);
            bool isGamepad = ControlsDeviceCombo.SelectedItem is ComboBoxItem dev && dev.Tag?.ToString() == "Gamepad";
            if (sys != null)
            {
                ControllerDiagram.LoadSystem(
                    sys,
                    App.Library.Settings.GetControlsFor(sys.Id, SelectedControlsPort),
                    isGamepad,
                    portIndex: SelectedControlsPort,
                    showPortLabel: !IsSelectedControlsSinglePlayer);
            }
        }
    }

    private void PrefTrackballOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        App.Library.Settings.TrackballExclusiveCapture = PrefTrackballCaptureCheck.IsChecked == true;
        App.Library.Save();
        SettingsUpdated?.Invoke();
    }

    private void PrefTrackballSensSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PrefTrackballSensText == null) return;
        double val = Math.Clamp(e.NewValue, 0.25, 3.0);
        PrefTrackballSensText.Text = $"{val:0.0#}×";
        if (_isInitializing) return;
        App.Library.Settings.DefaultTrackballSensitivity = val;
        App.Library.Save();
        SettingsUpdated?.Invoke();
    }

    // =========================================================================
    // 4. CORES TAB
    // =========================================================================

    private void PopulateCoresTab()
    {
        double savedScrollOffset = CoresScrollViewer?.VerticalOffset ?? 0;

        CoresListPanel.Children.Clear();
        _coreActionButtons.Clear();

        foreach (var sys in ConsoleSystem.AllSystems.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var activeCore = sys.GetEffectiveCore(App.Library.Settings);
            bool installed = App.Cores.IsCoreInstalled(activeCore);

            var row = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(30, 32, 38)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 3, 0, 3)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(125) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(105) });

            var iconBmp = sys.LoadIconBitmap();
            if (iconBmp != null)
            {
                var img = new Image
                {
                    Source = iconBmp,
                    Width = 20,
                    Height = 20,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                Grid.SetColumn(img, 0);
                grid.Children.Add(img);
            }

            var infoStack = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            var headerRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            if (sys.AvailableCores.Count > 1)
            {
                headerRow.Children.Add(new TextBlock
                {
                    Text = $"{sys.Name}  —  ",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });

                var coreCombo = new ComboBox
                {
                    Width = 175,
                    Padding = new Thickness(6, 2, 6, 2),
                    FontSize = 11.5
                };
                ComboBoxItem? selItem = null;
                foreach (var c in sys.AvailableCores)
                {
                    var ci = new ComboBoxItem { Content = c.Name, Tag = c.Id };
                    coreCombo.Items.Add(ci);
                    if (c.Id == activeCore.Id) selItem = ci;
                }
                coreCombo.SelectedItem = selItem ?? coreCombo.Items[0];
                var capturedSys = sys;
                coreCombo.SelectionChanged += (_, _) =>
                {
                    if (coreCombo.SelectedItem is ComboBoxItem sel && sel.Tag is string cid)
                    {
                        App.Library.Settings.SelectedCores[capturedSys.Id] = cid;
                        App.Library.Save();
                        PopulateCoresTab();
                        SettingsUpdated?.Invoke();
                    }
                };
                headerRow.Children.Add(coreCombo);
            }
            else
            {
                headerRow.Children.Add(new TextBlock
                {
                    Text = $"{sys.Name}  —  {activeCore.Name}",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            if (sys.RequiredBios.Length > 0)
            {
                bool allBiosPresent = sys.RequiredBios.All(b =>
                    App.Library.BiosFileExists(sys.Id, b));
                var biosBadge = new Border
                {
                    Background = allBiosPresent
                        ? new SolidColorBrush(Color.FromRgb(24, 42, 34))
                        : new SolidColorBrush(Color.FromRgb(45, 36, 20)),
                    BorderBrush = allBiosPresent
                        ? new SolidColorBrush(Color.FromRgb(44, 96, 70))
                        : new SolidColorBrush(Color.FromRgb(112, 84, 30)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = $"BIOS richiesti: {string.Join(", ", sys.RequiredBios)}"
                };
                biosBadge.Child = new TextBlock
                {
                    Text = allBiosPresent ? "BIOS OK" : "BIOS richiesto",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = allBiosPresent
                        ? new SolidColorBrush(Color.FromRgb(76, 195, 138))
                        : new SolidColorBrush(Color.FromRgb(245, 197, 66))
                };
                headerRow.Children.Add(biosBadge);
            }

            infoStack.Children.Add(headerRow);

            string descSuffix = !string.IsNullOrEmpty(activeCore.Description) ? $"  •  {activeCore.Description}" : "";
            infoStack.Children.Add(new TextBlock
            {
                Text = $"Estensioni: {string.Join(", ", sys.Extensions)}  •  {activeCore.DllName}{descSuffix}",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });

            if (string.Equals(sys.Id, "arcade", StringComparison.OrdinalIgnoreCase))
            {
                infoStack.Children.Add(new TextBlock
                {
                    Text = "Coin = Select • Start = Start 1P • Eventuali BIOS arcade (es. neogeo.zip) vanno nella cartella ROM o BIOS.",
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(142, 147, 158)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            var statusText = new TextBlock
            {
                Text = installed ? "● Installato" : "○ Non installato",
                Foreground = installed
                    ? new SolidColorBrush(Color.FromRgb(76, 195, 138))
                    : new SolidColorBrush(Color.FromRgb(142, 147, 158)),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12
            };

            var actionBtn = new Button
            {
                Content = installed ? "Aggiorna" : "Installa",
                Style = (Style)FindResource(installed ? "ToolbarButtonStyle" : "AccentButtonStyle"),
                Padding = new Thickness(10, 5, 10, 5),
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = !_isDownloadingCore
            };
            _coreActionButtons.Add(actionBtn);

            actionBtn.Click += async (_, _) =>
            {
                if (_isDownloadingCore) return;
                _isDownloadingCore = true;
                SetCoreActionButtonsEnabled(false);
                CoreDownloadProgress.Visibility = Visibility.Visible;
                CoreDownloadProgress.Value = 5;
                CoreDownloadStatusText.Foreground = new SolidColorBrush(Color.FromRgb(64, 156, 255));
                try
                {
                    var progress = new Progress<(double pct, string msg)>(p =>
                    {
                        CoreDownloadProgress.Value = p.pct;
                        CoreDownloadStatusText.Text = p.msg;
                    });
                    await App.Cores.DownloadCoreAsync(activeCore, progress);
                    CoreDownloadStatusText.Foreground = new SolidColorBrush(Color.FromRgb(76, 195, 138));
                    CoreDownloadStatusText.Text = $"✓ {activeCore.Name} installato correttamente.";
                    _isDownloadingCore = false;
                    PopulateCoresTab();
                }
                catch (Exception ex)
                {
                    CoreDownloadStatusText.Foreground = new SolidColorBrush(Color.FromRgb(255, 105, 105));
                    CoreDownloadStatusText.Text = $"Errore download {activeCore.Name}: {ex.Message}";
                }
                finally
                {
                    _isDownloadingCore = false;
                    CoreDownloadProgress.Visibility = Visibility.Collapsed;
                    SetCoreActionButtonsEnabled(true);
                }
            };

            Grid.SetColumn(infoStack, 1);
            Grid.SetColumn(statusText, 2);
            Grid.SetColumn(actionBtn, 3);

            grid.Children.Add(infoStack);
            grid.Children.Add(statusText);
            grid.Children.Add(actionBtn);
            row.Child = grid;

            CoresListPanel.Children.Add(row);
        }

        if (CoresScrollViewer != null && savedScrollOffset > 0)
        {
            Dispatcher.BeginInvoke(() => CoresScrollViewer.ScrollToVerticalOffset(savedScrollOffset));
        }
    }

    private void SetCoreActionButtonsEnabled(bool enabled)
    {
        foreach (var btn in _coreActionButtons)
            btn.IsEnabled = enabled;
    }

    // =========================================================================
    // FOLDERS, MOVE LIBRARY & RETROACHIEVEMENTS
    // =========================================================================

    private void OpenLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", App.Library.BaseDataDir) { UseShellExecute = true });
    }

    private void OpenBiosFolder_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", App.Library.SystemBiosDir) { UseShellExecute = true });
    }

    private void OpenCoresFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(App.Cores.CoresDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", App.Cores.CoresDirectory) { UseShellExecute = true });
    }

    private void BrowseBiosFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Seleziona uno o più file BIOS da installare",
            Filter = "File BIOS (*.rom;*.bin;*.dat;*.img;*.zip;*.pce;*.A500;*.A1200;*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
            InstallDroppedBiosPaths(dlg.FileNames);
    }

    private void BiosDropZone_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            BiosDropZone.Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x2A, 0x42));
            BiosDropZone.BorderBrush = new SolidColorBrush(Color.FromRgb(0x40, 0x9C, 0xFF));
        }
        else
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void BiosDropZone_DragLeave(object sender, DragEventArgs e)
    {
        ResetBiosDropZoneStyle();
    }

    private void BiosDropZone_Drop(object sender, DragEventArgs e)
    {
        ResetBiosDropZoneStyle();
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            InstallDroppedBiosPaths(paths);
    }

    private void ResetBiosDropZoneStyle()
    {
        BiosDropZone.Background = new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x21));
        BiosDropZone.BorderBrush = new SolidColorBrush(Color.FromRgb(0x36, 0x40, 0x52));
    }

    private void InstallDroppedBiosPaths(IEnumerable<string> droppedPaths)
    {
        var filesToProcess = new List<string>();
        foreach (string p in droppedPaths)
        {
            if (Directory.Exists(p))
            {
                try { filesToProcess.AddRange(Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories)); }
                catch { }
            }
            else if (File.Exists(p))
            {
                filesToProcess.Add(p);
            }
        }

        if (filesToProcess.Count == 0)
            return;

        var installed = new List<OpenEmuWin.Services.DataTaxonomyService.BiosInstallResult>();
        var failed = new List<OpenEmuWin.Services.DataTaxonomyService.BiosInstallResult>();

        foreach (string file in filesToProcess)
        {
            var res = OpenEmuWin.Services.DataTaxonomyService.InstallBiosFile(App.Library.SystemBiosDir, file);
            if (res.Installed)
                installed.Add(res);
            else
                failed.Add(res);
        }

        if (installed.Count > 0 && failed.Count == 0)
        {
            string summary = installed.Count == 1
                ? $"{installed[0].FileName} → {ConsoleSystem.GetById(installed[0].SystemId ?? "")?.ShortName ?? installed[0].SystemId}"
                : $"{installed.Count} BIOS installati ({string.Join(", ", installed.Select(r => ConsoleSystem.GetById(r.SystemId ?? "")?.ShortName ?? r.SystemId).Distinct())})";
            BiosDropStatusText.Text = $"✓ Installato: {summary}";
            BiosDropStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x52, 0xD2, 0x73));
        }
        else if (installed.Count > 0)
        {
            BiosDropStatusText.Text = $"✓ {installed.Count} BIOS installati • ⚠ {failed.Count} ignorati ({failed[0].FileName}: {failed[0].ErrorReason})";
            BiosDropStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x57));
        }
        else
        {
            string reason = failed.Count == 1
                ? $"{failed[0].FileName}: {failed[0].ErrorReason}"
                : $"{failed.Count} file non riconosciuti ({failed[0].FileName}: {failed[0].ErrorReason})";
            BiosDropStatusText.Text = $"⚠ Nessun BIOS installato — {reason}";
            BiosDropStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x65));
        }
    }

    private void MoveLibrary_Click(object sender, RoutedEventArgs e)
    {
        OpenMoveLibraryDialog();
    }

    private void OpenMigrationWizard_Click(object sender, RoutedEventArgs e)
    {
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
        }
        else if (wizard.ImportCompleted)
        {
            App.Library.Load();
            RefreshLibraryLocationText();
            RefreshRomFoldersList();
            PopulateCoresTab();
            SettingsUpdated?.Invoke();
            Close();
        }
    }

    private void OpenMoveLibraryDialog()
    {
        var dlg = new MoveLibraryWindow { Owner = this };
        dlg.ShowDialog();
        if (dlg.LibraryRelocated)
        {
            RefreshLibraryLocationText();
            RefreshRomFoldersList();
            RefreshConsolidateRow();
            PopulateCoresTab();
            SettingsUpdated?.Invoke();
        }
    }

    private string GetCurrentRaApiKey() =>
        RaApiKeyPlainBox.Visibility == Visibility.Visible
            ? RaApiKeyPlainBox.Text.Trim()
            : RaApiKeyPasswordBox.Password.Trim();

    private void UpdateRaPanelState()
    {
        if (RaCredentialsPanel == null || RaEnabledCheck == null) return;
        bool enabled = RaEnabledCheck.IsChecked == true;
        RaCredentialsPanel.IsEnabled = enabled;
        RaCredentialsPanel.Opacity = enabled ? 1.0 : 0.45;
    }

    private void SaveRetroAchievementsSettings()
    {
        if (RaEnabledCheck == null || RaUsernameBox == null || RaApiKeyPasswordBox == null || RaApiKeyPlainBox == null)
            return;
        App.Library.Settings.RetroAchievementsEnabled = RaEnabledCheck.IsChecked == true;
        App.Library.Settings.RetroAchievementsUsername = RaUsernameBox.Text.Trim();
        App.Library.Settings.RetroAchievementsApiKey = GetCurrentRaApiKey();
        App.Library.Save();
    }

    private void RaOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        UpdateRaPanelState();
        SaveRetroAchievementsSettings();
    }

    private void RaApiKeyPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingRaApiKey || _isInitializing) return;
        _syncingRaApiKey = true;
        RaApiKeyPlainBox.Text = RaApiKeyPasswordBox.Password;
        _syncingRaApiKey = false;
    }

    private void RaApiKeyPlainBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingRaApiKey || _isInitializing) return;
        _syncingRaApiKey = true;
        RaApiKeyPasswordBox.Password = RaApiKeyPlainBox.Text;
        _syncingRaApiKey = false;
    }

    private void RaToggleApiKey_Click(object sender, RoutedEventArgs e)
    {
        bool showPlain = RaApiKeyPlainBox.Visibility != Visibility.Visible;
        if (showPlain)
        {
            _syncingRaApiKey = true;
            RaApiKeyPlainBox.Text = RaApiKeyPasswordBox.Password;
            _syncingRaApiKey = false;
            RaApiKeyPasswordBox.Visibility = Visibility.Collapsed;
            RaApiKeyPlainBox.Visibility = Visibility.Visible;
            RaToggleApiKeyBtn.Content = "Nascondi";
            RaApiKeyPlainBox.Focus();
            RaApiKeyPlainBox.CaretIndex = RaApiKeyPlainBox.Text.Length;
        }
        else
        {
            _syncingRaApiKey = true;
            RaApiKeyPasswordBox.Password = RaApiKeyPlainBox.Text;
            _syncingRaApiKey = false;
            RaApiKeyPlainBox.Visibility = Visibility.Collapsed;
            RaApiKeyPasswordBox.Visibility = Visibility.Visible;
            RaToggleApiKeyBtn.Content = "Mostra";
            RaApiKeyPasswordBox.Focus();
        }
    }

    private async void RaTest_Click(object sender, RoutedEventArgs e)
    {
        RaTestBtn.IsEnabled = false;
        RaStatusText.Text = "Verifica in corso...";
        RaStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");

        SaveRetroAchievementsSettings();

        try
        {
            var ra = new Services.RetroAchievementsService();
            var (ok, msg) = await ra.TestCredentialsAsync(RaUsernameBox.Text, GetCurrentRaApiKey());
            RaStatusText.Text = msg;
            RaStatusText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(76, 195, 138) : Color.FromRgb(255, 105, 105));
        }
        finally
        {
            RaTestBtn.IsEnabled = true;
        }
    }
}
