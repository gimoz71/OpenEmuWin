using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using OpenEmuWin.Services;

namespace OpenEmuWin.Views;

public partial class MigrationWizardWindow : Window
{
    private enum WizardPage
    {
        Home,
        ExportStep1,
        ExportStep2,
        ExportDone,
        ImportStep1,
        ImportStep2,
        ImportDone
    }

    private WizardPage _page = WizardPage.Home;
    private Dictionary<PackageCategories, CategoryStats>? _exportStats;
    private PackageInspectionResult? _inspectedPackage;
    private string? _lastExportedPath;
    private CancellationTokenSource? _opCts;
    private bool _isBusy;

    public bool ImportCompleted { get; private set; }
    public bool RestartRequested { get; private set; }

    public MigrationWizardWindow()
    {
        InitializeComponent();
        NavigateTo(WizardPage.Home);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_isBusy)
        {
            var ans = MessageBox.Show(this,
                "Un'operazione di esportazione/importazione è in corso. Vuoi annullarla?",
                "Operazione in corso", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ans != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _opCts?.Cancel();
        }
        base.OnClosing(e);
    }

    private void HomeCard_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is Border b)
        {
            b.Background = new SolidColorBrush(Color.FromRgb(0x20, 0x26, 0x33));
            b.BorderBrush = new SolidColorBrush(Color.FromRgb(0x40, 0x9C, 0xFF));
        }
    }

    private void HomeCard_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is Border b)
        {
            b.Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1C, 0x22));
            b.BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x34, 0x42));
        }
    }

    private void ChooseExport_Click(object sender, MouseButtonEventArgs e) => StartExportWizard();
    private void ChooseExportBtn_Click(object sender, RoutedEventArgs e) => StartExportWizard();
    private void ChooseImport_Click(object sender, MouseButtonEventArgs e) => NavigateTo(WizardPage.ImportStep1);
    private void ChooseImportBtn_Click(object sender, RoutedEventArgs e) => NavigateTo(WizardPage.ImportStep1);

    private void StartExportWizard()
    {
        ApplyPresetShareFriend();
        NavigateTo(WizardPage.ExportStep1);
        _ = LoadExportSizeEstimatesAsync();
    }

    private async Task LoadExportSizeEstimatesAsync()
    {
        ExportEstimateTotalText.Text = "Calcolo dimensioni...";
        try
        {
            _exportStats = await LibraryBackupService.EstimateExportSizesAsync(App.Library, App.Cores.CoresDirectory);
            UpdateExportSizeLabels();
        }
        catch
        {
            ExportEstimateTotalText.Text = "";
        }
    }

    private void PresetShareFriend_Click(object sender, RoutedEventArgs e) => ApplyPresetShareFriend();

    private void ApplyPresetShareFriend()
    {
        ExpChkSettings.IsChecked = true;
        ExpChkBios.IsChecked = true;
        ExpChkCores.IsChecked = true;
        ExpChkOverlays.IsChecked = true;
        ExpChkLibrary.IsChecked = false;
        ExpChkSaves.IsChecked = false;
        ExpChkRoms.IsChecked = false;
        ExpChkSanitize.IsChecked = true;
        UpdateExportSizeLabels();
    }

    private void PresetFullBackup_Click(object sender, RoutedEventArgs e)
    {
        ExpChkSettings.IsChecked = true;
        ExpChkBios.IsChecked = true;
        ExpChkCores.IsChecked = true;
        ExpChkOverlays.IsChecked = true;
        ExpChkLibrary.IsChecked = true;
        ExpChkSaves.IsChecked = true;
        ExpChkRoms.IsChecked = false;
        ExpChkSanitize.IsChecked = false;
        UpdateExportSizeLabels();
    }

    private void ExportSelectionChanged(object sender, RoutedEventArgs e) => UpdateExportSizeLabels();

    private PackageCategories GetSelectedExportCategories()
    {
        PackageCategories c = PackageCategories.None;
        if (ExpChkSettings.IsChecked == true) c |= PackageCategories.Settings;
        if (ExpChkBios.IsChecked == true) c |= PackageCategories.Bios;
        if (ExpChkCores.IsChecked == true) c |= PackageCategories.Cores;
        if (ExpChkOverlays.IsChecked == true) c |= PackageCategories.OverlaysAndBezels;
        if (ExpChkLibrary.IsChecked == true) c |= PackageCategories.LibraryAndCovers;
        if (ExpChkSaves.IsChecked == true) c |= PackageCategories.SavesAndMedia;
        if (ExpChkRoms.IsChecked == true) c |= PackageCategories.Roms;
        return c;
    }

    private void UpdateExportSizeLabels()
    {
        if (ExpLibraryWithoutRomsWarning != null)
        {
            bool libNoRoms = ExpChkLibrary.IsChecked == true && ExpChkRoms.IsChecked != true;
            ExpLibraryWithoutRomsWarning.Visibility = libNoRoms ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_exportStats == null) return;

        string Fmt(PackageCategories cat)
        {
            if (!_exportStats.TryGetValue(cat, out var st) || st.FileCount == 0)
                return "Vuoto";
            return $"{st.FileCount} file • {LibraryBackupService.FormatBytes(st.TotalBytes)}";
        }

        ExpSizeSettings.Text = Fmt(PackageCategories.Settings);
        ExpSizeBios.Text = Fmt(PackageCategories.Bios);
        ExpSizeCores.Text = Fmt(PackageCategories.Cores);
        ExpSizeOverlays.Text = Fmt(PackageCategories.OverlaysAndBezels);
        ExpSizeLibrary.Text = Fmt(PackageCategories.LibraryAndCovers);
        ExpSizeSaves.Text = Fmt(PackageCategories.SavesAndMedia);
        ExpSizeRoms.Text = Fmt(PackageCategories.Roms);

        var selected = GetSelectedExportCategories();
        int totalFiles = 0;
        long totalBytes = 0;
        foreach (var kv in _exportStats)
        {
            if (selected.HasFlag(kv.Key))
            {
                totalFiles += kv.Value.FileCount;
                totalBytes += kv.Value.TotalBytes;
            }
        }
        ExportEstimateTotalText.Text = totalFiles > 0
            ? $"Stima: {totalFiles} file ({LibraryBackupService.FormatBytes(totalBytes)})"
            : "Nessuna categoria selezionata";

        if (_page == WizardPage.ExportStep1)
            NextActionBtn.IsEnabled = selected != PackageCategories.None;
    }

    private void BrowseExportDest_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Salva pacchetto OpenEmuWin",
            Filter = "Pacchetto OpenEmuWin (*.oewpack)|*.oewpack|Archivio ZIP (*.zip)|*.zip",
            FileName = Path.GetFileName(ExpDestPathBox.Text)
        };
        if (dlg.ShowDialog(this) == true)
            ExpDestPathBox.Text = dlg.FileName;
    }

    private void PrepareExportStep2()
    {
        if (string.IsNullOrWhiteSpace(ExpDestPathBox.Text))
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string kind = ExpChkSanitize.IsChecked == true ? "Setup" : "Backup";
            ExpDestPathBox.Text = Path.Combine(desktop, $"OpenEmuWin_{kind}_{DateTime.Now:yyyy-MM-dd_HHmm}.oewpack");
        }

        var selected = GetSelectedExportCategories();
        var names = new List<string>();
        if (selected.HasFlag(PackageCategories.Settings)) names.Add("Impostazioni, Shader & Controlli");
        if (selected.HasFlag(PackageCategories.Bios)) names.Add("BIOS di sistema");
        if (selected.HasFlag(PackageCategories.Cores)) names.Add("Core Libretro");
        if (selected.HasFlag(PackageCategories.OverlaysAndBezels)) names.Add("Bezel 4K & Overlay");
        if (selected.HasFlag(PackageCategories.LibraryAndCovers)) names.Add("Libreria & Copertine");
        if (selected.HasFlag(PackageCategories.SavesAndMedia)) names.Add("Salvataggi & Screenshot");
        if (selected.HasFlag(PackageCategories.Roms)) names.Add("ROM / Giochi");

        string privacy = ExpChkSanitize.IsChecked == true
            ? "Sanitizzato per condivisione (chiavi API, RetroAchievements e cartelle locali rimosse)"
            : "Backup completo (mantiene chiavi API e percorsi locali)";

        ExpSummaryText.Text =
            $"• Categorie ({names.Count}): {string.Join(", ", names)}\n" +
            $"• Privacy: {privacy}\n" +
            $"• {ExportEstimateTotalText.Text}";
    }

    private async Task RunExportAsync()
    {
        string dest = ExpDestPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(dest))
        {
            MessageBox.Show(this, "Seleziona un percorso di salvataggio valido.", "Migrazione & Backup", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var options = new PackageExportOptions(GetSelectedExportCategories(), ExpChkSanitize.IsChecked == true);
        SetBusy(true, isExport: true);
        ExpProgressPanel.Visibility = Visibility.Visible;
        ExpProgressBar.Value = 0;
        ExpProgressPct.Text = "0%";
        ExpProgressLabel.Text = "Preparazione archivio...";

        _opCts = new CancellationTokenSource();
        var prog = new Progress<PackageProgress>(p =>
        {
            double pct = p.TotalFiles > 0 ? Math.Clamp(100.0 * p.ProcessedFiles / p.TotalFiles, 0, 100) : 100;
            ExpProgressBar.Value = pct;
            ExpProgressPct.Text = $"{pct:0}%";
            ExpProgressLabel.Text = $"({p.ProcessedFiles}/{p.TotalFiles}) {p.CurrentItem}";
        });

        try
        {
            var res = await LibraryBackupService.CreatePackageAsync(
                App.Library, App.Cores.CoresDirectory, dest, options, prog, _opCts.Token);
            _lastExportedPath = res.ZipPath;
            ExpDoneSummaryText.Text =
                $"File: {res.ZipPath}\n" +
                $"Dimensione finale: {LibraryBackupService.FormatBytes(res.ZipBytes)}\n" +
                $"File archiviati: {res.FilesArchived}" +
                (res.WasSanitized ? "\n\n✓ Sanitizzato: pronto da condividere in sicurezza." : "");
            NavigateTo(WizardPage.ExportDone);
        }
        catch (OperationCanceledException)
        {
            ExpProgressLabel.Text = "Esportazione annullata.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Errore durante l'esportazione:\n{ex.Message}", "Errore Esportazione", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, isExport: true);
        }
    }

    private void OpenExportedFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastExportedPath) && File.Exists(_lastExportedPath))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastExportedPath}\"") { UseShellExecute = true });
    }

    // ─── IMPORT FLOW ───────────────────────────────────────────────────────────

    private void ImpDropZone_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            ImpDropZone.Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x2A, 0x42));
            ImpDropZone.BorderBrush = new SolidColorBrush(Color.FromRgb(0x40, 0x9C, 0xFF));
        }
        else
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void ImpDropZone_DragLeave(object sender, DragEventArgs e)
    {
        ImpDropZone.Background = new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x21));
        ImpDropZone.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x47, 0x5C));
    }

    private async void ImpDropZone_Drop(object sender, DragEventArgs e)
    {
        ImpDropZone_DragLeave(sender, e);
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            e.Handled = true;
            await InspectAndAdvanceImportAsync(files[0]);
        }
    }

    private async void BrowseImportPackage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Seleziona pacchetto OpenEmuWin (.oewpack / .zip)",
            Filter = "Pacchetti OpenEmuWin (*.oewpack;*.zip)|*.oewpack;*.zip|Tutti i file (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
            await InspectAndAdvanceImportAsync(dlg.FileName);
    }

    private async Task InspectAndAdvanceImportAsync(string path)
    {
        ImpStep1StatusText.Text = "Analisi pacchetto in corso...";
        ImpStep1StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x78, 0xB8, 0xFF));
        try
        {
            var info = await LibraryBackupService.InspectPackageAsync(path);
            if (info.TotalEntries == 0 || info.AvailableCategories == PackageCategories.None)
            {
                ImpStep1StatusText.Text = "⚠ L'archivio non contiene file riconosciuti di OpenEmuWin.";
                ImpStep1StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x65));
                return;
            }

            _inspectedPackage = info;
            PopulateImportStep2(info);
            NavigateTo(WizardPage.ImportStep2);
        }
        catch (Exception ex)
        {
            ImpStep1StatusText.Text = $"⚠ Impossibile leggere l'archivio: {ex.Message}";
            ImpStep1StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x65));
        }
    }

    private void PopulateImportStep2(PackageInspectionResult info)
    {
        ImpPkgHeaderText.Text = $"{Path.GetFileName(info.PackagePath)} ({LibraryBackupService.FormatBytes(info.PackageBytes)})";
        string dateStr = info.CreatedUtc.HasValue ? info.CreatedUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm") : "N/D";
        string kindStr = info.ManifestVersion >= 2
            ? (info.WasSanitized ? "Pacchetto Condivisione (Sanitizzato)" : "Pacchetto Backup Completo")
            : (info.ManifestVersion == 1 ? "Backup legacy v1 (.zip)" : "Archivio ZIP standard");
        ImpPkgMetaText.Text = $"Tipo: {kindStr} • Creato: {dateStr} • Versione app: {info.AppVersion} • File totali: {info.TotalEntries}";

        void SetupChk(CheckBox chk, PackageCategories cat, string baseLabel)
        {
            bool has = info.AvailableCategories.HasFlag(cat) && info.CategoryFileCounts.TryGetValue(cat, out int cnt) && cnt > 0;
            chk.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            chk.IsChecked = has;
            if (has)
                chk.Content = $"{baseLabel} ({info.CategoryFileCounts[cat]} file)";
        }

        SetupChk(ImpChkSettings, PackageCategories.Settings, "Impostazioni, Shader, Bezel, Hardware & Controlli");
        SetupChk(ImpChkBios, PackageCategories.Bios, "File BIOS di sistema");
        SetupChk(ImpChkCores, PackageCategories.Cores, "Core di emulazione Libretro");
        SetupChk(ImpChkOverlays, PackageCategories.OverlaysAndBezels, "Bezel 4K & Overlay");
        SetupChk(ImpChkLibrary, PackageCategories.LibraryAndCovers, "Libreria, Collezioni, Copertine & Manuali");
        SetupChk(ImpChkSaves, PackageCategories.SavesAndMedia, "Salvataggi, Stati salvati & Screenshot");
        SetupChk(ImpChkRoms, PackageCategories.Roms, "ROM / Giochi (Game Library\\)");

        ImpRadioMerge.IsChecked = true;
        ImpProgressPanel.Visibility = Visibility.Collapsed;
    }

    private PackageCategories GetSelectedImportCategories()
    {
        PackageCategories c = PackageCategories.None;
        if (ImpChkSettings.Visibility == Visibility.Visible && ImpChkSettings.IsChecked == true) c |= PackageCategories.Settings;
        if (ImpChkBios.Visibility == Visibility.Visible && ImpChkBios.IsChecked == true) c |= PackageCategories.Bios;
        if (ImpChkCores.Visibility == Visibility.Visible && ImpChkCores.IsChecked == true) c |= PackageCategories.Cores;
        if (ImpChkOverlays.Visibility == Visibility.Visible && ImpChkOverlays.IsChecked == true) c |= PackageCategories.OverlaysAndBezels;
        if (ImpChkLibrary.Visibility == Visibility.Visible && ImpChkLibrary.IsChecked == true) c |= PackageCategories.LibraryAndCovers;
        if (ImpChkSaves.Visibility == Visibility.Visible && ImpChkSaves.IsChecked == true) c |= PackageCategories.SavesAndMedia;
        if (ImpChkRoms.Visibility == Visibility.Visible && ImpChkRoms.IsChecked == true) c |= PackageCategories.Roms;
        return c;
    }

    private async Task RunImportAsync()
    {
        if (_inspectedPackage == null) return;
        var selected = GetSelectedImportCategories();
        if (selected == PackageCategories.None)
        {
            MessageBox.Show(this, "Seleziona almeno una categoria da importare.", "Importazione", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var mode = ImpRadioOverwrite.IsChecked == true ? PackageImportMode.OverwriteAll : PackageImportMode.MergeSmart;
        if (mode == PackageImportMode.OverwriteAll)
        {
            var confirm = MessageBox.Show(this,
                "La modalità 'Sovrascrivi tutto' rimpiazzerà i file esistenti delle categorie selezionate (verrà comunque salvata una copia .bak di settings.json e library.json).\n\nVuoi continuare?",
                "Conferma ripristino completo", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
        }

        SetBusy(true, isExport: false);
        ImpProgressPanel.Visibility = Visibility.Visible;
        ImpProgressBar.Value = 0;
        ImpProgressPct.Text = "0%";
        ImpProgressLabel.Text = "Avvio estrazione...";

        _opCts = new CancellationTokenSource();
        var prog = new Progress<PackageProgress>(p =>
        {
            double pct = p.TotalFiles > 0 ? Math.Clamp(100.0 * p.ProcessedFiles / p.TotalFiles, 0, 100) : 100;
            ImpProgressBar.Value = pct;
            ImpProgressPct.Text = $"{pct:0}%";
            ImpProgressLabel.Text = $"({p.ProcessedFiles}/{p.TotalFiles}) {p.CurrentItem}";
        });

        try
        {
            var res = await LibraryBackupService.ImportPackageAsync(
                App.Library, App.Cores.CoresDirectory, _inspectedPackage.PackagePath, selected, mode, prog, _opCts.Token);

            ImportCompleted = true;
            string msg = $"• File importati: {res.FilesImported}\n" +
                         $"• File già presenti saltati: {res.FilesSkipped}";
            if (res.FilesFailed > 0)
                msg += $"\n• File non copiati (es. bloccati): {res.FilesFailed}";
            if (!string.IsNullOrEmpty(res.BackupFolderUsed))
                msg += $"\n• Backup sicurezza .bak salvato in Cache\\{Path.GetFileName(res.BackupFolderUsed)}";
            if (res.Warnings.Count > 0)
                msg += "\n\nNote:\n" + string.Join("\n", res.Warnings.Take(4));
            msg += "\n\nConsigliamo di riavviare OpenEmuWin per applicare subito tutte le impostazioni e la libreria aggiornata.";

            ImpDoneSummaryText.Text = msg;
            NavigateTo(WizardPage.ImportDone);
        }
        catch (OperationCanceledException)
        {
            ImpProgressLabel.Text = "Importazione annullata.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Errore durante l'importazione:\n{ex.Message}", "Errore Importazione", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, isExport: false);
        }
    }

    private void RestartApp_Click(object sender, RoutedEventArgs e)
    {
        RestartRequested = true;
        Close();
    }

    // ─── NAVIGATION & BUSY STATE ───────────────────────────────────────────────

    private void NavigateTo(WizardPage page)
    {
        _page = page;

        PanelHome.Visibility = page == WizardPage.Home ? Visibility.Visible : Visibility.Collapsed;
        PanelExportStep1.Visibility = page == WizardPage.ExportStep1 ? Visibility.Visible : Visibility.Collapsed;
        PanelExportStep2.Visibility = page == WizardPage.ExportStep2 ? Visibility.Visible : Visibility.Collapsed;
        PanelExportDone.Visibility = page == WizardPage.ExportDone ? Visibility.Visible : Visibility.Collapsed;
        PanelImportStep1.Visibility = page == WizardPage.ImportStep1 ? Visibility.Visible : Visibility.Collapsed;
        PanelImportStep2.Visibility = page == WizardPage.ImportStep2 ? Visibility.Visible : Visibility.Collapsed;
        PanelImportDone.Visibility = page == WizardPage.ImportDone ? Visibility.Visible : Visibility.Collapsed;

        StepBadgeBorder.Visibility = page == WizardPage.Home ? Visibility.Collapsed : Visibility.Visible;
        FooterBar.Visibility = (page is WizardPage.ExportDone or WizardPage.ImportDone) ? Visibility.Collapsed : Visibility.Visible;

        switch (page)
        {
            case WizardPage.Home:
                WizardTitleText.Text = "Migrazione & Backup Pacchetti";
                WizardSubtitleText.Text = "Esporta la tua configurazione per condividerla o creare un backup, oppure importa un pacchetto .oewpack / .zip.";
                BackBtn.Visibility = Visibility.Collapsed;
                NextActionBtn.Visibility = Visibility.Collapsed;
                break;

            case WizardPage.ExportStep1:
                WizardTitleText.Text = "Esporta Pacchetto — Scegli contenuti";
                WizardSubtitleText.Text = "Scegli un preset rapido o seleziona manualmente cosa includere nel pacchetto.";
                StepBadgeText.Text = "Passo 1 di 3";
                BackBtn.Visibility = Visibility.Visible;
                NextActionBtn.Visibility = Visibility.Visible;
                NextActionBtn.Content = "Avanti →";
                NextActionBtn.IsEnabled = GetSelectedExportCategories() != PackageCategories.None;
                break;

            case WizardPage.ExportStep2:
                WizardTitleText.Text = "Esporta Pacchetto — Destinazione";
                WizardSubtitleText.Text = "Verifica il riepilogo e scegli dove salvare il file .oewpack.";
                StepBadgeText.Text = "Passo 2 di 3";
                PrepareExportStep2();
                ExpProgressPanel.Visibility = Visibility.Collapsed;
                BackBtn.Visibility = Visibility.Visible;
                NextActionBtn.Visibility = Visibility.Visible;
                NextActionBtn.Content = "Avvia Esportazione";
                NextActionBtn.IsEnabled = true;
                break;

            case WizardPage.ExportDone:
                WizardTitleText.Text = "Esportazione completata";
                WizardSubtitleText.Text = "Il pacchetto è pronto per essere archiviato o condiviso.";
                StepBadgeText.Text = "Passo 3 di 3";
                break;

            case WizardPage.ImportStep1:
                WizardTitleText.Text = "Importa / Ripristina — Seleziona file";
                WizardSubtitleText.Text = "Trascina un pacchetto .oewpack o .zip nell'area sottostante o sceglilo dal disco.";
                StepBadgeText.Text = "Passo 1 di 3";
                ImpStep1StatusText.Text = "";
                BackBtn.Visibility = Visibility.Visible;
                NextActionBtn.Visibility = Visibility.Collapsed;
                break;

            case WizardPage.ImportStep2:
                WizardTitleText.Text = "Importa / Ripristina — Configura importazione";
                WizardSubtitleText.Text = "Scegli quali sezioni importare e se unire o sovrascrivere la configurazione attuale.";
                StepBadgeText.Text = "Passo 2 di 3";
                BackBtn.Visibility = Visibility.Visible;
                NextActionBtn.Visibility = Visibility.Visible;
                NextActionBtn.Content = "Avvia Importazione";
                NextActionBtn.IsEnabled = true;
                break;

            case WizardPage.ImportDone:
                WizardTitleText.Text = "Importazione completata";
                WizardSubtitleText.Text = "I file selezionati sono stati integrati nella tua installazione.";
                StepBadgeText.Text = "Passo 3 di 3";
                break;
        }
    }

    private void SetBusy(bool busy, bool isExport)
    {
        _isBusy = busy;
        BackBtn.IsEnabled = !busy;
        NextActionBtn.IsEnabled = !busy;
        FooterCloseBtn.IsEnabled = !busy;
        CancelOpBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        switch (_page)
        {
            case WizardPage.ExportStep1:
            case WizardPage.ImportStep1:
                NavigateTo(WizardPage.Home);
                break;
            case WizardPage.ExportStep2:
                NavigateTo(WizardPage.ExportStep1);
                break;
            case WizardPage.ImportStep2:
                NavigateTo(WizardPage.ImportStep1);
                break;
        }
    }

    private async void NextActionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        switch (_page)
        {
            case WizardPage.ExportStep1:
                NavigateTo(WizardPage.ExportStep2);
                break;
            case WizardPage.ExportStep2:
                await RunExportAsync();
                break;
            case WizardPage.ImportStep2:
                await RunImportAsync();
                break;
        }
    }

    private void CancelOpBtn_Click(object sender, RoutedEventArgs e) => _opCts?.Cancel();
    private void CloseWizard_Click(object sender, RoutedEventArgs e) => Close();
}
