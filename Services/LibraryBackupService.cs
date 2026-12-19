using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenEmuWin.Services;

public sealed record LibraryBackupResult(
    string ZipPath,
    int FilesArchived,
    int BatterySaveFiles,
    int SaveStateFiles,
    long ZipBytes);

/// <summary>
/// Creates a portable .zip backup containing settings.json, library.json,
/// Battery Saves, and Save States.
/// </summary>
public static class LibraryBackupService
{
    public static Task<LibraryBackupResult> CreateBackupZipAsync(
        LibraryService library,
        string destinationZipPath,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            library.Save();

            string tempZip = destinationZipPath + ".tmp";
            if (File.Exists(tempZip)) File.Delete(tempZip);

            int files = 0;
            int batterySaves = 0;
            int saveStates = 0;

            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                string settingsPath = Path.Combine(library.BaseDataDir, "settings.json");
                if (File.Exists(settingsPath))
                {
                    zip.CreateEntryFromFile(settingsPath, "settings.json", CompressionLevel.Optimal);
                    files++;
                }

                string libraryPath = Path.Combine(library.BaseDataDir, "library.json");
                if (File.Exists(libraryPath))
                {
                    zip.CreateEntryFromFile(libraryPath, "library.json", CompressionLevel.Optimal);
                    files++;
                }

                batterySaves = AddDirectoryToZip(zip, library.BatterySavesDir, "Battery Saves", ct);
                saveStates = AddDirectoryToZip(zip, library.SaveStatesDir, "Save States", ct);
                files += batterySaves + saveStates;

                var manifest = new
                {
                    app = "OpenEmuWin",
                    createdUtc = DateTime.UtcNow.ToString("O"),
                    games = library.Games.Count,
                    collections = library.Collections.Count,
                    batterySaveFiles = batterySaves,
                    saveStateFiles = saveStates,
                    filesArchived = files
                };
                var manifestEntry = zip.CreateEntry("backup_manifest.json", CompressionLevel.Optimal);
                using var writer = new StreamWriter(manifestEntry.Open());
                writer.Write(JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
                files++;
            }

            if (File.Exists(destinationZipPath))
                File.Delete(destinationZipPath);
            File.Move(tempZip, destinationZipPath);

            long bytes = new FileInfo(destinationZipPath).Length;
            return new LibraryBackupResult(destinationZipPath, files, batterySaves, saveStates, bytes);
        }, ct);
    }

    private static int AddDirectoryToZip(ZipArchive zip, string sourceDir, string entryPrefix, CancellationToken ct)
    {
        if (!Directory.Exists(sourceDir)) return 0;
        int count = 0;
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string rel = Path.GetRelativePath(sourceDir, file).Replace('\\', '/');
                zip.CreateEntryFromFile(file, $"{entryPrefix}/{rel}", CompressionLevel.Optimal);
                count++;
            }
            catch
            {
                // Skip locked or unreadable files without aborting the entire backup
            }
        }
        return count;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.1} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.2} MB";
        return $"{mb / 1024.0:0.2} GB";
    }
}
