using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenEmuWin.Models;

namespace OpenEmuWin.Views;

public partial class HardwareConfigWindow : Window
{
    public sealed record OptionChoice(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record OptionSpec(string Key, string Title, string Hint, List<OptionChoice> Choices, bool IsPrimary = false);

    private readonly ConsoleSystem _system;
    private readonly GameEntry? _game;
    private readonly bool _inGameRestart;
    private readonly Dictionary<string, ComboBox> _combos = new(StringComparer.OrdinalIgnoreCase);
    private bool _isUpdatingFilters;

    public bool Saved { get; private set; }

    public HardwareConfigWindow(ConsoleSystem system, GameEntry? game = null, bool inGameRestart = false)
    {
        InitializeComponent();
        _system = system;
        _game = game;
        _inGameRestart = inGameRestart;

        if (_game != null)
        {
            Title = $"Hardware — {_game.Title}";
            TitleText.Text = _game.Title;
            SubtitleText.Text = $"Override hardware per {_system.ShortName} (ha priorità sul default di sistema)";
            ResetBtn.Content = "Usa default sistema";
        }
        else
        {
            Title = $"Hardware — {_system.Name}";
            TitleText.Text = $"{_system.Name}";
            SubtitleText.Text = "Configurazione hardware predefinita per tutti i programmi del sistema";
            ResetBtn.Content = "Ripristina predefiniti";
        }

        if (_inGameRestart)
            SaveBtn.Content = "Salva e riavvia";

        BuildOptionsUi();
        ApplyCompatibilityFilters();
    }

    private static List<OptionSpec> GetSpecsForSystem(string systemId) => systemId switch
    {
        "amiga" => new List<OptionSpec>
        {
            new("puae_model", "Modello Amiga", "Seleziona modello base, chipset (OCS/ECS/AGA) e Kickstart", new()
            {
                new("", "Predefinito (Auto)"),
                new("A1000", "Amiga 1000 (OCS, KS 1.2, 512 KB Chip)"),
                new("A500OG", "Amiga 500 (OCS, KS 1.2, 512 KB Chip)"),
                new("A500", "Amiga 500 (OCS, KS 1.3, 512K Chip + 512K Slow)"),
                new("A500PLUS", "Amiga 500+ (ECS, KS 2.04, 1 MB Chip)"),
                new("A600", "Amiga 600 (ECS, KS 3.1, 2 MB Chip)"),
                new("A1200OG", "Amiga 1200 (AGA, KS 3.1, 2 MB Chip)"),
                new("A1200", "Amiga 1200 (AGA, KS 3.1, 2 MB Chip + 8 MB Fast)"),
                new("A4030", "Amiga 4000/030 (AGA, 2 MB Chip + 8 MB Fast)"),
                new("A4040", "Amiga 4000/040 (AGA, 2 MB Chip + 8 MB Fast)"),
            }, IsPrimary: true),
            new("puae_cpu_model", "Processore (CPU)", "Filtrato automaticamente in base al modello Amiga scelto", new()
            {
                new("", "Predefinito (Auto)"),
                new("68000", "Motorola 68000"),
                new("68010", "Motorola 68010"),
                new("68020", "Motorola 68020"),
                new("68030", "Motorola 68030"),
                new("68040", "Motorola 68040"),
                new("68060", "Motorola 68060"),
            }),
            new("puae_chipmem_size", "Chip RAM", "Memoria grafica/sonora condivisa (filtrata per chipset OCS/ECS/AGA)", new()
            {
                new("", "Predefinito (da modello)"),
                new("1", "512 KB (0.5 MB)"),
                new("2", "1 MB"),
                new("3", "1.5 MB"),
                new("4", "2 MB"),
            }),
            new("puae_bogomem_size", "Slow / Bogo RAM", "Espansione memoria trapdoor ($C00000 — solo modelli OCS/500)", new()
            {
                new("", "Predefinito (da modello)"),
                new("0", "Nessuna (0 KB)"),
                new("2", "512 KB"),
                new("4", "1 MB"),
                new("6", "1.5 MB"),
                new("7", "1.8 MB"),
            }),
            new("puae_fastmem_size", "Fast RAM (Zorro II)", "Espansione RAM veloce per giochi/app pesanti (es. Brilliance)", new()
            {
                new("", "Predefinito (da modello)"),
                new("0", "Nessuna (0 MB)"),
                new("1", "1 MB"),
                new("2", "2 MB"),
                new("4", "4 MB"),
                new("8", "8 MB"),
            }),
            new("puae_video_resolution", "Risoluzione Video", "Risoluzione orizzontale (SuperHires disponibile solo su ECS/AGA)", new()
            {
                new("", "Automatica (Hires)"),
                new("lores", "Low (320px — giochi standard)"),
                new("hires", "High (640px — Workbench / app)"),
                new("superhires", "Super-High (1280px — solo ECS / AGA)"),
            }),
            new("puae_video_vresolution", "Modalità Righe / Interlacciato", "Gestione delle modalità interlacciate (320×512, 640×512, 1280×512)", new()
            {
                new("", "Automatica (Double su Interlaced)"),
                new("single", "Single Line (stabile / senza flicker)"),
                new("double", "Double Line (Interlaced nitido / Workbench)"),
            }),
            new("puae_joyport_order", "Ordine Porte Joystick", "Scambia Porta 1 e Porta 2 se un gioco cerca il joystick sull'altra porta", new()
            {
                new("", "Predefinito (1234 — Standard)"),
                new("1234", "Standard (P1 → Porta Joystick, P2 → Porta Mouse)"),
                new("2143", "Invertito (scambia P1 e P2)"),
            }),
        },
        "dos" => new List<OptionSpec>
        {
            new("openemu_dos_machine", "Modello PC (DOS)", "Seleziona l'era del PC: imposta automaticamente CPU, limiti di RAM/clock e bezel", new()
            {
                new("", "Predefinito (Auto)"),
                new("xt", "IBM PC XT (8086 — ~4.77 MHz)"),
                new("at", "IBM PC AT (286 — ~8 MHz)"),
                new("386", "IBM PS/2 / PC 386 (SX / DX)"),
                new("486", "IBM PC 486 (DX / DX2)"),
                new("pentium", "IBM PC Pentium"),
            }, IsPrimary: true),
            new("dosbox_pure_memory_size", "Memoria RAM (XMS / EMS)", "Quantità di RAM compatibile con la macchina selezionata", new()
            {
                new("", "Predefinito (Auto)"),
                new("none", "Nessuna (solo 640 KB base)"),
                new("4", "4 MB"),
                new("8", "8 MB"),
                new("16", "16 MB"),
                new("24", "24 MB"),
                new("32", "32 MB"),
                new("64", "64 MB"),
                new("128", "128 MB"),
                new("256", "256 MB"),
            }),
            new("dosbox_pure_cycles", "Velocità / Cicli CPU", "Frequenza emulata compatibile con la macchina selezionata", new()
            {
                new("", "Predefinito (da macchina)"),
                new("315", "8086 / IBM PC XT (~4.77 MHz)"),
                new("1500", "286 / PC AT (~8 MHz)"),
                new("5000", "386 SX (~16 MHz)"),
                new("12000", "386 DX (~33 MHz)"),
                new("28000", "486 DX2 (~66 MHz)"),
                new("max", "Massima (Dynamic / Max)"),
            }),
        },
        "c64" => new List<OptionSpec>
        {
            new("vice_ram_expansion_unit", "Espansione RAM (REU)", "Commodore 1700/1750/1764 RAM Expansion Unit", new()
            {
                new("", "Predefinito (Nessuna)"),
                new("none", "Nessuna (64 KB base)"),
                new("128kB", "128 KB (1700)"),
                new("256kB", "256 KB (1764)"),
                new("512kB", "512 KB (1750)"),
                new("1024kB", "1 MB"),
                new("2048kB", "2 MB"),
                new("4096kB", "4 MB"),
                new("16384kB", "16 MB"),
            }),
            new("vice_sid_model", "Chip Audio SID", "Modello di sintetizzatore sonoro Commodore", new()
            {
                new("", "Predefinito (Core)"),
                new("6581", "MOS 6581 (C64 Originale)"),
                new("8580", "MOS 8580 (C64C)"),
                new("8580RD", "MOS 8580 + Digi Boost"),
            }),
        },
        "msx" => new List<OptionSpec>
        {
            new("bluemsx_msxtype", "Modello MSX", "Seleziona la generazione di macchina emulata da blueMSX", new()
            {
                new("", "Predefinito (Auto)"),
                new("MSX", "MSX (Standard 1983)"),
                new("MSX2", "MSX2 (Grafica avanzata V9938)"),
                new("MSX2+", "MSX2+ (Scrolling hardware V9958)"),
                new("MSXturboR", "MSX turboR (R800 16-bit)"),
            }, IsPrimary: true),
            new("bluemsx_vdp_synctype", "Standard Video VDP", "Frequenza di scansione video", new()
            {
                new("", "Predefinito (Auto)"),
                new("50Hz", "PAL (50 Hz — Europa)"),
                new("60Hz", "NTSC (60 Hz — Giappone / US)"),
            }),
        },
        "zxspectrum" => new List<OptionSpec>
        {
            new("fuse_machine", "Modello ZX Spectrum", "Seleziona modello, memoria (48K/128K) e lettore dischi (+3)", new()
            {
                new("", "Predefinito (Spectrum 128K)"),
                new("Spectrum 48K", "ZX Spectrum 48K (Originale)"),
                new("Spectrum 128K", "ZX Spectrum 128K (Audio AY)"),
                new("Spectrum +2", "ZX Spectrum +2 (Datacorder integrato)"),
                new("Spectrum +2A", "ZX Spectrum +2A"),
                new("Spectrum +3", "ZX Spectrum +3 (Floppy 3\" integrato)"),
                new("Pentagon 128K", "Pentagon 128K (Clone demos)"),
            }, IsPrimary: true),
            new("fuse_fast_load", "Caricamento rapido cassette", "Accelera il caricamento da file .tzx / .tap", new()
            {
                new("", "Predefinito (Attivo)"),
                new("enabled", "Attivo (Veloce)"),
                new("disabled", "Disattivo (Velocità reale nastro)"),
            }),
        },
        "atarist" => new List<OptionSpec>
        {
            new("hatari_machinetype", "Modello Atari ST / STE", "Seleziona l'architettura hardware di base", new()
            {
                new("", "Predefinito (Atari ST)"),
                new("st", "Atari ST (68000 @ 8 MHz)"),
                new("megast", "Atari Mega ST (68000 @ 8 MHz, Blitter)"),
                new("ste", "Atari STE (68000 @ 8 MHz, Blitter, Audio DMA)"),
                new("megaste", "Atari Mega STE (68000 @ 16 MHz, Blitter)"),
                new("tt", "Atari TT030 (68030 @ 32 MHz, TT-RAM)"),
                new("falcon", "Atari Falcon 030 (68030 @ 16 MHz, DSP)"),
            }, IsPrimary: true),
            new("hatari_memory_size", "ST-RAM (Memoria principale)", "Quantità di RAM principale del sistema", new()
            {
                new("", "Predefinito (1 MB)"),
                new("512", "512 KB (ST base)"),
                new("1024", "1 MB (1040ST / STE standard)"),
                new("2048", "2 MB"),
                new("2560", "2.5 MB"),
                new("4096", "4 MB (Max standard ST/STE)"),
                new("8192", "8 MB"),
                new("10240", "10 MB"),
                new("14336", "14 MB (Max TT / Falcon)"),
            }),
            new("hatari_ttram_size", "TT-RAM (Fast RAM)", "Memoria veloce aggiuntiva per TT030 / Falcon", new()
            {
                new("", "Predefinito (0 MB)"),
                new("0", "Nessuna (0 MB)"),
                new("4", "4 MB"),
                new("8", "8 MB"),
                new("16", "16 MB"),
                new("32", "32 MB"),
                new("64", "64 MB"),
                new("128", "128 MB"),
                new("256", "256 MB"),
            }),
            new("hatari_cpu_level", "Processore (CPU)", "Famiglia Motorola 680x0 emulata", new()
            {
                new("", "Predefinito (da modello)"),
                new("0", "Motorola 68000"),
                new("1", "Motorola 68010"),
                new("2", "Motorola 68020"),
                new("3", "Motorola 68030"),
                new("4", "Motorola 68040"),
                new("6", "Motorola 68060"),
            }),
            new("hatari_cpu_clock", "Frequenza CPU", "Velocità di clock del processore", new()
            {
                new("", "Predefinito (da modello)"),
                new("8", "8 MHz (Standard ST/STE)"),
                new("16", "16 MHz (Mega STE / Falcon)"),
                new("32", "32 MHz (TT030 / Turbo)"),
            }),
            new("hatari_blitter", "Chip Blitter (ST/STE)", "Accelerazione grafica hardware Blitter", new()
            {
                new("", "Predefinito (da modello)"),
                new("disabled", "Disattivo (ST originale)"),
                new("enabled", "Attivo (STE / Mega ST)"),
            }),
            new("hatari_monitor_type", "Tipo Monitor", "Uscita video Atari collegata", new()
            {
                new("", "Predefinito (RGB Colore)"),
                new("rgb", "RGB Colore (SC1224 / TV)"),
                new("mono", "Monocromatico Alta Ris. (SM124)"),
                new("vga", "VGA (TT / Falcon)"),
                new("tv", "TV Composito / RF"),
            }),
            new("hatari_fast_floppy", "Accesso Floppy veloce", "Accelera i tempi di lettura dei dischi .st / .msa", new()
            {
                new("", "Predefinito (Veloce)"),
                new("enabled", "Veloce (Turbo)"),
                new("disabled", "Reale (1x)"),
            }),
            new("hatari_drive_b_enable", "Secondo Drive Floppy (B:)", "Abilita il secondo lettore floppy", new()
            {
                new("", "Predefinito (Attivo)"),
                new("enabled", "Attivo"),
                new("disabled", "Disattivo (Solo Drive A:)"),
            }),
        },
        "amstradcpc" => new List<OptionSpec>
        {
            new("cap32_model", "Modello Amstrad CPC", "Seleziona modello con cassette (464) o floppy 3\" (6128)", new()
            {
                new("", "Predefinito (CPC 6128)"),
                new("464", "Amstrad CPC 464 (64 KB, Cassette)"),
                new("664", "Amstrad CPC 664 (64 KB, Floppy 3\")"),
                new("6128", "Amstrad CPC 6128 (128 KB, Floppy 3\")"),
                new("6128+", "Amstrad 6128 Plus (4096 colori)"),
            }, IsPrimary: true),
            new("cap32_ram", "Espansione RAM", "Memoria totale disponibile per il CPC", new()
            {
                new("", "Predefinito (da modello)"),
                new("64", "64 KB"),
                new("128", "128 KB"),
                new("256", "256 KB"),
                new("576", "576 KB (DK'tronics)"),
            }),
        },
        "apple2" => new List<OptionSpec>
        {
            new("applewin_machine", "Modello Apple II", "Apple //c attiva automaticamente il Monitor 9\" fosfori verdi e il bezel Snow White 4K dedicato", new()
            {
                new("", "Predefinito (Apple //e Enhanced 128K)"),
                new("Apple //c", "Apple //c (128 KB, 65C02 — Monitor 9\" Fosfori Verdi)"),
                new("Apple //e (enhanced)", "Apple //e Enhanced (128 KB, 65C02)"),
                new("Apple //e (original)", "Apple //e Originale (64/128 KB, 6502)"),
                new("Apple II Plus", "Apple II Plus (48/64 KB, 1979)"),
                new("Apple II (original)", "Apple II Originale (Integer BASIC, 1977)"),
            }, IsPrimary: true),
            new("applewin_video_mode", "Modalità Monitor Video", "Scegli tra monitor a colori composito/RGB o fosfori monocromatici", new()
            {
                new("", "Predefinito (Colore Composito)"),
                new("Color (Composite Idealized)", "Colore Composito (NTSC Nitido)"),
                new("Color (RGB Card/Monitor)", "Colore RGB Monitor"),
                new("Color (Composite Monitor)", "Colore Composito Classico"),
                new("Monochrome (Green)", "Monitor Fosfori Verdi (Apple Monitor ///)"),
                new("Monochrome (Amber)", "Monitor Fosfori Ambra"),
                new("Monochrome (White)", "Monitor Bianco & Nero"),
            }),
        },
        "apple2gs" => new List<OptionSpec>
        {
            new("openemu_apple2gs_model", "Revisione ROM Apple IIGS", "ROM03 (1989, 1 MB base) è la più compatibile con GS/OS e giochi recenti; ROM01 (1987) per vecchi titoli", new()
            {
                new("", "Predefinito (Apple IIGS ROM03 — Consigliata)"),
                new("apple2gs", "Apple IIGS ROM03 (1989 — 1 MB base)"),
                new("apple2gsr1", "Apple IIGS ROM01 (1987 — Woz Edition)"),
                new("apple2gsr0", "Apple IIGS ROM00 (1986 — Originale)"),
            }, IsPrimary: true),
            new("openemu_apple2gs_ram", "Espansione Memoria RAM", "4 MB o 8 MB consigliati per GS/OS e giochi con audio Ensoniq", new()
            {
                new("", "Predefinito (4 MB)"),
                new("1m", "1 MB"),
                new("4m", "4 MB (Consigliata)"),
                new("8m", "8 MB (Massima)"),
            }),
            new("openemu_apple2gs_bezel", "Stile Cornice Bezel 4K", "Scegli tra il monitor Apple IIGS standard o la Woz Limited Edition", new()
            {
                new("", "Predefinito (Apple IIGS Standard)"),
                new("standard", "Apple IIGS Standard (Duimon 4K)"),
                new("woz", "Apple IIGS Woz Limited Edition (Duimon 4K)"),
            }),
        },
        "vic20" => new List<OptionSpec>
        {
            new("vice_vic20_memory_expansions", "Espansione Memoria RAM", "Molti giochi VIC-20 richiedono espansioni specifiche (+3K, +8K, +16K)", new()
            {
                new("", "Predefinito (Nessuna — 5 KB base)"),
                new("none", "Base (5 KB — 3.5 KB liberi)"),
                new("3kB", "Espansione +3 KB"),
                new("8kB", "Espansione +8 KB"),
                new("16kB", "Espansione +16 KB"),
                new("24kB", "Espansione +24 KB"),
                new("35kB", "Espansione Massima (+35 KB)"),
            }, IsPrimary: true),
            new("vice_vic20_model", "Modello / Regione VIC-20", "Standard televisivo PAL (Europa) o NTSC (USA/Giappone)", new()
            {
                new("", "Predefinito (PAL)"),
                new("VIC20 PAL auto", "VIC-20 PAL (Europa, 50 Hz)"),
                new("VIC20 NTSC auto", "VIC-20 NTSC (USA, 60 Hz)"),
                new("VIC21", "VIC-21 / Super Expander"),
            }),
            new("vice_drive_true_emulation", "Emulazione Drive 1541 Reale (TDE)", "Disattiva per caricamenti rapidi sui dischi standard", new()
            {
                new("", "Predefinito (Attivo)"),
                new("enabled", "Attivo (Massima compatibilità)"),
                new("disabled", "Disattivo (Caricamento rapido)"),
            }),
        },
        "plus4" => new List<OptionSpec>
        {
            new("vice_plus4_model", "Modello Serie 264 (C16 / Plus/4)", "Scegli tra Commodore 16 (16 KB) o Plus/4 (64 KB) PAL/NTSC", new()
            {
                new("", "Predefinito (Plus/4 PAL 64 KB)"),
                new("PLUS4 PAL", "Commodore Plus/4 PAL (64 KB)"),
                new("PLUS4 NTSC", "Commodore Plus/4 NTSC (64 KB)"),
                new("C16 PAL", "Commodore 16 PAL (16 KB)"),
                new("C16 NTSC", "Commodore 16 NTSC (16 KB)"),
                new("V364 NTSC", "Commodore V364 Prototipo (64 KB)"),
            }, IsPrimary: true),
            new("vice_drive_true_emulation", "Emulazione Drive 1551/1541 Reale", "Disattiva per caricamenti più veloci", new()
            {
                new("", "Predefinito (Attivo)"),
                new("enabled", "Attivo (Massima compatibilità)"),
                new("disabled", "Disattivo (Caricamento rapido)"),
            }),
        },
        "atari800" => new List<OptionSpec>
        {
            new("atari800_system", "Modello Atari 8-bit", "Seleziona modello e RAM (800XL è il più compatibile, 130XE per giochi 128K)", new()
            {
                new("", "Predefinito (Atari 800XL — 64 KB)"),
                new("800XL (64K)", "Atari 800XL (64 KB)"),
                new("130XE (128K)", "Atari 130XE (128 KB)"),
                new("400/800 (OS B)", "Atari 400/800 (OS-B, 48 KB)"),
                new("320XE (Compy Shop)", "Atari 320XE (320 KB Compy Shop)"),
                new("320XE (Rambo)", "Atari 320XE (320 KB Rambo)"),
            }, IsPrimary: true),
            new("atari800_ntscpal", "Standard Video (PAL / NTSC)", "Frequenza di refresh 50 Hz (Europa) o 60 Hz (USA)", new()
            {
                new("", "Predefinito (NTSC)"),
                new("NTSC", "NTSC (60 Hz — USA)"),
                new("PAL", "PAL (50 Hz — Europa)"),
            }),
            new("atari800_internalbasic", "Atari BASIC Interno", "Disattiva (equivale a tenere premuto OPTION all'avvio) per molti giochi", new()
            {
                new("", "Predefinito (Attivo)"),
                new("enabled", "Attivo (Avvio con BASIC)"),
                new("disabled", "Disattivo (Boot diretto giochi / OPTION)"),
            }),
        },
        "x68000" => new List<OptionSpec>
        {
            new("px68k_cpuspeed", "Frequenza CPU (68000)", "10 MHz standard; 16 MHz equivale al modello X68000 XVI", new()
            {
                new("", "Predefinito (10 MHz — Standard)"),
                new("10Mhz", "10 MHz (X68000 Standard / ACE / Expert)"),
                new("16Mhz", "16 MHz (X68000 XVI)"),
                new("25Mhz", "25 MHz (Overclock / X68030)"),
                new("33Mhz (OC)", "33 MHz (Turbo)"),
            }, IsPrimary: true),
            new("px68k_ramsize", "Memoria RAM", "Espansione RAM di sistema (2 MB copre quasi tutto il catalogo)", new()
            {
                new("", "Predefinito (2 MB)"),
                new("1MB", "1 MB (Originale)"),
                new("2MB", "2 MB (Consigliata)"),
                new("4MB", "4 MB (Expert / Giochi pesanti)"),
                new("6MB", "6 MB"),
                new("8MB", "8 MB"),
                new("12MB", "12 MB (Massima)"),
            }),
        },
        _ => new List<OptionSpec>()
    };

    private void BuildOptionsUi()
    {
        PrimarySectionPanel.Children.Clear();
        SecondaryGrid.Children.Clear();
        _combos.Clear();

        var specs = GetSpecsForSystem(_system.Id);
        var currentMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Always start from system-level defaults so in-game HW reflects what is actually running!
        if (App.Library.Settings.SystemHardwareOptions.TryGetValue(_system.Id, out var sMap))
        {
            foreach (var kv in sMap) currentMap[kv.Key] = kv.Value;
        }
        bool hasGameOverride = false;
        if (_game != null && App.Library.Settings.GameHardwareOptions.TryGetValue(_game.Id, out var gMap) && gMap.Count > 0)
        {
            hasGameOverride = true;
            foreach (var kv in gMap) currentMap[kv.Key] = kv.Value;
        }
        if (_game != null)
        {
            SubtitleText.Text = hasGameOverride
                ? $"Override attivo per questo titolo ({_system.ShortName} — priorità sul default di sistema)"
                : $"Configurazione attiva ereditata dal default di {_system.ShortName} (salvando crei un override per questo titolo)";
        }

        // Backward compatibility: infer logical DOS machine profile from legacy raw dosbox_pure_cpu_type
        if (_system.Id == "amiga" &&
            currentMap.TryGetValue("openemu_amiga_machine", out string? amigaMachine) &&
            string.Equals(amigaMachine, "A1000", StringComparison.OrdinalIgnoreCase))
        {
            currentMap["puae_model"] = "A1000";
        }
        else if (_system.Id == "apple2" &&
            currentMap.TryGetValue("openemu_apple2_machine", out string? apple2Machine) &&
            string.Equals(apple2Machine, "iic", StringComparison.OrdinalIgnoreCase))
        {
            currentMap["applewin_machine"] = "Apple //c";
        }
        else if (_system.Id == "dos" && !currentMap.ContainsKey("openemu_dos_machine"))
        {
            currentMap.TryGetValue("dosbox_pure_cpu_type", out string? rawCpu);
            currentMap.TryGetValue("dosbox_pure_cycles", out string? rawCycles);
            string inferred = rawCpu?.ToLowerInvariant() switch
            {
                "386_slow" when rawCycles == "315" => "xt",
                "386_slow" when rawCycles == "1500" => "at",
                "386" or "386_slow" or "386_prefetch" => "386",
                "486_slow" => "486",
                "pentium_slow" => "pentium",
                _ => ""
            };
            if (!string.IsNullOrEmpty(inferred))
                currentMap["openemu_dos_machine"] = inferred;
        }

        var secondarySpecs = specs.Where(s => !s.IsPrimary).ToList();
        DetailsHeaderText.Visibility = secondarySpecs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PrimarySectionPanel.Visibility = specs.Any(s => s.IsPrimary) ? Visibility.Visible : Visibility.Collapsed;

        foreach (var spec in specs)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(spec.IsPrimary
                    ? Color.FromRgb(0x1B, 0x24, 0x36)
                    : Color.FromRgb(0x1E, 0x21, 0x2B)),
                BorderBrush = new SolidColorBrush(spec.IsPrimary
                    ? Color.FromRgb(0x3B, 0x6B, 0xB8)
                    : Color.FromRgb(0x2F, 0x34, 0x44)),
                BorderThickness = new Thickness(spec.IsPrimary ? 1.4 : 1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(13, 10, 13, 11),
                Margin = spec.IsPrimary
                    ? new Thickness(0)
                    : new Thickness(0, 0, 8, 8)
            };

            var stack = new StackPanel();
            if (spec.IsPrimary)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "MACCHINA DI BASE",
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x78, 0xB8, 0xFF)),
                    Margin = new Thickness(0, 0, 0, 3)
                });
            }

            stack.Children.Add(new TextBlock
            {
                Text = spec.Title,
                FontSize = spec.IsPrimary ? 14 : 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            });
            stack.Children.Add(new TextBlock
            {
                Text = spec.Hint,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0x9C, 0xAF)),
                Margin = new Thickness(0, 2, 0, 8),
                TextWrapping = TextWrapping.Wrap
            });

            var combo = new ComboBox
            {
                Height = spec.IsPrimary ? 32 : 29,
                FontSize = 12,
                Tag = spec.Choices,
                SelectedValuePath = nameof(OptionChoice.Value),
                ItemsSource = spec.Choices
            };

            string currentVal = currentMap.TryGetValue(spec.Key, out var v) ? v : "";
            combo.SelectedValue = spec.Choices.Any(c => string.Equals(c.Value, currentVal, StringComparison.OrdinalIgnoreCase))
                ? spec.Choices.First(c => string.Equals(c.Value, currentVal, StringComparison.OrdinalIgnoreCase)).Value
                : "";

            if (spec.Key is "puae_model" or "openemu_dos_machine" or "hatari_machinetype")
                combo.SelectionChanged += (_, _) => ApplyCompatibilityFilters();

            stack.Children.Add(combo);
            card.Child = stack;

            if (spec.IsPrimary)
                PrimarySectionPanel.Children.Add(card);
            else
                SecondaryGrid.Children.Add(card);

            _combos[spec.Key] = combo;
        }
    }

    private void ApplyCompatibilityFilters()
    {
        if (_isUpdatingFilters) return;
        _isUpdatingFilters = true;
        try
        {
            if (_system.Id == "amiga")
            {
                string model = _combos.TryGetValue("puae_model", out var mCb) ? (mCb.SelectedValue?.ToString() ?? "") : "";
                FilterCombo("puae_cpu_model", val => IsAmigaCpuCompatible(model, val));
                FilterCombo("puae_chipmem_size", val => IsAmigaChipMemCompatible(model, val));
                FilterCombo("puae_bogomem_size", val => IsAmigaBogoMemCompatible(model, val));
                FilterCombo("puae_video_resolution", val => IsAmigaVideoResCompatible(model, val));
            }
            else if (_system.Id == "dos")
            {
                string machine = _combos.TryGetValue("openemu_dos_machine", out var cCb) ? (cCb.SelectedValue?.ToString() ?? "") : "";
                FilterCombo("dosbox_pure_memory_size", val => IsDosRamCompatible(machine, val));
                FilterCombo("dosbox_pure_cycles", val => IsDosCyclesCompatible(machine, val));
            }
            else if (_system.Id == "atarist")
            {
                string model = _combos.TryGetValue("hatari_machinetype", out var mCb) ? (mCb.SelectedValue?.ToString() ?? "") : "";
                FilterCombo("hatari_memory_size", val => IsAtariStRamCompatible(model, val));
                FilterCombo("hatari_ttram_size", val => IsAtariTtRamCompatible(model, val));
                FilterCombo("hatari_cpu_level", val => IsAtariCpuCompatible(model, val));
                FilterCombo("hatari_cpu_clock", val => IsAtariClockCompatible(model, val));
                FilterCombo("hatari_blitter", val => IsAtariBlitterCompatible(model, val));
            }
        }
        finally
        {
            _isUpdatingFilters = false;
        }
    }

    private void FilterCombo(string key, Func<string, bool> predicate)
    {
        if (!_combos.TryGetValue(key, out var combo) || combo.Tag is not List<OptionChoice> allChoices)
            return;

        string prev = combo.SelectedValue?.ToString() ?? "";
        var filtered = allChoices.Where(c => string.IsNullOrEmpty(c.Value) || predicate(c.Value)).ToList();
        combo.ItemsSource = filtered;

        if (filtered.Any(c => string.Equals(c.Value, prev, StringComparison.OrdinalIgnoreCase)))
            combo.SelectedValue = prev;
        else
            combo.SelectedValue = "";
    }

    private static bool IsAmigaCpuCompatible(string model, string cpu) => model switch
    {
        "A1000" or "A500OG" or "A500" => cpu is "68000" or "68010",
        "A500PLUS" or "A600" => cpu is "68000" or "68010" or "68020",
        "A1200OG" or "A1200" => cpu is "68020" or "68030" or "68040" or "68060",
        "A4030" or "A4040" => cpu is "68030" or "68040" or "68060",
        _ => true
    };

    private static bool IsAtariStRamCompatible(string model, string ramKb) => model switch
    {
        "st" or "megast" or "ste" or "megaste" => ramKb is "512" or "1024" or "2048" or "2560" or "4096",
        "tt" or "falcon" => ramKb is "1024" or "2048" or "4096" or "8192" or "10240" or "14336",
        _ => true
    };

    private static bool IsAtariTtRamCompatible(string model, string ttRamMb) => model switch
    {
        "tt" or "falcon" => true,
        "st" or "megast" or "ste" or "megaste" => ttRamMb == "0",
        _ => true
    };

    private static bool IsAtariCpuCompatible(string model, string cpuLevel) => model switch
    {
        "st" or "megast" or "ste" => cpuLevel is "0" or "1",
        "megaste" => cpuLevel is "0" or "1" or "2",
        "tt" or "falcon" => cpuLevel is "3" or "4" or "6",
        _ => true
    };

    private static bool IsAtariClockCompatible(string model, string mhz) => model switch
    {
        "st" or "megast" or "ste" => mhz is "8" or "16",
        "megaste" => mhz is "8" or "16",
        "tt" or "falcon" => mhz is "16" or "32",
        _ => true
    };

    private static bool IsAtariBlitterCompatible(string model, string blitter) => model switch
    {
        "ste" or "megaste" => blitter == "enabled",
        "tt" or "falcon" => blitter == "disabled",
        _ => true
    };

    private static bool IsAmigaChipMemCompatible(string model, string chip) => model switch
    {
        "A1000" or "A500OG" or "A500" => chip is "1" or "2",               // OCS: 512 KB - 1 MB max
        "A500PLUS" or "A600" => chip is "2" or "3" or "4",      // ECS: 1 MB - 2 MB
        "A1200OG" or "A1200" or "A4030" or "A4040" => chip == "4", // AGA: 2 MB
        _ => true
    };

    private static bool IsAmigaBogoMemCompatible(string model, string bogo) => model switch
    {
        "A1200OG" or "A1200" or "A4030" or "A4040" or "A600" => bogo == "0", // Trapdoor Slow RAM non presente su A600/AGA
        _ => true
    };

    private static bool IsAmigaVideoResCompatible(string model, string res) => model switch
    {
        "A1000" or "A500OG" or "A500" => res is "lores" or "hires", // OCS: niente SuperHires 1280px
        _ => true                                                   // ECS / AGA: anche SuperHires
    };

    private static bool IsDosCyclesCompatible(string machine, string cycles)
    {
        if (string.IsNullOrEmpty(machine)) return true;
        return machine switch
        {
            "xt"      => cycles == "315",
            "at"      => cycles == "1500",
            "386"     => cycles is "5000" or "12000",
            "486"     => cycles is "28000" or "max",
            "pentium" => cycles == "max",
            _         => true
        };
    }

    private static bool IsDosRamCompatible(string machine, string ram)
    {
        if (machine == "xt") return ram == "none";
        if (!int.TryParse(ram, out int mb)) return true; // "none" o ""
        return machine switch
        {
            "at"  => mb <= 16,
            "386" => mb <= 32,
            "486" => mb <= 128,
            _     => true
        };
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, combo) in _combos)
        {
            string val = combo.SelectedValue?.ToString() ?? "";
            if (!string.IsNullOrEmpty(val))
                dict[key] = val;
        }

        if (_system.Id == "amiga" &&
            dict.TryGetValue("puae_model", out string? amigaSel) &&
            string.Equals(amigaSel, "A1000", StringComparison.OrdinalIgnoreCase))
        {
            dict["openemu_amiga_machine"] = "A1000";
            dict["puae_model"] = "A500OG";
        }
        else if (_system.Id == "apple2" &&
            dict.TryGetValue("applewin_machine", out string? apple2Sel) &&
            string.Equals(apple2Sel, "Apple //c", StringComparison.OrdinalIgnoreCase))
        {
            dict["openemu_apple2_machine"] = "iic";
            dict["applewin_machine"] = "Apple //e (enhanced)";
            if (!dict.ContainsKey("applewin_video_mode"))
                dict["applewin_video_mode"] = "Monochrome (Green)";
        }
        else if (_system.Id == "dos" && dict.TryGetValue("openemu_dos_machine", out string? dosMachine))
        {
            (string cpuType, string defaultCycles) = dosMachine switch
            {
                "xt"      => ("386_slow", "315"),
                "at"      => ("386_slow", "1500"),
                "386"     => ("386", "12000"),
                "486"     => ("486_slow", "28000"),
                "pentium" => ("pentium_slow", "max"),
                _         => ("", "")
            };
            if (!string.IsNullOrEmpty(cpuType))
                dict["dosbox_pure_cpu_type"] = cpuType;
            if (!dict.ContainsKey("dosbox_pure_cycles") && !string.IsNullOrEmpty(defaultCycles))
                dict["dosbox_pure_cycles"] = defaultCycles;
            if (dosMachine == "xt" && !dict.ContainsKey("dosbox_pure_memory_size"))
                dict["dosbox_pure_memory_size"] = "none";
        }

        if (_game != null)
        {
            if (dict.Count > 0)
                App.Library.Settings.GameHardwareOptions[_game.Id] = dict;
            else
                App.Library.Settings.GameHardwareOptions.Remove(_game.Id);
        }
        else
        {
            if (dict.Count > 0)
                App.Library.Settings.SystemHardwareOptions[_system.Id] = dict;
            else
                App.Library.Settings.SystemHardwareOptions.Remove(_system.Id);
        }

        App.Library.Save();
        Saved = true;
        DialogResult = true;
        Close();
    }

    private void ResetBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var combo in _combos.Values)
            combo.SelectedValue = "";
        ApplyCompatibilityFilters();
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
