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
            _ => "Predefinita"
        };

        string portableTarget = Path.Combine(StorageLocationService.ExecutableDir, StorageLocationService.DefaultPortableRelativePath);
        PortableResolvedText.Text = $"Cartella risultante: {portableTarget}";
        RestoreDefaultBtn.IsEnabled = loc.Mode != StorageLocationMode.Default;

        if (loc.Mode == StorageLocationMode.Portable)
            RadioChooseFolder.IsChecked = true;
        else
            RadioPortable.IsChecked = true;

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

    private void DestinationMode_Changed(object sender, RoutedEventArgs e)
    {
        if (ChooseFolderPanel == null) return;
        UpdateDestinationState();
    }

    private void UpdateDestinationState()
    {
        bool custom = RadioChooseFolder.IsChecked == true;
        ChooseFolderPanel.IsEnabled = custom;
        ChooseFolderPanel.Opacity = custom ? 1.0 : 0.45;
        PortablePreviewPanel.Opacity = custom ? 0.55 : 1.0;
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
            // Suggest placing inside an OpenEmuWin subfolder if the user picked an empty/root drive or general folder?
            // Keep exact folder picked when it's already named OpenEmuWin or contains files, or offer clean path as chosen.
            CustomFolderBox.Text = dlg.FolderName;
        }
    }

    private void RestoreDefault_Click(object sender, RoutedEventArgs e)
    {
        RadioChooseFolder.IsChecked = true;
        CustomFolderBox.Text = StorageLocationService.DefaultDataDir;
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
        if (RadioPortable.IsChecked == true)
        {
            targetMode = StorageLocationMode.Portable;
            targetDir = Path.Combine(StorageLocationService.ExecutableDir, StorageLocationService.DefaultPortableRelativePath);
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
        if (string.Equals(targetDir, currentDir, StringComparison.OrdinalIgnoreCase))
        {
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

        bool deleteSource = DeleteSourceCheck.IsChecked == true;
        string summary = targetMode == StorageLocationMode.Portable
            ? $"Modalità Portable (path relativo: .\\{StorageLocationService.DefaultPortableRelativePath})\n{targetDir}"
            : targetDir;

        var confirm = MessageBox.Show(this,
            $"Spostare tutti i file della libreria OpenEmuWin in:\n\n{summary}\n\n" +
            (deleteSource
                ? "I file nella vecchia posizione verranno eliminati solo dopo la verifica completa della copia."
                : "I file originali verranno mantenuti nella vecchia posizione come backup."),
            "Conferma spostamento libreria",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        await ExecuteMoveAsync(targetMode, targetDir, deleteSource);
    }

    private async Task ExecuteMoveAsync(StorageLocationMode targetMode, string targetDir, bool deleteSource)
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
            await App.Library.RelocateLibraryAsync(targetMode, targetDir, deleteSource, progress, ct);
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
        RadioChooseFolder.IsEnabled = !busy;
        RadioPortable.IsEnabled = !busy;
        ChooseFolderPanel.IsEnabled = !busy && RadioChooseFolder.IsChecked == true;
        DeleteSourceCheck.IsEnabled = !busy;
        StartMoveBtn.IsEnabled = !busy;
        RestoreDefaultBtn.IsEnabled = !busy && App.Library.Location.Mode != StorageLocationMode.Default;
        ProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelBtn.Content = busy ? "Interrompi" : "Annulla";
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
