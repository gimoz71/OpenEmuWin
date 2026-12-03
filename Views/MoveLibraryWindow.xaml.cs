using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using OpenEmuWin.Services;

namespace OpenEmuWin.Views;

public partial class MoveLibraryWindow : Window
{
    private bool _isMoving;
    private CancellationTokenSource? _moveCts;

    public bool LibraryRelocated { get; private set; }

    public MoveLibraryWindow()
    {
        InitializeComponent();
        LoadLocationInfo();
    }

    private void LoadLocationInfo()
    {
        var loc = App.Library.Location;
        CurrentPathText.Text = loc.Mode == StorageLocationMode.Portable
            ? $"{loc.DisplayPath}  ({loc.ResolvedPath})"
            : loc.ResolvedPath;

        CurrentModeBadge.Text = loc.Mode switch
        {
            StorageLocationMode.Portable => "Portable (path relativo)",
            StorageLocationMode.Custom => "Cartella personalizzata",
            _ => "Predefinita (AppData)"
        };

        string portableTarget = Path.Combine(StorageLocationService.ExecutableDir, StorageLocationService.DefaultPortableRelativePath);
        PortableResolvedText.Text = $"Cartella risultante: {portableTarget}";
        AppDataResolvedText.Text = $"Cartella risultante: {StorageLocationService.DefaultDataDir}";

        SwitchPortableBtn.Content = loc.Mode == StorageLocationMode.Portable ? "Portable (Attuale)" : "Portable";
        SwitchAppDataBtn.Content = loc.Mode == StorageLocationMode.Default ? "AppData (Attuale)" : "AppData (Predefinita)";
        SwitchCustomBtn.Content = loc.Mode == StorageLocationMode.Custom ? "Personalizzata (Attuale)" : "Cartella personalizzata";

        if (loc.Mode == StorageLocationMode.Portable)
        {
            SwitchPortableBtn.IsChecked = true;
        }
        else if (loc.Mode == StorageLocationMode.Default)
        {
            SwitchAppDataBtn.IsChecked = true;
        }
        else
        {
            CustomFolderBox.Text = loc.ResolvedPath;
            SwitchCustomBtn.IsChecked = true;
        }

        RefreshExternalRomsBanner();
        UpdateDestinationState();

        string baseDir = App.Library.BaseDataDir;
        _ = Task.Run(() => StorageLocationService.MeasureDirectory(baseDir)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully)
            {
                var (count, bytes) = t.Result;
                Dispatcher.BeginInvoke(() =>
                {
                    CurrentSizeText.Text = $"{count:N0} file nella libreria • {FormatBytes(bytes)}";
                });
            }
        });
    }

    private void RefreshExternalRomsBanner()
    {
        if (ExternalRomsPanel == null || ExternalRomsHeaderText == null || ConsolidateExternalCheck == null)
            return;

        var (consolidatable, missing) = App.Library.GetExternalGamesBreakdown();
        if (consolidatable > 0)
        {
            ExternalRomsPanel.Visibility = Visibility.Visible;
            ConsolidateExternalCheck.Visibility = Visibility.Visible;
            string baseMsg = consolidatable == 1
                ? "1 gioco punta ancora a una cartella ROM esterna"
                : $"{consolidatable} giochi puntano ancora a cartelle ROM esterne";
            ExternalRomsHeaderText.Text = missing > 0
                ? $"{baseMsg} ({missing} non trovati su disco)"
                : baseMsg;
        }
        else
        {
            ExternalRomsPanel.Visibility = Visibility.Collapsed;
            ConsolidateExternalCheck.IsChecked = false;
        }
    }

    private void DestinationMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        UpdateDestinationState();
    }

    private void CustomFolderBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        UpdateDestinationState();
    }

    private void UpdateDestinationState()
    {
        if (PortablePanel == null || DeleteSourceCheck == null || StartMoveBtn == null || SameLocationHintText == null || ExternalRomsPanel == null || ConsolidateExternalCheck == null)
            return;
        bool isPortable = SwitchPortableBtn.IsChecked == true;
        bool isAppData = SwitchAppDataBtn.IsChecked == true;
        bool isCustom = SwitchCustomBtn.IsChecked == true;

        PortablePanel.Visibility = isPortable ? Visibility.Visible : Visibility.Collapsed;
        AppDataPanel.Visibility = isAppData ? Visibility.Visible : Visibility.Collapsed;
        CustomPanel.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;

        string targetDir = "";
        if (isPortable)
            targetDir = StorageLocationService.NormalizeDirPath(Path.Combine(StorageLocationService.ExecutableDir, StorageLocationService.DefaultPortableRelativePath));
        else if (isAppData)
            targetDir = StorageLocationService.NormalizeDirPath(StorageLocationService.DefaultDataDir);
        else if (!string.IsNullOrWhiteSpace(CustomFolderBox.Text))
        {
            try { targetDir = StorageLocationService.NormalizeDirPath(CustomFolderBox.Text.Trim()); }
            catch { targetDir = ""; }
        }

        string currentDir = StorageLocationService.NormalizeDirPath(App.Library.BaseDataDir);
        bool sameLoc = !string.IsNullOrEmpty(targetDir) && string.Equals(targetDir, currentDir, StringComparison.OrdinalIgnoreCase);
        bool canConsolidateInPlace = sameLoc && ExternalRomsPanel.Visibility == Visibility.Visible && ConsolidateExternalCheck.IsChecked == true;

        DeleteSourceCheck.IsEnabled = !_isMoving && (!sameLoc || canConsolidateInPlace);

        if (canConsolidateInPlace)
        {
            SameLocationHintText.Text = "La libreria è già qui: verranno consolidate solo le ROM esterne.";
            SameLocationHintText.Visibility = Visibility.Visible;
            StartMoveBtn.Content = "Consolida ROM";
            StartMoveBtn.IsEnabled = !_isMoving;
        }
        else
        {
            SameLocationHintText.Text = "Questa modalità corrisponde già alla posizione attuale.";
            SameLocationHintText.Visibility = sameLoc ? Visibility.Visible : Visibility.Collapsed;
            StartMoveBtn.Content = "Sposta libreria";
            StartMoveBtn.IsEnabled = !_isMoving && !sameLoc;
        }
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Seleziona la nuova cartella per la libreria OpenEmuWin",
            InitialDirectory = Directory.Exists(CustomFolderBox.Text) ? CustomFolderBox.Text : App.Library.BaseDataDir
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            CustomFolderBox.Text = dlg.FolderName;
        }
    }

    private async void StartMove_Click(object sender, RoutedEventArgs e)
    {
        if (_isMoving) return;

        if (Application.Current?.MainWindow is MainWindow mw && (mw.IsGameRunning || mw.HasActiveGameWindows))
        {
            MessageBox.Show(this,
                "Chiudi tutte le finestre di gioco aperte prima di spostare la libreria.",
                "Sposta Libreria", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        StorageLocationMode targetMode;
        string targetDir;
        if (SwitchPortableBtn.IsChecked == true)
        {
            targetMode = StorageLocationMode.Portable;
            targetDir = StorageLocationService.NormalizeDirPath(Path.Combine(StorageLocationService.ExecutableDir, StorageLocationService.DefaultPortableRelativePath));
        }
        else if (SwitchAppDataBtn.IsChecked == true)
        {
            targetMode = StorageLocationMode.Default;
            targetDir = StorageLocationService.NormalizeDirPath(StorageLocationService.DefaultDataDir);
        }
        else
        {
            string raw = CustomFolderBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                MessageBox.Show(this, "Seleziona o inserisci una cartella di destinazione valida.",
                    "Sposta Libreria", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                targetDir = StorageLocationService.NormalizeDirPath(raw);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Percorso non valido:\n{ex.Message}",
                    "Sposta Libreria", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            targetMode = string.Equals(targetDir, StorageLocationService.NormalizeDirPath(StorageLocationService.DefaultDataDir), StringComparison.OrdinalIgnoreCase)
                ? StorageLocationMode.Default
                : StorageLocationMode.Custom;
        }

        string currentDir = StorageLocationService.NormalizeDirPath(App.Library.BaseDataDir);
        bool deleteSource = DeleteSourceCheck.IsChecked == true;
        bool consolidateExternal = ExternalRomsPanel.Visibility == Visibility.Visible && ConsolidateExternalCheck.IsChecked == true;

        if (string.Equals(targetDir, currentDir, StringComparison.OrdinalIgnoreCase))
        {
            if (consolidateExternal)
            {
                var (extCount, _) = App.Library.GetExternalGamesBreakdown();
                if (extCount == 0)
                {
                    RefreshExternalRomsBanner();
                    UpdateDestinationState();
                    return;
                }
                string verb = deleteSource ? "Spostare" : "Copiare";
                string afterNote = deleteSource
                    ? "I file originali nelle cartelle esterne verranno eliminati solo dopo la verifica completa della copia."
                    : "I file originali nelle cartelle esterne verranno mantenuti come backup.";
                var consConfirm = MessageBox.Show(this,
                    $"{verb} {(extCount == 1 ? "1 gioco esterno" : $"{extCount} giochi esterni")} dentro la libreria attuale?\n\n" +
                    $"Destinazione: {App.Library.RomsDir}\n\n{afterNote}",
                    "Consolida ROM nella libreria",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (consConfirm == MessageBoxResult.Yes)
                    await ExecuteConsolidateOnlyAsync(deleteSource);
                return;
            }

            MessageBox.Show(this, "La destinazione selezionata coincide già con la posizione attuale della libreria.",
                "Sposta Libreria", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (StorageLocationService.IsSubPathOf(targetDir, currentDir) ||
            StorageLocationService.IsSubPathOf(currentDir, targetDir))
        {
            MessageBox.Show(this,
                "La destinazione non può essere una sottocartella né la cartella padre diretta della posizione attuale.",
                "Sposta Libreria", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool destHasExistingLib = File.Exists(Path.Combine(targetDir, "library.json"));

        string summary = targetMode == StorageLocationMode.Portable
            ? $"Modalità Portable (path relativo: .\\{StorageLocationService.DefaultPortableRelativePath})\n{targetDir}"
            : targetDir;

        string extraNotes = "";
        if (consolidateExternal)
            extraNotes += deleteSource
                ? "\n• Le ROM esterne verranno spostate dentro Game Library (eliminate dalla vecchia posizione dopo la verifica)."
                : "\n• Le ROM esterne verranno copiate dentro Game Library mantenendo gli originali.";
        if (destHasExistingLib)
            extraNotes += "\n• Attenzione: nella destinazione esiste già una precedente libreria (i file omonimi verranno aggiornati).";

        var confirm = MessageBox.Show(this,
            $"Spostare tutti i file della libreria OpenEmuWin in:\n\n{summary}\n\n" +
            (deleteSource
                ? "I file nella vecchia posizione verranno eliminati solo dopo la verifica completa della copia."
                : "I file originali verranno mantenuti nella vecchia posizione come backup.") +
            extraNotes,
            "Conferma spostamento libreria",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        await ExecuteMoveAsync(targetMode, targetDir, deleteSource, consolidateExternal);
    }

    private async Task ExecuteConsolidateOnlyAsync(bool deleteSource)
    {
        _isMoving = true;
        _moveCts = new CancellationTokenSource();
        var ct = _moveCts.Token;

        SetUiBusy(true);
        var progress = new Progress<MoveLibraryProgress>(p =>
        {
            MovePhaseText.Text = p.Phase;
            MoveFileText.Text = string.IsNullOrEmpty(p.CurrentFile) ? "" : p.CurrentFile;
            double pct = p.TotalFiles > 0 ? Math.Clamp(p.FilesDone * 100.0 / p.TotalFiles, 0, 100) : 100;
            MoveProgressBar.Value = pct;
            MoveStatsText.Text = $"{pct:0}% • {p.FilesDone}/{p.TotalFiles} giochi ({FormatBytes(p.BytesDone)})";
        });

        try
        {
            var res = await App.Library.ConsolidateExternalRomsAsync(progress, ct, deleteSourceAfterVerify: deleteSource);
            LibraryRelocated = true;
            MoveProgressBar.Value = 100;
            MovePhaseText.Text = "Consolidamento completato!";
            MoveStatsText.Text = "100%";
            RefreshExternalRomsBanner();
            UpdateDestinationState();

            string msg = $"Consolidamento completato in:\n{App.Library.RomsDir}\n\n" +
                         $"• Giochi consolidati: {res.Copied} ({FormatBytes(res.BytesCopied)})" +
                         (deleteSource ? $"\n• File originali rimossi dopo verifica: {res.SourceFilesDeleted}" : "\n• File originali mantenuti come backup") +
                         (res.SkippedMissing > 0 ? $"\n• File non trovati su disco: {res.SkippedMissing}" : "") +
                         (res.Failed > 0 ? $"\n• Errori: {res.Failed}" : "");

            MessageBox.Show(this, msg, "Consolida ROM", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            MovePhaseText.Text = "Consolidamento annullato.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Errore durante il consolidamento:\n\n{ex.Message}",
                "Consolida ROM", MessageBoxButton.OK, MessageBoxImage.Error);
            MovePhaseText.Text = "Consolidamento non riuscito.";
        }
        finally
        {
            _isMoving = false;
            _moveCts?.Dispose();
            _moveCts = null;
            SetUiBusy(false);
        }
    }

    private async Task ExecuteMoveAsync(StorageLocationMode targetMode, string targetDir, bool deleteSource, bool consolidateExternal)
    {
        _isMoving = true;
        _moveCts = new CancellationTokenSource();
        var ct = _moveCts.Token;

        SetUiBusy(true);
        var progress = new Progress<MoveLibraryProgress>(p =>
        {
            MovePhaseText.Text = p.Phase;
            MoveFileText.Text = string.IsNullOrEmpty(p.CurrentFile) ? "" : p.CurrentFile;
            double pct = p.TotalBytes > 0
                ? Math.Clamp(p.BytesDone * 100.0 / p.TotalBytes, 0, 100)
                : (p.TotalFiles > 0 ? Math.Clamp(p.FilesDone * 100.0 / p.TotalFiles, 0, 100) : 100);
            MoveProgressBar.Value = pct;
            MoveStatsText.Text = $"{pct:0}% • {p.FilesDone}/{p.TotalFiles} file ({FormatBytes(p.BytesDone)} / {FormatBytes(p.TotalBytes)})";
        });

        try
        {
            await App.Library.RelocateLibraryAsync(targetMode, targetDir, deleteSource, progress, ct, consolidateExternal);
            LibraryRelocated = true;
            MoveProgressBar.Value = 100;
            MovePhaseText.Text = "Spostamento completato!";
            MoveStatsText.Text = "100%";

            string msg = targetMode == StorageLocationMode.Portable
                ? $"Libreria spostata in modalità Portable!\n\nPercorso relativo: .\\{StorageLocationService.DefaultPortableRelativePath}\nCartella: {App.Library.BaseDataDir}\nConfigurazione salvata in portable.json accanto all'eseguibile."
                : $"Libreria spostata con successo in:\n\n{App.Library.BaseDataDir}";

            MessageBox.Show(this, msg, "Sposta Libreria", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            MessageBox.Show(this,
                "Spostamento annullato. La libreria originale è rimasta intatta.",
                "Sposta Libreria", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"Errore durante lo spostamento della libreria:\n{ex.Message}\n\nLa libreria originale non è stata eliminata.",
                "Errore spostamento", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isMoving = false;
            _moveCts.Dispose();
            _moveCts = null;
            SetUiBusy(false);
        }
    }

    private void SetUiBusy(bool busy)
    {
        SwitchPortableBtn.IsEnabled = !busy;
        SwitchAppDataBtn.IsEnabled = !busy;
        SwitchCustomBtn.IsEnabled = !busy;
        CustomFolderBox.IsEnabled = !busy;
        BrowseFolderBtn.IsEnabled = !busy;
        ConsolidateExternalCheck.IsEnabled = !busy;
        DeleteSourceCheck.IsEnabled = !busy;
        StartMoveBtn.IsEnabled = !busy;
        ProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelBtn.Content = busy ? "Interrompi" : "Annulla";
        if (!busy)
        {
            RefreshExternalRomsBanner();
            UpdateDestinationState();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isMoving)
        {
            _moveCts?.Cancel();
            MovePhaseText.Text = "Annullamento in corso...";
            return;
        }
        DialogResult = LibraryRelocated;
        Close();
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_isMoving)
        {
            e.Cancel = true;
            _moveCts?.Cancel();
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";
        if (bytes >= 1024L * 1024)
            return $"{bytes / (1024.0 * 1024):0.0} MB";
        if (bytes >= 1024L)
            return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
    }
}
