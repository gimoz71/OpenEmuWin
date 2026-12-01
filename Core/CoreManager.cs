using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenEmuWin.Models;

namespace OpenEmuWin.Core;

public class CoreManager
{
    private static readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    public string CoresDirectory { get; private set; }

    public CoreManager(string baseDataDir)
    {
        CoresDirectory = Path.Combine(baseDataDir, "Cores");
        Directory.CreateDirectory(CoresDirectory);
        if (!_http.DefaultRequestHeaders.UserAgent.ToString().Contains("OpenEmuWin"))
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenEmuWin/1.0");
        }
    }

    public void RelocateTo(string baseDataDir)
    {
        CoresDirectory = Path.Combine(baseDataDir, "Cores");
        Directory.CreateDirectory(CoresDirectory);
    }

    public string GetCoreDllPath(ConsoleSystem system) =>
        GetCoreDllPath(system.GetEffectiveCore(null));

    public string GetCoreDllPath(EmulatorCoreInfo core) =>
        Path.Combine(CoresDirectory, core.DllName);

    public bool IsCoreInstalled(ConsoleSystem system) =>
        IsCoreInstalled(system.GetEffectiveCore(null));

    public bool IsCoreInstalled(EmulatorCoreInfo core) =>
        File.Exists(GetCoreDllPath(core));

    public Task<string> EnsureCoreInstalledAsync(
        ConsoleSystem system,
        IProgress<(double percent, string status)>? progress = null,
        CancellationToken ct = default) =>
        EnsureCoreInstalledAsync(system.GetEffectiveCore(null), progress, ct);

    public async Task<string> EnsureCoreInstalledAsync(
        EmulatorCoreInfo core,
        IProgress<(double percent, string status)>? progress = null,
        CancellationToken ct = default)
    {
        var dllPath = GetCoreDllPath(core);
        if (File.Exists(dllPath))
            return dllPath;

        return await DownloadCoreAsync(core, progress, ct);
    }

    public Task<string> DownloadCoreAsync(
        ConsoleSystem system,
        IProgress<(double percent, string status)>? progress = null,
        CancellationToken ct = default) =>
        DownloadCoreAsync(system.GetEffectiveCore(null), progress, ct);

    public async Task<string> DownloadCoreAsync(
        EmulatorCoreInfo core,
        IProgress<(double percent, string status)>? progress = null,
        CancellationToken ct = default)
    {
        var dllPath = GetCoreDllPath(core);
        var tempZip = Path.Combine(CoresDirectory, $"{core.DownloadFile}.tmp");

        progress?.Report((5, $"Download core {core.Name}..."));

        using var response = await _http.GetAsync(core.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using (var remoteStream = await response.Content.ReadAsStreamAsync(ct))
        await using (var fileStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
        {
            var buffer = new byte[81920];
            long readSoFar = 0;
            int bytesRead;
            while ((bytesRead = await remoteStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                readSoFar += bytesRead;
                if (totalBytes > 0)
                {
                    double pct = 5.0 + (readSoFar / (double)totalBytes) * 85.0;
                    string sizeText = totalBytes >= 1024 * 1024
                        ? $"{readSoFar / (1024.0 * 1024.0):0.0} MB / {totalBytes / (1024.0 * 1024.0):0.0} MB"
                        : $"{readSoFar / 1024} KB / {totalBytes / 1024} KB";
                    progress?.Report((pct, $"Download {core.Name} ({sizeText})..."));
                }
            }
        }

        progress?.Report((92, $"Estrazione {core.Name}..."));

        using (var archive = ZipFile.OpenRead(tempZip))
        {
            foreach (var entry in archive.Entries)
            {
                if (entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    entry.ExtractToFile(dllPath, overwrite: true);
                    break;
                }
            }
        }

        try { File.Delete(tempZip); } catch { }

        if (!File.Exists(dllPath))
            throw new FileNotFoundException($"DLL non trovata nell'archivio del core {core.Name}.");

        progress?.Report((100, $"{core.Name} pronto!"));
        return dllPath;
    }

    public bool AreCoreAssetsInstalled(ConsoleSystem system, string biosDir)
    {
        if (string.IsNullOrEmpty(system.CoreAssetsUrl) || string.IsNullOrEmpty(system.CoreAssetsCheckPath))
            return true;
        return File.Exists(Path.Combine(biosDir, system.CoreAssetsCheckPath));
    }

    public async Task EnsureCoreAssetsInstalledAsync(
        ConsoleSystem system,
        string biosDir,
        IProgress<(double percent, string status)>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(system.CoreAssetsUrl) || AreCoreAssetsInstalled(system, biosDir))
            return;

        Directory.CreateDirectory(biosDir);
        string tempZip = Path.Combine(biosDir, $"{system.Id}_assets.zip.tmp");
        progress?.Report((5, $"Download risorse di sistema {system.ShortName}..."));

        using (var response = await _http.GetAsync(system.CoreAssetsUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            var totalBytes = response.Content.Headers.ContentLength ?? -1L;
            await using var remoteStream = await response.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            var buffer = new byte[81920];
            long readSoFar = 0;
            int bytesRead;
            while ((bytesRead = await remoteStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                readSoFar += bytesRead;
                if (totalBytes > 0)
                {
                    double pct = 5.0 + (readSoFar / (double)totalBytes) * 80.0;
                    progress?.Report((pct, $"Download risorse {system.ShortName} ({readSoFar / (1024.0 * 1024.0):0.0} MB / {totalBytes / (1024.0 * 1024.0):0.0} MB)..."));
                }
            }
        }

        progress?.Report((90, $"Estrazione risorse {system.ShortName}..."));
        using (var archive = ZipFile.OpenRead(tempZip))
        {
            string expectedPrefix = Path.GetDirectoryName(system.CoreAssetsCheckPath ?? "")?.Replace('\\', '/') ?? "";
            bool hasPrefix = !string.IsNullOrEmpty(expectedPrefix) &&
                archive.Entries.Any(e => e.FullName.Replace('\\', '/').StartsWith(expectedPrefix + "/", StringComparison.OrdinalIgnoreCase));
            string extractRoot = hasPrefix || string.IsNullOrEmpty(expectedPrefix)
                ? biosDir
                : Path.Combine(biosDir, expectedPrefix);

            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                string dest = Path.GetFullPath(Path.Combine(extractRoot, rel));
                if (!dest.StartsWith(Path.GetFullPath(extractRoot), StringComparison.OrdinalIgnoreCase))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }
        }

        try { File.Delete(tempZip); } catch { }
        progress?.Report((100, $"Risorse {system.ShortName} pronte!"));
    }
}
