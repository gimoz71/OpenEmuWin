# OpenEmu for Windows (`OpenEmuWin`)

Libreria retro-gaming multi-console e frontend **Libretro** per Windows 10/11 (x64), costruito in **.NET 8 / WPF** con look & feel autentico ispirato a **OpenEmu**.

---

## Funzionalità principali

- **16 console e sistemi integrati** con scaricamento automatico dei core da `buildbot.libretro.com` al primo avvio (o da **Preferenze → Core**).
- **Libreria visiva fedele a OpenEmu**:
  - Vista griglia con zoom dinamico e proporzioni reali delle copertine (es. box verticali NES/PS1/PSP, orizzontali SNES/N64) + vista elenco.
  - Riconoscimento giochi via OpenVGDB / database No-Intro e download automatico delle copertine da `libretro-thumbnails`.
  - Importazione drag & drop, selettore file **+ Aggiungi ROM**, scansione cartelle all'avvio o manuale (**↻ Scansiona**) con **barra di progressione live** e pulsante di annullamento (`✕`).
  - Supporto archivi `.zip` e `.7z` (estrazione automatica ROM, tracce `.cue`/`.bin`/`.ccd`/`.img`, oppure caricamento diretto romset per Arcade/MAME) e rilevamento automatico **ISO PS1 vs PSP** tramite header ISO-9660.
- **Shader GPU dedicati (`ps_3_0`) configurabili per singola console**:
  - **TV CRT** (`CRT Trinitron`) predefinito per console domestiche CRT.
  - **Arcade** (`CRT Arcade PVM` con slot mask + curvatura) predefinito per Arcade, con rotazione verticale automatica (TATE).
  - **Portatili LCD** (`LCD Portatile` con matrice RGB subpixel anti-Moiré) predefinito per GB/GBC, GBA, Game Gear, NDS e Sony PSP.
  - **Vettoriali** (`Vector CRT P4 / Verde / Ambra / Nitido`) con persistenza dei fosfori per Vectrex.
- **Controlli interattivi per console**: diagrammi ufficiali dei controller OpenEmu in **Preferenze → Controlli**, con rimappatura **Tastiera**, **XInput** (Xbox/PlayStation) e **Gamepad/Joystick USB**.
- **HUD di gioco**: Pausa, Reset, Salva/Carica stato con miniature, Screenshot PNG, Avanzamento rapido `2.5x`, Cambio filtro rapido e Controllo volume.

---

## Sistemi supportati

| Sistema | Core Libretro predefinito | Estensioni | Filtro predefinito | Note / BIOS |
| :--- | :--- | :--- | :--- | :--- |
| **Nintendo (NES)** | Nestopia UE | `.nes`, `.unf`, `.unif`, `.fds` | CRT Trinitron | — |
| **Super Nintendo (SNES)** | Snes9x | `.sfc`, `.smc`, `.swc`, `.fig` | CRT Trinitron | — |
| **Game Boy Advance** | mGBA | `.gba` | LCD Portatile | — |
| **Game Boy / Color** | Gambatte | `.gb`, `.gbc` | LCD Portatile | — |
| **Sega Genesis / Mega Drive** | Genesis Plus GX | `.md`, `.gen`, `.smd`, `.bin` | CRT Trinitron | — |
| **Sega Master System** | Genesis Plus GX | `.sms` | CRT Trinitron | — |
| **Sega Game Gear** | Genesis Plus GX | `.gg` | LCD Portatile | — |
| **Nintendo DS** | melonDS | `.nds` | LCD Portatile | — |
| **Sony PlayStation (PS1)** | PCSX ReARMed | `.cue`, `.iso`, `.chd`, `.pbp`, `.m3u`, `.img`, `.ccd` | CRT Trinitron | BIOS PS1 opzionale (`scph5501.bin` / `scph5502.bin` in BIOS per massima compatibilità) |
| **Atari 2600** | Stella | `.a26`, `.bin` | CRT Trinitron | — |
| **Intellivision** | FreeIntv | `.int`, `.bin`, `.rom` | CRT Trinitron | Richiesti `exec.bin`, `grom.bin` in BIOS |
| **ColecoVision** | Gearcoleco | `.col`, `.cv`, `.rom`, `.bin` | CRT Trinitron | Richiesto `colecovision.rom` in BIOS |
| **Vectrex** | VecX | `.vec`, `.gam`, `.bin` | Vector CRT P4 | Persistenza fosfori integrata |
| **Arcade** | MAME 2003-Plus *(anche MAME Current, FinalBurn Neo)* | `.zip`, `.7z` | CRT Arcade PVM | Eventuali parent/BIOS (es. `neogeo.zip`) nella cartella ROM o BIOS |
| **Nintendo 64** | Mupen64Plus-Next | `.z64`, `.n64`, `.v64` | CRT Trinitron | Plugin software `angrylion` + `cxd4` |
| **Sony PSP** | PPSSPP | `.iso`, `.cso` | LCD Portatile | Rendering hardware OpenGL (`960×544`); asset `PPSSPP.zip` scaricati automaticamente |

---

## Architettura del progetto

```text
OpenEmuWin/
├── Assets/                  # AppIcon.ico ufficiale OpenEmu, icone console e artwork controller
├── Controls/                # GameCanvasView (HUD + viewport WPF triple-buffered) e ControllerDiagramControl
├── Core/                    # LibretroHost, LibretroShimLoader, CoreManager, XInput/USB joystick readers
├── Models/                  # ConsoleSystem (16 sistemi), GameEntry, SaveStateEntry, AppSettings
├── Native/                  # Shim C puro (LibretroShim.c / LibretroShim.dll) + FBO OpenGL offscreen via WGL
├── Services/                # LibraryService, BoxArtService, OpenVgdbService, NoIntroDatService
├── Shaders/                 # Sorgenti HLSL (.fx) e shader compilati ps_3_0 (.ps)
├── Themes/                  # Tema scuro OpenEmu (OpenEmuTheme.xaml)
├── Views/                   # MainWindow e PreferencesWindow
└── scripts/                 # build.ps1 per compilazione, shader, DLL nativa e pubblicazione
```

### Punti chiave tecnici
- **Isolamento callback nativi (`Native\LibretroShim.c`)**: i core che usano fiber `libco` (Mupen64Plus-Next, PPSSPP) non eseguono mai delegati .NET all'interno dello stack di una fiber, evitando conflitti con il GC di CoreCLR (`0x80131506`).
- **OpenGL FBO offscreen via WGL**: `LibretroShim.dll` gestisce `RETRO_ENVIRONMENT_SET_HW_RENDER` creando un contesto WGL offscreen dedicato con FBO per core hardware-accelerated come PPSSPP.
- **Triple-buffering WPF**: `GameCanvasView` usa un anello di 3 `WriteableBitmap` con `TryLock(TimeSpan.Zero)` e coalescing dei frame combinato a `timeBeginPeriod(1)` per eliminare i blocchi del render thread WPF.

---

## Requisiti e Compilazione

- **Runtime / SDK**: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (target `net8.0-windows`, `x64`).
- *(Opzionale)* **Windows 10/11 SDK** (`fxc.exe`) solo se modifichi gli shader `Shaders\*.fx`.
- *(Opzionale)* **Visual Studio / MSVC Build Tools** solo se modifichi `Native\LibretroShim.c`.

### Comandi rapidi

```powershell
# Compilazione Debug o Release (usa Native\LibretroShim.dll e Shaders\*.ps inclusi nel repo)
dotnet build OpenEmuWin.sln -c Release

# Oppure tramite script completo:
.\scripts\build.ps1                     # Build Release
.\scripts\build.ps1 -Publish            # Build + pubblicazione standalone single-file in publish\OpenEmuWin.exe
.\scripts\build.ps1 -RebuildShaders     # Ricompila Shaders\*.fx -> *.ps con fxc.exe
.\scripts\build.ps1 -RebuildNative      # Ricompila Native\LibretroShim.c -> LibretroShim.dll con cl.exe
```

---

## Scorciatoie in gioco

| Tasto | Azione |
| :--- | :--- |
| `F5` | Salvataggio rapido (Quick Save) |
| `F7` | Caricamento ultimo stato (Quick Load) |
| `F11` | Schermo intero (attiva / disattiva) |
| `F12` | Scatta screenshot |
| `Ctrl+P` / `Pausa` | Metti in pausa / riprendi (`Spazio` riprende quando in pausa) |
| `Tab` *(tenuto premuto)* | Avanzamento rapido `2.5x` |
| `Esc` | Chiudi popup / esci da schermo intero / chiudi gioco |

---

## Licenza

Distribuito sotto licenza **MIT** — vedi [LICENSE](LICENSE).
