using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

public record RomIdentity(
    List<string> Crc32Candidates,
    string? NoIntroName,
    string? Serial,
    string? EmbeddedTitle,
    byte[]? EmbeddedPngIcon);

/// <summary>
/// Identifies ROMs by exact CRC32 (No-Intro DATs), headerless NES CRC32,
/// NDS Game Code, and PSP ISO metadata / ICON0.PNG extraction.
/// </summary>
public class RomIdentifierService
{
    private readonly string _datsDir;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, Dictionary<string, string>> _datCache = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _datLocks = new();

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++)
            c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    public RomIdentifierService(string cacheDir, HttpClient http)
    {
        _datsDir = Path.Combine(cacheDir, "dats");
        Directory.CreateDirectory(_datsDir);
        _http = http;
    }

    public async Task EnsureDatLoadedAsync(ConsoleSystem system, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(system.NoIntroDatName)) return;
        if (_datCache.ContainsKey(system.Id)) return;

        var gate = _datLocks.GetOrAdd(system.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (_datCache.ContainsKey(system.Id)) return;

            string datFile = Path.Combine(_datsDir, $"{system.Id}.dat");
            bool needsDownload = !File.Exists(datFile) ||
                (DateTime.UtcNow - File.GetLastWriteTimeUtc(datFile)) > TimeSpan.FromDays(30);

            if (needsDownload)
            {
                string url = $"https://raw.githubusercontent.com/libretro/libretro-database/master/metadat/no-intro/{Uri.EscapeDataString(system.NoIntroDatName)}.dat";
                try
                {
                    using var resp = await _http.GetAsync(url, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        var text = await resp.Content.ReadAsStringAsync(ct);
                        if (text.Length > 500)
                            await File.WriteAllTextAsync(datFile, text, ct);
                    }
                }
                catch { }
            }

            if (File.Exists(datFile))
            {
                _datCache[system.Id] = ParseDatCrcMap(datFile);
            }
            else
            {
                _datCache[system.Id] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<RomIdentity> IdentifyAsync(GameEntry game, ConsoleSystem system, CancellationToken ct = default)
    {
        var crcs = new List<string>();
        string? serial = null;
        string? embeddedTitle = null;
        byte[]? iconPng = null;

        if (File.Exists(game.RomPath))
        {
            var fi = new FileInfo(game.RomPath);
            if (fi.Length <= 64 * 1024 * 1024)
            {
                string fullCrc = ComputeCrc32(game.RomPath, skipHeaderBytes: 0);
                crcs.Add(fullCrc);
                game.Crc32 = fullCrc;

                // iNES headered ROMs ("NES\x1A"): No-Intro & OpenVGDB index the headerless CRC32
                if (system.Id == "nes" && fi.Length > 16 && HasInesHeader(game.RomPath))
                {
                    crcs.Add(ComputeCrc32(game.RomPath, skipHeaderBytes: 16));
                }

                // N64 .v64 (byte-swapped) / .n64 (little-endian) -> also compute big-endian (.z64) CRC32
                if (system.Id == "n64")
                {
                    var z64Crc = TryComputeN64BigEndianCrc32(game.RomPath);
                    if (z64Crc != null && !crcs.Contains(z64Crc))
                        crcs.Add(z64Crc);
                }
            }
            else if (!string.IsNullOrWhiteSpace(game.Crc32) && game.Crc32 != "00000000")
            {
                crcs.Add(game.Crc32);
            }

            if (system.Id == "nds")
            {
                serial = ReadNdsSerial(game.RomPath);
            }
            else if (system.Id == "psp")
            {
                (serial, embeddedTitle, iconPng) = ReadPspIsoInfo(game.RomPath);
            }
            else if (system.Id == "gc")
            {
                (serial, embeddedTitle) = ReadGameCubeIsoInfo(game.RomPath);
            }
        }
        else if (!string.IsNullOrWhiteSpace(game.Crc32) && game.Crc32 != "00000000")
        {
            crcs.Add(game.Crc32);
        }

        string? noIntroName = null;
        await EnsureDatLoadedAsync(system, ct);
        if (_datCache.TryGetValue(system.Id, out var datMap))
        {
            foreach (var crc in crcs)
            {
                if (datMap.TryGetValue(crc, out var found))
                {
                    noIntroName = found;
                    break;
                }
            }
        }

        return new RomIdentity(crcs, noIntroName, serial, embeddedTitle, iconPng);
    }

    private static Dictionary<string, string> ParseDatCrcMap(string datFile)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? currentGameName = null;
        var nameRx = new Regex(@"^\s*name\s+""([^""]+)""", RegexOptions.Compiled);
        var crcRx = new Regex(@"\bcrc\s+([0-9A-Fa-f]{8})\b", RegexOptions.Compiled);

        foreach (var line in File.ReadLines(datFile))
        {
            if (line.StartsWith("game (", StringComparison.Ordinal) || line.StartsWith("\tname ", StringComparison.Ordinal) || line.StartsWith("  name ", StringComparison.Ordinal))
            {
                var m = nameRx.Match(line);
                if (m.Success)
                    currentGameName = m.Groups[1].Value;
            }

            if (currentGameName != null && line.Contains("crc", StringComparison.OrdinalIgnoreCase))
            {
                var cm = crcRx.Match(line);
                if (cm.Success)
                    map.TryAdd(cm.Groups[1].Value.ToUpperInvariant(), currentGameName);
            }
        }
        return map;
    }

    public static string ComputeCrc32(string filePath, int skipHeaderBytes = 0)
    {
        uint crc = 0xFFFFFFFF;
        using var fs = File.OpenRead(filePath);
        if (skipHeaderBytes > 0 && fs.Length > skipHeaderBytes)
            fs.Seek(skipHeaderBytes, SeekOrigin.Begin);

        byte[] buf = new byte[65536];
        int read;
        while ((read = fs.Read(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i < read; i++)
                crc = CrcTable[(crc ^ buf[i]) & 0xFF] ^ (crc >> 8);
        }
        return (~crc).ToString("X8");
    }

    private static bool HasInesHeader(string path)
    {
        using var fs = File.OpenRead(path);
        byte[] hdr = new byte[4];
        return fs.Read(hdr, 0, 4) == 4 && hdr[0] == 0x4E && hdr[1] == 0x45 && hdr[2] == 0x53 && hdr[3] == 0x1A;
    }

    private static string? TryComputeN64BigEndianCrc32(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            byte[] hdr = new byte[4];
            if (fs.Read(hdr, 0, 4) < 4) return null;

            // Already big-endian (.z64): 80 37 12 40
            if (hdr[0] == 0x80 && hdr[1] == 0x37) return null;

            bool byteSwap = hdr[0] == 0x37 && hdr[1] == 0x80; // .v64
            bool wordSwap = hdr[0] == 0x40 && hdr[1] == 0x12; // .n64 little-endian
            if (!byteSwap && !wordSwap) return null;

            fs.Seek(0, SeekOrigin.Begin);
            uint crc = 0xFFFFFFFF;
            byte[] buf = new byte[65536];
            int read;
            while ((read = fs.Read(buf, 0, buf.Length)) > 0)
            {
                if (byteSwap)
                {
                    for (int i = 0; i + 1 < read; i += 2)
                        (buf[i], buf[i + 1]) = (buf[i + 1], buf[i]);
                }
                else
                {
                    for (int i = 0; i + 3 < read; i += 4)
                    {
                        (buf[i], buf[i + 3]) = (buf[i + 3], buf[i]);
                        (buf[i + 1], buf[i + 2]) = (buf[i + 2], buf[i + 1]);
                    }
                }
                for (int i = 0; i < read; i++)
                    crc = CrcTable[(crc ^ buf[i]) & 0xFF] ^ (crc >> 8);
            }
            return (~crc).ToString("X8");
        }
        catch
        {
            return null;
        }
    }

    public static string? ReadNdsSerial(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            if (fs.Length < 0x14) return null;
            fs.Seek(0x0C, SeekOrigin.Begin);
            byte[] code = new byte[4];
            if (fs.Read(code, 0, 4) < 4) return null;
            string s = Encoding.ASCII.GetString(code).Trim('\0', ' ');
            return Regex.IsMatch(s, @"^[A-Z0-9]{4}$") ? s : null;
        }
        catch { return null; }
    }

    public static (string? serial, string? title, byte[]? iconPng) ReadPspIsoInfo(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            int scanLen = (int)Math.Min(fs.Length, 4 * 1024 * 1024);
            byte[] buf = new byte[scanLen];
            int totalRead = 0;
            while (totalRead < scanLen)
            {
                int r = fs.Read(buf, totalRead, scanLen - totalRead);
                if (r <= 0) break;
                totalRead += r;
            }

            // 1. Find UMD Disc ID (e.g. ULUS-10391 / ULES-00502) in PVD / UMD_DATA.BIN
            string ascii = Encoding.ASCII.GetString(buf, 0, totalRead);
            string? serial = null;
            var discMatch = Regex.Match(ascii, @"\b(U[LC][AEJKO][SM])-?(\d{5})\b");
            if (discMatch.Success)
                serial = $"{discMatch.Groups[1].Value}-{discMatch.Groups[2].Value}";

            // 2. Find PARAM.SFO (\0PSF) to extract clean game TITLE
            string? title = null;
            for (int i = 0; i <= totalRead - 24; i++)
            {
                if (buf[i] == 0x00 && buf[i + 1] == (byte)'P' && buf[i + 2] == (byte)'S' && buf[i + 3] == (byte)'F')
                {
                    title = ParseParamSfoTitle(buf, i, totalRead);
                    if (!string.IsNullOrWhiteSpace(title)) break;
                }
            }

            // 3. Find embedded ICON0.PNG (PNG header .. IEND) inside first 4 MB
            byte[]? icon = ExtractFirstValidPng(buf, totalRead);

            return (serial, title, icon);
        }
        catch
        {
            return (null, null, null);
        }
    }

    private static string? ParseParamSfoTitle(byte[] buf, int offset, int maxLen)
    {
        try
        {
            if (offset + 20 > maxLen) return null;
            uint keyTableStart = BitConverter.ToUInt32(buf, offset + 8);
            uint dataTableStart = BitConverter.ToUInt32(buf, offset + 12);
            uint entryCount = BitConverter.ToUInt32(buf, offset + 16);
            if (entryCount == 0 || entryCount > 128) return null;

            for (int e = 0; e < entryCount; e++)
            {
                int entryPos = offset + 20 + e * 16;
                if (entryPos + 16 > maxLen) break;

                ushort keyOff = BitConverter.ToUInt16(buf, entryPos);
                uint dataLen = BitConverter.ToUInt32(buf, entryPos + 8);
                uint dataOff = BitConverter.ToUInt32(buf, entryPos + 12);

                int kPos = offset + (int)keyTableStart + keyOff;
                if (kPos < 0 || kPos >= maxLen) continue;
                int kEnd = Array.IndexOf(buf, (byte)0, kPos, Math.Min(64, maxLen - kPos));
                if (kEnd < 0) continue;

                string key = Encoding.UTF8.GetString(buf, kPos, kEnd - kPos);
                if (key == "TITLE")
                {
                    int dPos = offset + (int)dataTableStart + (int)dataOff;
                    if (dPos >= 0 && dPos < maxLen)
                    {
                        int len = Math.Min((int)dataLen, maxLen - dPos);
                        string val = Encoding.UTF8.GetString(buf, dPos, len).TrimEnd('\0', ' ', '\r', '\n');
                        if (!string.IsNullOrWhiteSpace(val)) return val;
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static byte[]? ExtractFirstValidPng(byte[] buf, int totalRead)
    {
        // PNG signature: 89 50 4E 47 0D 0A 1A 0A
        for (int i = 0; i <= totalRead - 64; i++)
        {
            if (buf[i] == 0x89 && buf[i + 1] == 0x50 && buf[i + 2] == 0x4E && buf[i + 3] == 0x47 &&
                buf[i + 4] == 0x0D && buf[i + 5] == 0x0A && buf[i + 6] == 0x1A && buf[i + 7] == 0x0A)
            {
                // Look for IEND chunk (49 45 4E 44 AE 42 60 82) within 512 KB
                int searchEnd = Math.Min(totalRead - 8, i + 512 * 1024);
                for (int j = i + 24; j <= searchEnd; j++)
                {
                    if (buf[j] == 0x49 && buf[j + 1] == 0x45 && buf[j + 2] == 0x4E && buf[j + 3] == 0x44 &&
                        buf[j + 4] == 0xAE && buf[j + 5] == 0x42 && buf[j + 6] == 0x60 && buf[j + 7] == 0x82)
                    {
                        int pngLen = (j + 8) - i;
                        if (pngLen >= 1000 && pngLen <= 512 * 1024)
                        {
                            byte[] png = new byte[pngLen];
                            Buffer.BlockCopy(buf, i, png, 0, pngLen);
                            return png;
                        }
                        break;
                    }
                }
            }
        }
        return null;
    }

    private static (string? Serial, string? Title) ReadGameCubeIsoInfo(string romPath)
    {
        try
        {
            using var fs = File.OpenRead(romPath);
            byte[] header = new byte[0x80];
            if (fs.Read(header, 0, header.Length) < 0x40) return (null, null);

            // Standard GameCube disc magic word at offset 0x1C: C2 33 9F 3D
            bool isRawGc = header[0x1C] == 0xC2 && header[0x1D] == 0x33 &&
                           header[0x1E] == 0x9F && header[0x1F] == 0x3D;
            if (!isRawGc) return (null, null);

            string serial = System.Text.Encoding.ASCII.GetString(header, 0, 6).Trim('\0', ' ');
            if (serial.Length != 6 || !serial.All(c => char.IsLetterOrDigit(c)))
                serial = "";

            int titleEnd = Array.IndexOf(header, (byte)0, 0x20, 0x60);
            int titleLen = titleEnd > 0x20 ? titleEnd - 0x20 : 0x60;
            string title = System.Text.Encoding.ASCII.GetString(header, 0x20, titleLen).Trim();
            return (string.IsNullOrEmpty(serial) ? null : serial, string.IsNullOrWhiteSpace(title) ? null : title);
        }
        catch
        {
            return (null, null);
        }
    }
}
