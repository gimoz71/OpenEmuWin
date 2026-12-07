# Changelog

## [1.5.0] - 2026-12-07

### Aggiunto
- **Splash Screen trasparente all'avvio**: splash nativa Win32 scontornata (senza riquadro) con logo cromato **OpenEmuWin** e joystick inclinato che appare istantaneamente all'avvio e sfuma dolcemente al caricamento della finestra principale.
- **Navigazione interfaccia da Controller ("Modalità Arcade / TV")**:
  - Navigazione completa in `MainWindow`, `GameInfoWindow` e `CoverPickerWindow` con controller **XInput (Xbox)** e **USB DirectInput** (`D-Pad`/Stick con repeat, `LB`/`RB` cambio console/sezione, `A`/`Start` Avvia, `X` Scheda Gioco, `Y` Preferiti, `B` Indietro).
  - Evidenziazione ad alta visibilità sulla copertina selezionata: **alone luminoso azzurro**, bordo nitido e **scale-up animato con EaseOut**.
  - **Menu Rapido Controller in-game (`Select + Start` / `L3 + R3`)**: Riprendi, Salva stato rapido, Carica ultimo stato, Riavvia console, Esci alla libreria senza usare il mouse.
- **Core emulazione selezionabile per singolo gioco**: nuovo sottomenu contestuale *Core emulazione* in libreria (es. MAME 2003-Plus vs MAME Current vs FBNeo su Arcade) con fallback automatico sul core predefinito di sistema.
- **Rimappatura completa Analog Stick & C-Buttons (N64, GameCube, PSP, PSX)**: supporto rimappatura `LStick` e `RStick` su tastiera/gamepad USB/XInput nei diagrammi controller, con profilo predefinito calibrato per controller USB N64 a 13 tasti.
- **Risoluzione Vettori per singolo gioco + ricarica in-place**: selettore risoluzione vettoriale (da `1024×768` fino a `4K 2880×2160` + `Auto` capped a `1920×1440`) direttamente nel popup `Vec RGB` in-game con salvataggio/ripristino stato temporaneo nella stessa finestra/Fullscreen.
- **Overlay / Pellicole Schermo automatiche & separazione 2-layer dagli effetti Vector CRT**:
  - Ricerca e cache automatica overlay Vectrex (`Duimon` / `raphkoster`) e PNG personalizzati, con layer GPU dedicato sopra lo schermo, toggle istantaneo e slider Opacità nell'HUD.
  - **Separazione automatica a 2 livelli per gli overlay interni di MAME** (es. *Armor Attack*): i vettori puri su fondo nero ricevono **Beam Width**, **Glow/Bloom**, **Flickering**, **Persistenza Fosfori** e tinta fosforo, mentre l'overlay statico viene compositato in GPU **dopo** tutti gli effetti CRT (totalmente immune a distorsioni/flickering, con **vero switch ON/OFF nativo** dentro MAME tramite ricarica in-place e slider Opacità in tempo reale).
  - Il pulsante **Overlay** nell'HUD viene mostrato solo sui sistemi che contemplano overlay schermo (Vectrex, Odyssey², Arcade vettoriali o giochi con PNG personalizzato).
- **Motore Copertine potenziato, Selettore Online & Scheda Gioco arricchita**:
  - Indice e download diretti dalla CDN ufficiale `thumbnails.libretro.com` (eliminato il rate-limit GitHub API da 60 req/ora).
  - **Priorità regione copertine** configurabile in Preferenze (`Europa → USA → Giappone`, `USA → Europa → Giappone`, `Giappone → USA → Europa`).
  - Nuove fonti copertine: **GameTDB GameCube** (lettura automatica GameID 6 caratteri da header ISO/GCM), **SteamGridDB** (API key opzionale in Preferenze) e **Livello 6 Ricerca Web** (Wikimedia Commons + Bing Images).
  - Nuova finestra **Scegli copertina online…** (dal menu contestuale e dalla Scheda Gioco) con anteprime multi-sorgente, barra di ricerca libera e scelta file locale.
  - Pulsante **🖼 Copertine** nella toolbar libreria per l'aggiornamento batch di tutte le copertine mancanti con barra di avanzamento e annullamento.
  - **Scheda Gioco**: aggiunti **Cabinato** e **Marquee** Arcade nella galleria, pulsante **🖼 Imposta come copertina** nel Lightbox e accesso diretto al selettore copertina.

### Migliorato e Corretto
- **Vector CRT & MAME 2003-Plus**: disabilitato `mame2003-plus_vector_translucency` (eliminate le scie permanenti su *Asteroids Deluxe*), clamp black-floor (`4/255`), eliminati i blocchi `24×24` e le bande a dente di sega nel flickering, ottimizzata la persistenza fosfori a 32-bit con skip dei pixel neri, e verifica temporale a 20 frame per evitare falsi freeze sui vettoriali su fondo nero puro (es. *Star Wars*).
- **Controller N64**: ignorato il rumore degli assi hardware `Z/R` flottanti quando i C-Buttons sono mappati su pulsanti fisici; risolto il ritaglio del testo di stato nel diagramma controller.
- **Preferenze**: resi responsive a tutta larghezza i campi *Priorità regione copertine* e *SteamGridDB API Key*.

## [1.0.0] - 2026-12-01

### Aggiunto
- **16 console supportate** con download automatico dei core Libretro Windows x64: NES, SNES, Game Boy / Color, Game Boy Advance, Sega Genesis / Mega Drive, Sega Master System, Sega Game Gear, Nintendo DS, Sony PlayStation, Atari 2600, Intellivision, ColecoVision, Vectrex, Arcade (`MAME 2003-Plus`, `MAME Current`, `FinalBurn Neo`), Nintendo 64 e Sony PSP (`PPSSPP`).
- **Shim nativo C (`Native\LibretroShim.dll`)**: isolamento dei callback Libretro da CoreCLR (previene conflitti GC/fibers `libco` su N64/PPSSPP) e rendering hardware **OpenGL FBO offscreen via WGL** per Sony PSP.
- **Pipeline video WPF ad alte prestazioni**: anello triple-buffered `WriteableBitmap[3]` con `TryLock`, coalescing dei frame, pre-buffer audio e timing ad alta precisione (`timeBeginPeriod(1)`).
- **Filtri video per console e shader GPU (`ps_3_0`)**:
  - `CRT Trinitron` (predefinito per console TV CRT) e `CRT Arcade PVM` (predefinito per Arcade), ottimizzati a 3 tap.
  - `LCD Portatile` (predefinito per GB/GBA/Game Gear/NDS/PSP, anti-Moiré su PSP `960×544`).
  - `Vector CRT` (P4, Verde P31, Ambra, Nitido) con persistenza fosfori per Vectrex.
  - `Pixel Perfetto` e `Sharp Bilinear`.
- **Libreria in stile OpenEmu**:
  - Icona applicativa ufficiale OpenEmu, icone console e diagrammi interattivi dei controller ufficiali per tutte le 16 console.
  - Mensola copertine con proporzioni autentiche per ogni sistema (`BoxAspectRatio` + adattamento aspect ratio reale dell'immagine).
  - Risoluzione titoli tramite OpenVGDB / DAT No-Intro e download automatico box art da `libretro-thumbnails`.
  - Importazione intelligente ISO PS1 vs PSP (descrittore ISO-9660 `0x8000` / `0x9318` / `0x9310`), coppie `.ccd`/`.img`, archivi `.zip`/`.7z` con tracce `.cue`/`.bin` e supporto TATE (rotazione verticale Arcade).
  - Pulsante **↻ Scansiona** e barra di progressione nella sidebar con stato fasi, file corrente e annullamento (`✕`).
  - Stati salvati con anteprima, memoria batteria SRAM, screenshot, collezioni personalizzate, tastiera + XInput + joystick USB.
