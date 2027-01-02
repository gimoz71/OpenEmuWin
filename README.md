# OpenEmuWin

**OpenEmuWin** nasce con un'idea semplice: portare su Windows la stessa esperienza pulita, intuitiva e curata di [**OpenEmu** per macOS](https://github.com/OpenEmu/OpenEmu). Niente configurazioni complicate o cartelle sparse: trascini i tuoi giochi nella finestra, l'app li riconosce, scarica automaticamente le copertine e gli emulatori necessari, e tu puoi iniziare subito a giocare.

Puoi organizzare la tua collezione in **Griglia**, **Elenco** o nella vista **Scaffale** (in stile legno *Noce scuro* o moderno *Titanio & LED*), giocare a tutto schermo con cornici **CRT curve 4K** fedeli ai veri monitor e televisori dell'epoca, salvare la partita in qualsiasi momento e controllare l'interfaccia anche direttamente con il controller o uno stick arcade.

### Che cosa puoi giocare
OpenEmuWin riunisce sotto lo stesso tetto console domestiche, portatili, cabinati arcade e computer storici:

- **Console classiche**: Atari 2600 / 5200 / 7800, Odyssey² / Videopac+, Intellivision, ColecoVision, Vectrex, NES, Famicom Disk System, Super Nintendo, Nintendo 64, GameCube, SG-1000, Master System, Mega Drive / Genesis, Sega CD, Sega 32X, Saturn, PlayStation (PS1) e PC Engine / PC Engine CD / PC-FX.
- **Portatili**: Game Boy, Game Boy Color, Game Boy Advance, Game Gear, Nintendo DS, PlayStation Portable (PSP), Atari Lynx, Neo Geo Pocket, WonderSwan e Virtual Boy.
- **Sala giochi (Arcade)**: MAME e FinalBurn Neo, con cornici cabinato, shader CRT dedicati e supporto per giochi vettoriali e trackball/mouse.
- **Home Computer & Retro PC (14 piattaforme)**: Apple II / II+ / IIe / IIc (con bezel 4K Apple Monitor //c 9" fosfori verdi), Apple IIGS, Commodore Amiga (1000, 500, 500+, 600, 1200, 4000, CD32), Commodore 64, Commodore VIC-20, Commodore 16 / Plus/4, Atari 800 / XL / XE, Atari ST / STE, Sharp X68000, MS-DOS (PC XT / AT / 386 / 486 / Pentium), ScummVM, MSX / MSX2, ZX Spectrum e Amstrad CPC — con tastiera, mouse, cambio floppy e configurazione hardware per singolo programma.

### Perché usarlo
- **Plug & play e portatile**: basta un singolo eseguibile `OpenEmuWin.exe`. Salva tutto accanto a sé, così puoi portarti l'intera libreria anche su un SSD o una chiavetta USB.
- **Tutto si scarica da solo**: core di emulazione, copertine, descrizioni, bezel curvi e overlay si recuperano automaticamente la prima volta che servono.
- **Pensato sia per mouse sia per controller**: navighi comodamente con mouse/tastiera, controller Xbox o joystick arcade (anche a 1 o 2 tasti grazie alla combo integrata).

---

## Dettagli tecnici

### Funzionalità principali

- **46 sistemi tra Console, Arcade e Home Computer** (incluse **14 piattaforme Home Computer & Retro PC**) con scaricamento automatico dei core da `buildbot.libretro.com` al primo avvio (o da **Preferenze → Core**), **area Drag & Drop dedicata per l'installazione automatica dei BIOS** (con pulizia suffissi browser e controllo anti-HTML) e organizzazione portatile per sistema di `BIOS\`, `Saves\` e media.
- **Splash Screen trasparente all'avvio** e **Navigazione completa da Controller** (XInput / USB DirectInput) in libreria e con menu rapido in-game (`Select + Start` / `L3 + R3`).
- **Libreria visiva fedele a OpenEmu**:
  - Sidebar con tab paritari **`Console | Computer`**, filtro **"Solo popolati"** in alto e blocco **`LIBRERIA` + `COLLEZIONI`** sempre accessibile in basso.
  - Ordinamento rapido (`A → Z`, `Z → A`, `Sistema`, `Recenti`) in Vista Griglia e Elenco, virtualizzazione viewport-aware, `DecodePixelWidth` + cache LRU copertine.
  - Vista **Griglia** con zoom dinamico, **Elenco** e **Scaffale** (*Noce scuro* o *Titanio & LED*) con highlight animato della selezione e proporzioni reali delle copertine (inclusi placeholder fisici dedicati per floppy 3.5"/5.25", cassette e CD-ROM).
  - **RetroAchievements** integrati e **Wizard Migrazione & Backup (`.oewpack` / `.zip`)**: esportazione selettiva con preset *Condividi Setup* (sanitizzazione automatica credenziali/percorsi locali) e *Backup Completo* (Impostazioni, BIOS, Core, Bezel/Overlay, Libreria/Copertine, Salvataggi, ROM opzionali) + importazione guidata *Unisci (Merge intelligente)* o *Sovrascrivi* con backup `.bak` di sicurezza.
  - Riconoscimento giochi via OpenVGDB / database No-Intro, download automatico delle copertine da `libretro-thumbnails`, GameTDB, SteamGridDB e **selettore copertina online** multi-sorgente.
  - Importazione drag & drop, selettore file **+ Aggiungi ROM**, raggruppamento automatico set multi-disco in sottocartelle `.m3u`, scansione cartelle con barra live e supporto `.zip`/`.7z` + rilevamento ISO PS1 vs PSP.
- **Bezel Engine a 2 livelli, Riflesso Dinamico 2K & Overlay separati**:
  - Cornici realistiche per Arcade (`BezelProject` / layout MAME `.lay`), 46 sistemi `Duimon` / `TheNamec` / `Custom 4K` (inclusi *Amiga 4000*, *IBM PC 300GL* e *Apple Monitor //c 9" Snow White*) e fallback procedurale offline ad alta risoluzione (`DeviceBezelService`).
  - **Riflesso dinamico in tempo reale sulla plastica della cornice (`BezelReflectionEngine`)**: mappa di distanza euclidea, **edge-stopping automatico** sulle scanalature reali del PNG, highlight a filo del vetro CRT, boost nell'incavo degli angoli stile Denise, profili dedicati per famiglia (*Duimon / TheNamec / Custom / Arcade*) ed elaborazione parallela multi-core fino a **`Ultra 2K (2048p)`** (predefinito `30%`, regolabile live in Preferenze e HUD).
  - Rendering separato dell'area di gioco centrata (`GameViewportBox`) così i filtri CRT non vengono mai applicati ai bezel esterni; impostazioni dedicate in **Preferenze** (*Mostra cornici* / *Solo a schermo intero*) indipendenti dagli overlay sopra schermo (Vectrex, Odyssey², Vector Arcade, PNG custom).
- **Shader GPU dedicati (`ps_3_0`) & Effetti Tubo CRT / Visore LED**:
  - **TV CRT** (`CRT Trinitron`), **Antenna RF** (`CRT Antenna RF` con slider Sintonia/Neve/Ghosting), **Arcade** (`CRT Arcade PVM` Slot Mask + TATE), **Portatili LCD** (`LCD Portatile`), **Visore LED** (`LedVisor` 224p per Virtual Boy con micro-spaziatura e alone ottico rosso), **Sharp Bilinear**, **Bicubico HD** (`Catmull-Rom 16-tap` lineare anti-ringing per grafica 3D) e **Vettoriali** (`Vector CRT P4 / Verde / Ambra / Nitido`).
  - **Bloom / Glow fosfori & Riflesso vetro curvo CRT (`CrtScreenEffectsEngine`)**: predefiniti globali configurabili nella scheda unificata **Preferenze → Aspetto Video & Shader**, con personalizzazione per singolo gioco dall'HUD in-game e supporto **flickering interlacciato** reale.
- **Supporto completo Home Computer & Retro PC (14 sistemi)**:
  - **Tastiera PC Passthrough** (`Scroll Lock` o pulsante HUD) e **Mouse Desktop** con rilascio rapido `Ctrl + Alt`.
  - **Avvio senza disco** (BASIC, AmigaDOS/Workbench, MS-DOS, launcher ScummVM, Apple II/IIGS).
  - **Gestione Dischi ibrida Amiga (`DF0:–DF3:` + `HD0:`)** con cambio rapido a caldo (`⚡`) su `DF0:` e configurazione `.uae` automatica.
  - **LED Hardware di Sistema in tempo reale** (`PWR`, `DF0–DF3`, `HD`, `D8`, `TAPE`, `CD`, `DISK 1/2`, `FDD 0/1`) tramite `RETRO_ENVIRONMENT_GET_LED_INTERFACE`.
  - **Configurazione Hardware (`⚙ Hardware`)** gerarchica per sistema e per singolo programma con filtri di compatibilità automatici (Amiga, MS-DOS, Apple II/IIc, Apple IIGS, C64, VIC-20, C16/Plus/4, Atari 800/XL/XE, Atari ST/STE, Sharp X68000, MSX, ZX Spectrum, Amstrad CPC).
- **Controlli interattivi per console**: diagrammi ufficiali dei controller in **Preferenze → Controlli**, con rimappatura **Tastiera**, **XInput** e **Gamepad/Joystick USB** (inclusi Analog Stick e C-Buttons).
- **HUD di gioco**: Pausa, Reset, Salva/Carica stato con miniature, Screenshot PNG (raw o con effetti CRT/Overlay via `Shift + F12`), Avanzamento rapido `2.5x`, Cambio filtro rapido, Audio TV CRT selettivo, Tastiera/Mouse, Gestione Dischi, LED e Controllo volume.

---

## Sistemi supportati

| Sistema | Core Libretro predefinito | Estensioni | Filtro predefinito | Note / BIOS |
| :--- | :--- | :--- | :--- | :--- |
| **Nintendo (NES)** | Nestopia UE | `.nes`, `.unf`, `.unif`, `.fds` | CRT Trinitron | — |
| **Famicom Disk System** | Nestopia UE | `.fds` | CRT Trinitron | Richiesto `disksys.rom` in BIOS |
| **Super Nintendo (SNES)** | Snes9x | `.sfc`, `.smc`, `.swc`, `.fig` | CRT Trinitron | — |
| **Nintendo 64** | Mupen64Plus-Next | `.z64`, `.n64`, `.v64` | CRT Trinitron | Plugin software `angrylion` + `cxd4` |
| **Nintendo GameCube** | Dolphin | `.gcm`, `.iso`, `.rvz`, `.gcz`, `.ciso`, `.m3u` | Sharp Bilinear | Asset `Dolphin.zip` scaricati automaticamente |
| **Game Boy / Color** | Gambatte | `.gb`, `.gbc` | LCD Portatile | — |
| **Game Boy Advance** | mGBA | `.gba` | LCD Portatile | — |
| **Nintendo DS** | melonDS | `.nds` | LCD Portatile | — |
| **Virtual Boy** | Beetle VB | `.vb`, `.vboy`, `.bin` | Visore LED | Micro-griglia 224 LED + alone ottico rosso regolabile |
| **Sega SG-1000** | Genesis Plus GX | `.sg` | CRT Trinitron | — |
| **Sega Master System** | Genesis Plus GX | `.sms` | CRT Trinitron | — |
| **Sega Game Gear** | Genesis Plus GX | `.gg` | LCD Portatile | — |
| **Sega Genesis / Mega Drive** | Genesis Plus GX | `.md`, `.gen`, `.smd`, `.bin` | CRT Trinitron | — |
| **Sega CD / Mega CD** | Genesis Plus GX | `.cue`, `.chd`, `.iso`, `.m3u` | CRT Trinitron | Richiesti BIOS Mega CD (`bios_CD_U/E/J.bin`) in BIOS |
| **Sega 32X** | PicoDrive | `.32x` | CRT Trinitron | — |
| **Sega Saturn** | Beetle Saturn | `.cue`, `.ccd`, `.chd`, `.m3u` | CRT Trinitron | Richiesti BIOS Saturn (`sega_101.bin`, `mpr-17933.bin`) in BIOS |
| **Sony PlayStation (PS1)** | PCSX ReARMed | `.cue`, `.iso`, `.chd`, `.pbp`, `.m3u`, `.img`, `.ccd` | CRT Trinitron | BIOS PS1 opzionale (`scph5501.bin` / `scph5502.bin` in BIOS per massima compatibilità) |
| **Sony PSP** | PPSSPP | `.iso`, `.cso` | LCD Portatile | Rendering hardware OpenGL (`960×544`); asset `PPSSPP.zip` scaricati automaticamente |
| **TurboGrafx-16 / PC Engine** | Beetle PCE | `.pce`, `.sgx` | CRT Trinitron | — |
| **TurboGrafx-CD / PC Engine CD** | Beetle PCE | `.cue`, `.ccd`, `.chd`, `.m3u` | CRT Trinitron | Richiesto `syscard3.pce` in BIOS |
| **NEC PC-FX** | Beetle PC-FX | `.cue`, `.ccd`, `.chd`, `.m3u` | CRT Trinitron | Richiesto `pcfx.rom` in BIOS |
| **Atari 2600** | Stella | `.a26`, `.bin` | CRT Antenna RF | — |
| **Atari 5200** | a5200 | `.a52`, `.bin` | CRT Antenna RF | Richiesto `5200.rom` in BIOS |
| **Atari 7800** | ProSystem | `.a78` | CRT Antenna RF | — |
| **Atari Lynx** | Beetle Lynx | `.lnx` | LCD Portatile | Richiesto `lynxboot.img` in BIOS |
| **Odyssey² / Videopac+** | O2EM | `.o2`, `.bin` | CRT Antenna RF | Richiesto `o2rom.bin` in BIOS |
| **Intellivision** | FreeIntv | `.int`, `.bin`, `.rom` | CRT Antenna RF | Richiesti `exec.bin`, `grom.bin` in BIOS |
| **ColecoVision** | Gearcoleco | `.col`, `.cv`, `.rom`, `.bin` | CRT Antenna RF | Richiesto `colecovision.rom` in BIOS |
| **Vectrex** | VecX | `.vec`, `.gam`, `.bin` | Vector CRT P4 | Persistenza fosfori integrata |
| **NeoGeo Pocket** | Beetle NeoPop | `.ngp`, `.ngc` | LCD Portatile | — |
| **WonderSwan** | Beetle Cygne | `.ws`, `.wsc` | LCD Portatile | — |
| **Arcade** | MAME 2003-Plus *(anche MAME Current, FinalBurn Neo)* | `.zip`, `.7z` | CRT Arcade PVM | Eventuali parent/BIOS (es. `neogeo.zip`) nella cartella ROM o BIOS |

### Home Computer & Retro PC (14 sistemi)

| Sistema | Core Libretro predefinito | Estensioni | Filtro predefinito | Note / BIOS |
| :--- | :--- | :--- | :--- | :--- |
| **Apple II / II+ / IIe / IIc** | AppleWin | `.dsk`, `.do`, `.po`, `.nib`, `.woz`, `.2mg`, `.hdv`, `.m3u` | CRT Trinitron | Profilo **Apple //c** con Monitor 9" fosfori verdi e bezel 4K *Snow White* custom |
| **Apple IIGS** | MAME (Apple IIGS) | `.2mg`, `.woz`, `.hdv`, `.po`, `.dsk`, `.do`, `.dc42`, `.cmd`, `.m3u` | CRT Trinitron | Richiesto `apple2gs.zip` (MAME 0.28x) in `BIOS\apple2gs\`; mouse ADB e bezel *Woz Edition* |
| **Commodore Amiga** | PUAE | `.adf`, `.ipf`, `.dms`, `.hdf`, `.lha`, `.m3u`, `.uae` | CRT Trinitron | Kickstart ROM (`kick34005.A500`, `kick40068.A1200`, ecc.) in `BIOS\`; supporto `DF0:–DF3:` + `HD0:` |
| **Commodore 64** | VICE x64sc *(anche VICE x64)* | `.d64`, `.g64`, `.d81`, `.t64`, `.tap`, `.prg`, `.crt`, `.m3u` | CRT Trinitron | — |
| **Commodore VIC-20** | VICE xvic | `.prg`, `.d64`, `.g64`, `.t64`, `.tap`, `.crt`, `.20/.40/.60/.a0/.b0`, `.m3u` | CRT Trinitron | Espansioni RAM (`5K` – `+35K`) in `⚙ Hardware`, bezel 4K TheNamec |
| **Commodore 16 / Plus/4** | VICE xplus4 | `.prg`, `.d64`, `.g64`, `.t64`, `.tap`, `.crt`, `.p00`, `.m3u` | CRT Trinitron | Selezione C16 / Plus/4 PAL/NTSC in `⚙ Hardware`, bezel 4K TheNamec |
| **Atari 800 / XL / XE** | Atari800 | `.atr`, `.xfd`, `.xex`, `.car`, `.cas`, `.atx`, `.dcm`, `.m3u` | CRT Trinitron | Richiesti `atarixl.rom`, `ataribas.rom` in `BIOS\atari800\`; bezel 4K 800 / XE |
| **Atari ST / STE** | Hatari | `.st`, `.msa`, `.stx`, `.ipf`, `.m3u` | CRT Trinitron | BIOS `tos.img` (TOS 1.04 / 1.62 / 2.06 o EmuTOS) in `BIOS\` |
| **Sharp X68000** | PX68k | `.dim`, `.hdf`, `.hdm`, `.2hd`, `.xdf`, `.d88`, `.88d`, `.m3u` | CRT Trinitron | Richiesti `iplrom.dat`, `cgrom.dat` in `BIOS\x68000\keropi\`; mouse + CPU 10–33 MHz |
| **MS-DOS / Retro PC** | DOSBox Pure | `.zip`, `.dosz`, `.exe`, `.com`, `.bat`, `.iso`, `.cue`, `.img`, `.ima` | CRT Arcade PVM | Configurazione CPU/RAM e supporto mouse desktop |
| **ScummVM** | ScummVM | `.scummvm` | Sharp Bilinear | Motore avventure grafiche punta-e-clicca LucasArts/Sierra/Revolution |
| **MSX / MSX2** | blueMSX | `.rom`, `.mx1`, `.mx2`, `.dsk`, `.cas`, `.m3u` | CRT Trinitron | Risorse `blueMSX.zip` (`Machines/` + `Databases/`) scaricate automaticamente in `BIOS\` |
| **Sinclair ZX Spectrum** | FUSE | `.tzx`, `.tap`, `.z80`, `.sna`, `.trd`, `.dsk`, `.m3u` | CRT Trinitron | Selezione modello 48K / 128K / +2A / +3 |
| **Amstrad CPC** | Caprice32 | `.dsk`, `.cdt`, `.sna`, `.m3u` | CRT Trinitron | Selezione modello 464 / 664 / 6128 / 6128+ |

---

## Architettura del progetto

```text
OpenEmuWin/
├── Assets/                  # AppIcon.ico, Splash.png, icone sistemi, placeholder media e artwork controller
├── Controls/                # GameCanvasView (HUD, LED sistema, popup dischi, viewport WPF) e ControllerDiagramControl
├── Core/                    # LibretroHost, LibretroShimLoader, CoreManager, XInput/USB joystick readers
├── Models/                  # ConsoleSystem, GameEntry, SaveStateEntry, AppSettings
├── Native/                  # Shim C puro (LibretroShim.c / LibretroShim.dll) + FBO OpenGL offscreen + LED interface
├── Services/                # LibraryService, BoxArtService, BezelReflectionEngine, CrtScreenEffectsEngine, ConsoleInfoService, GameInfoService, OpenVgdbService, NoIntroDatService
├── Shaders/                 # Sorgenti HLSL (.fx) e shader compilati ps_3_0 (.ps)
├── Themes/                  # Tema scuro OpenEmu (OpenEmuTheme.xaml)
├── Views/                   # MainWindow, PreferencesWindow, MigrationWizardWindow, HardwareConfigWindow, GameInfoWindow, CoverPickerWindow, ConsoleInfoWindow
└── scripts/                 # build.ps1 per compilazione, shader, DLL nativa e pubblicazione
```

### Punti chiave tecnici
- **Isolamento callback nativi (`Native\LibretroShim.c`)**: i core che usano fiber `libco` (Mupen64Plus-Next, PPSSPP) non eseguono mai delegati .NET all'interno dello stack di una fiber, evitando conflitti con il GC di CoreCLR (`0x80131506`).
- **OpenGL FBO offscreen via WGL**: `LibretroShim.dll` gestisce `RETRO_ENVIRONMENT_SET_HW_RENDER` creando un contesto WGL offscreen dedicato con FBO per core hardware-accelerated come PPSSPP.
- **Ring-buffer video WPF a 4 slot**: `GameCanvasView` usa un anello di 4 `WriteableBitmap` con `TryLock(TimeSpan.Zero)` e coalescing dei frame combinato a `timeBeginPeriod(1)` per eliminare i blocchi del render thread WPF.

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

| Tasto / Combo | Azione |
| :--- | :--- |
| `F1` | Apri / chiudi la **scheda rapida controlli** del sistema attivo |
| `F2` | Apri il **Menu Configurazione MAME / Dip Switch** *(Arcade)* |
| `F3` | Attiva **Service / Test Mode** *(Arcade)* |
| `F5` | Salvataggio rapido (Quick Save) |
| `F7` | Caricamento ultimo stato (Quick Load) |
| `F8` | Cattura / rilascia il cursore per **Trackball / Mouse** *(Arcade)* |
| `F9` | Apri / chiudi **Gestione Dischi / Floppy** *(anche con Tastiera ON)* |
| `F11` / `Alt + Invio` | Schermo intero (attiva / disattiva) |
| `F12` / `Shift + F12` | Scatta screenshot (`Shift + F12` forza l'inclusione di shader CRT / Overlay) |
| `Ctrl + P` / `Pausa` | Metti in pausa / riprendi (`Spazio` riprende quando in pausa) |
| `Tab` *(tenuto premuto)* | Avanzamento rapido `2.5x` |
| `Scroll Lock` | Attiva / disattiva **Tastiera PC Passthrough** *(Home Computer)* |
| `Ctrl + Alt` | Rilascia il mouse desktop catturato dall'emulatore *(Home Computer)* |
| `Esc` | Chiudi popup / chiudi gioco |
| `Select + Start` / `L3 + R3` | Apri / chiudi il **Menu rapido in-game** *(Controller)* |

---

## Crediti e ringraziamenti

- [**OpenEmu (macOS)**](https://github.com/OpenEmu/OpenEmu) — progetto originale a cui OpenEmuWin si ispira per design, organizzazione della libreria ed esperienza utente. Un ringraziamento speciale al team e agli sviluppatori originali.
- [**Libretro / RetroArch Buildbot**](https://buildbot.libretro.com/) — core di emulazione e risorse ufficiali (Dolphin, PPSSPP, blueMSX, ecc.).
- [**Libretro Thumbnails**](https://github.com/libretro-thumbnails) — copertine box art scaricate automaticamente.
- [**Duimon RetroArch Overlays**](https://github.com/Duimon/Retroarch-Overlays) — bezel CRT curvi 4K per console, TV e home computer.
- [**TheNamec Mega Bezel Commodore Pack**](https://github.com/TheNamec/megabezel-commodore-pack) — bezel CRT curvi 4K per Commodore 64 Breadbin, Amiga 1000/600/1200 e CD32.
- [**MAME Realistic Bezel Artwork**](https://github.com/estefan3112/MAME-Realistic-Bezel-Artwork) — artwork e bezel cabinato arcade (`.lay` + PNG).

---

## Licenza

Distribuito sotto licenza **MIT** — vedi [LICENSE](LICENSE).
