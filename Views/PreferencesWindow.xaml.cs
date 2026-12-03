using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenEmuWin.Core;
using OpenEmuWin.Models;

namespace OpenEmuWin.Views;

public partial class PreferencesWindow : Window
{
    private bool _isInitializing = true;

    public event Action? SettingsUpdated;

    public PreferencesWindow(string? initialTab = null, string? initialControlsSystemId = null)
    {
        InitializeComponent();
        PopulateLibraryTab();
        PopulateGameplayTab(initialControlsSystemId);
        PopulateControlsTab(initialControlsSystemId);
        PopulateCoresTab();
        _isInitializing = false;

        if (initialTab == "Controls")
            TabControlsBtn.IsChecked = true;
        else if (initialTab == "Cores")
            TabCoresBtn.IsChecked = true;
        else if (initialTab == "Gameplay")
            TabGameplayBtn.IsChecked = true;
    }

    private void TabChanged(object sender, RoutedEventArgs e)
    {
        if (PanelLibrary == null) return;
        PanelLibrary.Visibility = TabLibraryBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelGameplay.Visibility = TabGameplayBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelControls.Visibility = TabControlsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCores.Visibility = TabCoresBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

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

        CopyRomsToLibraryCheck.IsChecked = App.Library.Settings.CopyRomsToLibrary;
        AutoBoxArtCheck.IsChecked = App.Library.Settings.AutoFetchBoxArt;
        ScanOnStartupCheck.IsChecked = App.Library.Settings.ScanOnStartup;
        UpdateToggleAllSystemsButton();
        RefreshRomFoldersList();
        RefreshLibraryLocationText();
        RefreshConsolidateRow();
    }

    private void RefreshConsolidateRow()
    {
        if (ConsolidateRomsDescText == null || ConsolidateRomsBtn == null) return;
        var (consolidatable, missing) = App.Library.GetExternalGamesBreakdown();
        if (consolidatable == 0 && missing == 0)
        {
            ConsolidateRomsDescText.Text = "Tutte le ROM in libreria sono già consolidate dentro Game Library (100% portabile).";
            ConsolidateRomsBtn.IsEnabled = false;
        }
        else if (consolidatable == 0 && missing > 0)
        {
            ConsolidateRomsDescText.Text = $"{missing} giochi esterni non trovati su disco (collega l'unità esterna o usa Pulisci libreria).";
            ConsolidateRomsBtn.IsEnabled = false;
        }
        else
        {
            string label = consolidatable == 1 ? "1 gioco punta" : $"{consolidatable} giochi puntano";
            string extra = missing > 0 ? $" ({missing} non trovati su disco)" : "";
            ConsolidateRomsDescText.Text = $"{label} a cartelle esterne{extra}: copiali dentro Game Library nella posizione attiva.";
            ConsolidateRomsBtn.IsEnabled = true;
        }
    }

    private void RefreshLibraryLocationText()
    {
        if (LibraryLocationText == null) return;
        var loc = App.Library.Location;
        if (LibraryModeBadge != null)
        {
            LibraryModeBadge.Text = loc.Mode switch
            {
                Services.StorageLocationMode.Portable => "Portable (path relativo)",
                Services.StorageLocationMode.Custom => "Cartella personalizzata",
                _ => "Predefinita (AppData)"
            };
        }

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
        IsEnabled = false;
        try
        {
            await App.Library.CleanupLibraryAsync(includeOfflineVolumes: false);
            await System.Threading.Tasks.Task.Run(() => App.Library.ScanFoldersAsync());
        }
        finally
        {
            IsEnabled = true;
            RefreshConsolidateRow();
            SettingsUpdated?.Invoke();
        }
    }

    private async void ConsolidateRoms_Click(object sender, RoutedEventArgs e)
    {
        var (externalCount, _) = App.Library.GetExternalGamesBreakdown();
        if (externalCount == 0)
        {
            RefreshConsolidateRow();
            return;
        }

        string modeLabel = App.Library.Location.Mode switch
        {
            Services.StorageLocationMode.Portable => "Portable",
            Services.StorageLocationMode.Custom => "Personalizzata",
            _ => "AppData"
        };

        var confirm = MessageBox.Show(this,
            $"Copiare {(externalCount == 1 ? "1 gioco esterno" : $"{externalCount} giochi esterni")} dentro la libreria attiva ({modeLabel})?\n\n" +
            $"Destinazione: {App.Library.RomsDir}\n\nI file originali nelle cartelle esterne non verranno eliminati.",
            "Consolida ROM nella libreria",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        ConsolidateRomsBtn.IsEnabled = false;
        LibraryActionStatusText.Visibility = Visibility.Visible;
        LibraryActionStatusText.Text = "Consolidamento ROM nella libreria in corso...";
        try
        {
            var progress = new Progress<Services.MoveLibraryProgress>(p =>
            {
                LibraryActionStatusText.Text = $"{p.Phase} ({p.FilesDone}/{p.TotalFiles}) {p.CurrentFile}";
            });
            var res = await App.Library.ConsolidateExternalRomsAsync(progress);
            double mb = res.BytesCopied / (1024.0 * 1024.0);
            var parts = new List<string> { $"{res.Copied} copiati ({mb:0.0} MB)" };
            if (res.SkippedMissing > 0) parts.Add($"{res.SkippedMissing} non trovati su disco");
            if (res.Failed > 0) parts.Add($"{res.Failed} errori");
            LibraryActionStatusText.Text = $"Consolidamento completato: {string.Join(" • ", parts)}.";
            SettingsUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            LibraryActionStatusText.Text = $"Errore consolidamento: {ex.Message}";
        }
        finally
        {
            RefreshConsolidateRow();
        }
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
        App.Library.Settings.CopyRomsToLibrary = CopyRomsToLibraryCheck.IsChecked == true;
        App.Library.Settings.AutoFetchBoxArt = AutoBoxArtCheck.IsChecked == true;
        App.Library.Settings.ScanOnStartup = ScanOnStartupCheck.IsChecked == true;
        App.Library.Save();
        SettingsUpdated?.Invoke();
    }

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

            PrefTrackballCaptureCheck.IsChecked = App.Library.Settings.TrackballExclusiveCapture;
            double defSens = Math.Clamp(App.Library.Settings.DefaultTrackballSensitivity, 0.25, 3.0);
            PrefTrackballSensSlider.Value = defSens;
            PrefTrackballSensText.Text = $"{defSens:0.0#}×";

            RaEnabledCheck.IsChecked = App.Library.Settings.RetroAchievementsEnabled;
            RaUsernameBox.Text = App.Library.Settings.RetroAchievementsUsername ?? "";
            RaApiKeyBox.Text = App.Library.Settings.RetroAchievementsApiKey ?? "";
        }
        finally
        {
            _isInitializing = prevInit;
        }

        PopulateFilterComboForSelectedSystem();
        PopulateVectorBeamControls();
        AspectRatioCheck.IsChecked = App.Library.Settings.MaintainAspectRatio;
        AutoSaveCheck.IsChecked = App.Library.Settings.AutoSaveOnExit;
        SeparateWindowCheck.IsChecked = App.Library.Settings.SeparateGameWindow;

        PopulateArcadeCoreSelector();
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
                    (VideoFilterMode.CrtScanlines,   "CRT Trinitron (Aperture Grille + Scanlines)"),
                    (VideoFilterMode.CrtArcade,      "CRT Arcade PVM (Slot Mask + Curvatura)"),
                    (VideoFilterMode.LcdGrid,        "LCD Portatile (Matrice Subpixel RGB)")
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
    }

    private void PopulateVectorBeamControls()
    {
        var sys = GetSelectedGameplaySystem();
        if (VectorBeamSection == null || sys == null) return;

        VectorBeamSection.Visibility = (sys.IsVectorDisplay || sys.Id == "arcade")
            ? Visibility.Visible
            : Visibility.Collapsed;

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
        PrefBeamWidthText.Text = $"{PrefBeamWidthSlider.Value:0.00}×";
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
        App.Library.Settings.ArcadeVectorStyle = VectorDisplayStyle.VectorCrtColor;
        App.Library.Settings.VectorBeamWidth = 1.00;
        App.Library.Settings.VectorGlow = 1.00;
        App.Library.Settings.VectorFlicker = 0.22;
        App.Library.Settings.VectorPersistence = 0.68;
        App.Library.Save();
        PopulateVectorBeamControls();
        SettingsUpdated?.Invoke();
    }

    private void PopulateArcadeCoreSelector()
    {
        var arcade = ConsoleSystem.GetById("arcade");
        if (arcade == null || ArcadeCoreCombo == null) return;

        bool prevInit = _isInitializing;
        _isInitializing = true;
        try
        {
            ArcadeCoreCombo.Items.Clear();
            var activeCore = arcade.GetEffectiveCore(App.Library.Settings);
            ComboBoxItem? toSelect = null;
            foreach (var c in arcade.AvailableCores)
            {
                var item = new ComboBoxItem { Content = c.Name, Tag = c.Id };
                ArcadeCoreCombo.Items.Add(item);
                if (c.Id == activeCore.Id) toSelect = item;
            }
            ArcadeCoreCombo.SelectedItem = toSelect ?? (ArcadeCoreCombo.Items.Count > 0 ? ArcadeCoreCombo.Items[0] : null);
        }
        finally
        {
            _isInitializing = prevInit;
        }

        RefreshArcadeCoreCard();
    }

    private void RefreshArcadeCoreCard()
    {
        var arcade = ConsoleSystem.GetById("arcade");
        if (arcade == null || ArcadeCoreDescText == null || ArcadeCoreInstallBtn == null) return;

        var activeCore = arcade.GetEffectiveCore(App.Library.Settings);
        bool installed = App.Cores.IsCoreInstalled(activeCore);
        ArcadeCoreDescText.Text = installed
            ? $"{activeCore.Description}  •  ● Installato ({activeCore.DllName})"
            : $"{activeCore.Description}  •  ○ Verrà scaricato al primo avvio ({activeCore.DllName})";
        ArcadeCoreDescText.Foreground = installed
            ? new SolidColorBrush(Color.FromRgb(76, 195, 138))
            : (Brush)FindResource("TextSecondaryBrush");

        ArcadeCoreInstallBtn.Content = installed ? "Aggiorna" : "Installa";
        ArcadeCoreInstallBtn.Style = (Style)FindResource(installed ? "ToolbarButtonStyle" : "AccentButtonStyle");
    }

    private void ArcadeCoreCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (ArcadeCoreCombo.SelectedItem is ComboBoxItem item && item.Tag is string coreId)
        {
            App.Library.Settings.SelectedCores["arcade"] = coreId;
            App.Library.Save();
            RefreshArcadeCoreCard();
            PopulateCoresTab();
            SettingsUpdated?.Invoke();
        }
    }

    private async void ArcadeCoreInstall_Click(object sender, RoutedEventArgs e)
    {
        var arcade = ConsoleSystem.GetById("arcade");
        if (arcade == null) return;

        var activeCore = arcade.GetEffectiveCore(App.Library.Settings);
        ArcadeCoreInstallBtn.IsEnabled = false;
        ArcadeCoreProgress.Visibility = Visibility.Visible;
        ArcadeCoreProgress.Value = 5;
        try
        {
            var progress = new Progress<(double pct, string msg)>(p =>
            {
                ArcadeCoreProgress.Value = p.pct;
                ArcadeCoreDescText.Text = p.msg;
                ArcadeCoreDescText.Foreground = new SolidColorBrush(Color.FromRgb(64, 156, 255));
            });
            await App.Cores.DownloadCoreAsync(activeCore, progress);
            RefreshArcadeCoreCard();
            PopulateCoresTab();
        }
        catch (Exception ex)
        {
            ArcadeCoreDescText.Text = $"Errore download {activeCore.Name}: {ex.Message}";
            ArcadeCoreDescText.Foreground = new SolidColorBrush(Color.FromRgb(235, 90, 90));
        }
        finally
        {
            ArcadeCoreProgress.Visibility = Visibility.Collapsed;
            ArcadeCoreInstallBtn.IsEnabled = true;
        }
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
            SettingsUpdated?.Invoke();
        }
    }

    private void ResetVideoFilters_Click(object sender, RoutedEventArgs e)
    {
        App.Library.Settings.SystemVideoFilters?.Clear();
        App.Library.Settings.VectorStyle = VectorDisplayStyle.VectorCrtP4;
        App.Library.Save();
        PopulateFilterComboForSelectedSystem();
        SettingsUpdated?.Invoke();
    }

    private void GameplayOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        App.Library.Settings.MaintainAspectRatio = AspectRatioCheck.IsChecked == true;
        App.Library.Settings.AutoSaveOnExit = AutoSaveCheck.IsChecked == true;
        App.Library.Settings.SeparateGameWindow = SeparateWindowCheck.IsChecked == true;
        App.Library.Save();
        SettingsUpdated?.Invoke();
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

    private void PopulateControlsTab(string? selectedSystemId)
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
        ControllerDiagram.MappingChanged += () =>
        {
            App.Library.Save();
            SettingsUpdated?.Invoke();
        };

        RefreshPortSourceCombo();
        LoadSelectedControlsSystem();
    }

    private int SelectedControlsPort =>
        ControlsPortCombo.SelectedItem is ComboBoxItem pi && int.TryParse(pi.Tag?.ToString(), out int p) ? p : 0;

    private void ControlsSystemCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing) RefreshPortSourceCombo();
        LoadSelectedControlsSystem();
    }

    private void ControlsDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
            LoadSelectedControlsSystem();
    }

    private void ControlsPortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        RefreshPortSourceCombo();
        LoadSelectedControlsSystem();
    }

    private void ControlsPortSourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (ControlsSystemCombo.SelectedItem is ComboBoxItem sysItem && sysItem.Tag is string sysId &&
            ControlsPortSourceCombo.SelectedItem is ComboBoxItem srcItem && srcItem.Tag is string devTag)
        {
            App.Library.Settings.SetPortDevice(sysId, SelectedControlsPort, devTag);
            App.Library.Save();
            SettingsUpdated?.Invoke();
        }
    }

    private void RefreshPortSourceCombo()
    {
        if (ControlsPortSourceCombo == null || ControlsSystemCombo.SelectedItem is not ComboBoxItem sysItem || sysItem.Tag is not string sysId)
            return;

        bool prev = _isInitializing;
        _isInitializing = true;
        try
        {
            string current = App.Library.Settings.GetPortDevice(sysId, SelectedControlsPort);
            ControlsPortSourceCombo.Items.Clear();

            var options = new System.Collections.Generic.List<(string tag, string label)>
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
        if (ControlsSystemCombo.SelectedItem is ComboBoxItem item && item.Tag is string id)
        {
            var sys = ConsoleSystem.GetById(id);
            bool isGamepad = ControlsDeviceCombo.SelectedItem is ComboBoxItem dev && dev.Tag?.ToString() == "Gamepad";
            if (sys != null)
                ControllerDiagram.LoadSystem(sys, App.Library.Settings.GetControlsFor(sys.Id, SelectedControlsPort), isGamepad);
        }
    }

    private void PopulateCoresTab()
    {
        CoresListPanel.Children.Clear();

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
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });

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

            var infoStack = new StackPanel();
            if (sys.AvailableCores.Count > 1)
            {
                var headerRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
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
                        if (capturedSys.Id == "arcade")
                            PopulateArcadeCoreSelector();
                        SettingsUpdated?.Invoke();
                    }
                };
                headerRow.Children.Add(coreCombo);
                infoStack.Children.Add(headerRow);
            }
            else
            {
                infoStack.Children.Add(new TextBlock
                {
                    Text = $"{sys.Name}  —  {activeCore.Name}",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold
                });
            }

            string descSuffix = !string.IsNullOrEmpty(activeCore.Description) ? $"  •  {activeCore.Description}" : "";
            infoStack.Children.Add(new TextBlock
            {
                Text = $"Estensioni: {string.Join(", ", sys.Extensions)}  •  {activeCore.DllName}{descSuffix}",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondaryBrush")
            });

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
                VerticalAlignment = VerticalAlignment.Center
            };

            actionBtn.Click += async (_, _) =>
            {
                actionBtn.IsEnabled = false;
                CoreDownloadProgress.Visibility = Visibility.Visible;
                CoreDownloadProgress.Value = 5;
                try
                {
                    var progress = new Progress<(double pct, string msg)>(p =>
                    {
                        CoreDownloadProgress.Value = p.pct;
                        CoreDownloadStatusText.Text = p.msg;
                    });
                    await App.Cores.DownloadCoreAsync(activeCore, progress);
                    PopulateCoresTab();
                    if (sys.Id == "arcade")
                        RefreshArcadeCoreCard();
                }
                catch (Exception ex)
                {
                    CoreDownloadStatusText.Text = $"Errore download: {ex.Message}";
                }
                finally
                {
                    CoreDownloadProgress.Visibility = Visibility.Collapsed;
                    actionBtn.IsEnabled = true;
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
    }

    private void OpenLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", App.Library.BaseDataDir) { UseShellExecute = true });
    }

    private void OpenBiosFolder_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", App.Library.SystemBiosDir) { UseShellExecute = true });
    }

    private void MoveLibrary_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new MoveLibraryWindow { Owner = this };
        if (dlg.ShowDialog() == true && dlg.LibraryRelocated)
        {
            RefreshLibraryLocationText();
            RefreshRomFoldersList();
            RefreshConsolidateRow();
            PopulateCoresTab();
            RefreshArcadeCoreCard();
            SettingsUpdated?.Invoke();
        }
    }

    private void RaOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        App.Library.Settings.RetroAchievementsEnabled = RaEnabledCheck.IsChecked == true;
        App.Library.Settings.RetroAchievementsUsername = RaUsernameBox.Text.Trim();
        App.Library.Settings.RetroAchievementsApiKey = RaApiKeyBox.Text.Trim();
        App.Library.Save();
    }

    private async void RaTest_Click(object sender, RoutedEventArgs e)
    {
        RaTestBtn.IsEnabled = false;
        RaStatusText.Text = "Verifica in corso...";
        RaStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");

        App.Library.Settings.RetroAchievementsEnabled = RaEnabledCheck.IsChecked == true;
        App.Library.Settings.RetroAchievementsUsername = RaUsernameBox.Text.Trim();
        App.Library.Settings.RetroAchievementsApiKey = RaApiKeyBox.Text.Trim();
        App.Library.Save();

        try
        {
            var ra = new OpenEmuWin.Services.RetroAchievementsService();
            var (ok, msg) = await ra.TestCredentialsAsync(RaUsernameBox.Text, RaApiKeyBox.Text);
            RaStatusText.Text = msg;
            RaStatusText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(76, 195, 138) : Color.FromRgb(255, 105, 105));
        }
        finally
        {
            RaTestBtn.IsEnabled = true;
        }
    }
}
