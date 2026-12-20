# Changelog

## [1.9.1] - 2026-12-20

### Aggiunto
- **Bezel automatici per modello hardware sugli home computer & retro PC** (`OverlayService`, `GameCanvasView`):
  - **Commodore Amiga**: A500/A500+ (*Duimon*), **A600 / A1200 / CD32** (*TheNamec 4K*), e nuovo bezel custom 4K **Amiga 4000/040** (`amiga_a4000.png`) per `A4030`/`A4040`.
  - **MS-DOS / Retro PC**: selezione guidata esclusivamente da **`Tipo CPU`** — fino a `386` usa il bezel **PS/2** (`DOSBox_Monitor`), da **`486` / `Pentium`** usa il nuovo bezel custom 4K **IBM PC 300GL** (`dos_300gl.png`).
  - **MSX**: separati **MSX1** (`Logo/MSX/MSX.png`) e **MSX2 / MSX2+ / Turbo-R** (`Logo/MSX2/MSX2.png`).
  - **ZX Spectrum**: 48K/128K vs **+2 / +2A** vs **+3**.
  - **Amstrad CPC**: **464** vs **6128**.
  - **Commodore 64**: invariato (automatico per anno: 1982–1985 *Biscottone* vs 1986+ *C64C*).
- **Menu *Velocità / Cicli CPU* dinamico per MS-DOS** (`HardwareConfigWindow`): filtra automaticamente i cicli disponibili in base al `Tipo CPU` selezionato e chiarisce il ruolo di `386 (Compatibile)` per `8086 / 286`.

### Corretto
- **Fix chiusura/riavvio core OpenGL (GameCube / Dolphin, N64, PSP, Dreamcast)** (`LibretroHost.CleanupCoreResources`): esegue `retro_unload_game()` e `retro_deinit()` **prima** di `HwDestroy()`, evitando blocchi di 4s e la necessità di riavviare l'app tra una partita GameCube e l'altra.
- **Fix arcade Midway MCR (`Tron` e compatibili)** (`LibretroHost`, `GameCanvasView`): limitato il frame rate a `30.06 Hz` su `MAME (libretro)` quando il core dichiara erroneamente `60 Hz`, mantenendo il pieno supporto al mouse/paddle.
- **Fix scanline CRT su arcade verticali 2×/3×** (`CrtArcade`, `CrtLottes`, `CrtRfAntenna`): corretta la gestione di risoluzioni verticali duplicate/triplicate (es. *Frogger* `224×768`).
- **FBNeo & menu core** (`GameCanvasView`, `ConsoleSystem`, `MainWindow`): forzato `fbneo-diagnostic-input = "Hold Start"`, rinominato `MAME (Current)` in **`MAME (libretro)`** e aggiunta la spunta **`✓`** esplicita sul core attivo.

## [1.9.0] - 2026-12-20

### Aggiunto
- **Nuova vista dedicata "Scaffale"** (`ElasticGridPanel`, `ShelfPlaqueBorder`, `MainWindow`):
  - Mensole disegnate direttamente in `ElasticGridPanel.OnRender` usando le coordinate esatte di `ArrangeOverride`, con allineamento perfetto a qualsiasi zoom, DPI e ridimensionamento finestra.
  - **Due temi selezionabili nelle Preferenze** (*Libreria → Tema vista Scaffale*, `AppSettings.ShelfTheme`):
    - **Noce scuro (Classico)**: pannellatura continua seamless in noce `1024×1024`, mensole `1024×72` ancorate per riga, luce dall'alto, occlusione profonda e targhette vintage sagomate in ottone antico con rivetti 3D.
    - **Titanio & LED (Moderno / Hi-Tech)**: parete in alluminio anodizzato spazzolato opaco `1024×1024`, mensole in vetro fumé traslucido a tutta larghezza, riflesso sfocato delle copertine sulla base, striscia LED ghiaccio/ciano con diffusione sulla parete e luce soffusa sulla prima fila, targhette antracite opache.
  - Copertine incassate di `8 px` sul piano, leggero riflesso/bevel sui bordi e ombra di contatto dedicata; titoli su 1 riga con ellipsis e tooltip del nome completo **solo** quando il testo è troncato.
- **Bezel Commodore 64 Breadbin ("biscottone") automatico per anno** (`OverlayService`, `GameCanvasView`): integra l'overlay 4K *Commodore C64 Breadbin + 1530 C2N Datassette* (TheNamec) selezionandolo automaticamente per i titoli 1982–1985, mantenendo C64C + 1084S per i giochi 1986+.
- **Fallback metadati Wikidata** (`GameInfoService`): se dopo OpenVGDB, Arcade Italia e Wikipedia mancano ancora Anno, Sviluppatore o Descrizione, recupera `P577`, `P178`, `P123` e descrizione breve da Wikidata senza API key.

### Migliorato e Corretto
- **Fix tracking mouse con `F8`** (`GameCanvasView`, `RawMouseInput`): rilasciando il cursore in modalità cattura esclusiva, il tracking raw mouse viene subito sospeso e gli accumulatori/tasti residui azzerati.
- **Fix raggruppamento giochi multi-disco** (`LibraryService.MultiDiscTagRegex`): riconosce correttamente `Disc` / `Disk` / `CD` / `Side` / `Tape` / `Part` anche con separatori `_` e `-` (es. `Sonic_the_Hedgehog_Side_A/B_R5.d64`, `triad-neon_side1/2.d64`) e include ora anche **Dreamcast** e **3DO**.
- **Fix metadati e anno sbagliato** (`OpenVgdbService`, `GameInfoService`): impedita la ricerca per titolo cross-piattaforma in OpenVGDB per sistemi non presenti nel DB (evitando es. Amiga *Beach Volley* 1989 scambiato con PS1 *Beach Volleyball* 2000); ampliato il riconoscimento generi in Wikipedia/Wikidata (es. *graphic adventure game*, *point-and-click* per *Monkey Island*), escluse le liste generiche (`List of ...`), soglia somiglianza `0.72` e bonus `+0.30` per menzione della piattaforma.
- **Toolbar semplificata** (`MainWindow`): rimossi i pulsanti ridondanti *Scansiona* e *Copertine* (già presenti in Preferenze), mantenendo solo **`+ Aggiungi ROM`**.
- **Core override Arcade** (`GameCanvasView`): rispetta la scelta manuale del core evitando fallback silenziosi e notifica con toast i fallback automatici.

## [1.8.0] - 2026-12-19

### Aggiunto
- **Vista "Lista / Dettagli" arricchita** (`MainWindow`): colonne ordinabili **Cop.**, **Titolo**, **Ver.**, **Sistema**, **Anno**, **Sviluppatore**, **Core**, **BIOS**, **Ultimo avvio**, **Partite** e **Tempo**; stesso menu contestuale su tasto destro e persistenza in `AppSettings.LibraryViewMode`. Aggiunto inoltre `Ordina: Anno` nella toolbar.
- **Raggruppamento duplicati & varianti regione (Parent / Clone)** (`GameVariantService`): riconoscimento e raggruppamento di tag regione/lingua/revisione/dump con preservazione dei set multi-disco (`Disc`/`Disk`/`Side`), toggle **`⧉ Varianti`** in toolbar (`AppSettings.GroupGameVariants`), badge **`⧉ N`** sulle card e sottomenu **`Versioni / Varianti (N)`** nel menu contestuale.
- **Collezioni intelligenti (Smart Collections)**: nuova sezione dinamica in sidebar (*Mai giocati*, *Senza copertina*, *Multiplayer*, *Anni '70*, *Anni '80*, *Anni '90*, *Anni 2000+*, *Completati*, *Con varianti*) con flag `GameEntry.IsCompleted` e voce **`✓ Segna come Completato`**.
- **Export / Backup rapido `.zip`** (`LibraryBackupService`): pulsante **`📦 Backup`** in toolbar che crea un archivio portatile con `settings.json`, `library.json`, `Battery Saves\`, `Save States\` e `backup_manifest.json`.
- **Metadati offline bulk (`OpenVgdbService.LookupBulkLightMetadata`)**: arricchimento istantaneo di *Anno*, *Sviluppatore* e hint *Multiplayer* da `Cache\openvgdb.sqlite` (zero chiamate di rete) e lettura dei `Cache\GameInfo\*.json` indipendente da `CacheVersion`.

### Migliorato e Corretto
- Riabilitati i bezel esterni dei cabinati (`MAME Artwork` / `The Bezel Project`) e il fallback cornice dispositivo anche per gli arcade vettoriali (*Battlezone*, *Star Wars*, *ESB*, ecc.), mantenendo invariata la separazione da `VectorCrt.fx` e dagli overlay interni di MAME.
- Rimosso l'ultimo file orfano legacy Wikimedia/Krita (`BoxArt\intellivision\Silent_Hill.png`) dalla libreria portatile.

## [1.7.1] - 2026-12-18

### Aggiunto
- **Nuove sorgenti copertine senza API key (`BoxArtService`)**:
  - **TheGamesDB** con filtro piattaforma su tutti i sistemi, anteprime rapide `/thumb/` e salvataggio HD `/original/` (fallback automatico `/large/` → `/thumb/`).
  - **LaunchBox GamesDB** con filtro piattaforma, gestione titoli combinati (` / `) ed esclusione di screenshot `<= 4 KB` nello scraping automatico.
  - **Internet Archive** come fallback software per home computer e sistemi pre-1990.
- **Filtro `Solo console` in `CoverPickerWindow`**: checkbox accanto alla barra di ricerca per passare al volo dalla ricerca mirata sulla console corrente alla ricerca libera multi-piattaforma/web.

### Migliorato e Corretto
- **Fix `thumbnails.libretro.com` (404)**: `BuildRawGitHubUrl` punta ora a `raw.githubusercontent.com/libretro-thumbnails/...`, con cache alberi locale estesa a 90 giorni e protetta da sovrascritture vuote (`_libretroCdnUnavailable`).
- **Wikipedia `pilicense=any`**: riabilitato il recupero delle copertine ufficiali fair-use, con nomi piattaforma leggibili ed esclusione di loghi, liste e foto hardware; rimossa la ricerca rumorosa su Wikimedia Commons e saltati gli host `gamefaqs` bloccati (403) in OpenVGDB.
- **Ricerca Web potenziata**: client dedicato `_webHttp` con header browser/`Referer`, parsing JSON completo dell'attributo Bing `m="..."`, doppia query parallela, scoring su titolo/dominio/parole chiave, verifica stretta dei token titolo in modalità automatica e **fallback automatico su `turl`** (CDN Bing) per host anti-hotlink (`mobygames.com`, `lemon64.com`).
- **Matching titoli migliorato**: pulizia automatica (`CleanSearchQuery`) di `..`, `~`, numeri catalogo senza trattino, suffissi `_side`/`_disk`/`rev`/`vX.Y`, crediti `by Author` e sottotitoli `: ` / ` - `.
- **Ordinamento e cache copertine**: risultati del selettore online inseriti in ordine di rilevanza invece dell'ordine casuale di arrivo HTTP; `LoadBitmapSafe` in `MainWindow` e `GameInfoWindow` ora carica da `MemoryStream` (senza `UriSource` né `IgnoreImageCache`) per aggiornare subito le copertine sostituite allo stesso percorso file senza errori di decodifica; corretta anche l'evizione cache in *Scarica nuovamente copertina*.

## [1.7.0] - 2026-12-18

### Aggiunto
- **Bezel Engine a 2 livelli (Arcade MAME, Console/Portatili 4K & Fallback Procedurale)**:
  - Nuova architettura `GameViewportBox` / `GameOverlayImage` che applica gli shader CRT/RF/LCD esclusivamente all'area di gioco, lasciando le cornici esterne (`Cabinet` Arcade, TV CRT, console e portatili) completamente nitide e prive di scanline o curvatura.
  - Parser layout MAME `.lay` (`v1`/`v2`) e BezelProject (`ArcadeBezels/`) con scansione alfa automatica dell'area schermo e isolamento degli artwork raster in `Overlays\arcade\mame\<rom>\`.
  - Supporto a **40 cornici 4K fotorealistiche `Duimon`** (inclusi Vectrex `GCE_Vectrex_Zoomed` con calibrazione finestra schermo e pellicole colorate, e doppio schermo `Nintendo DS`), affiancato dal generatore procedurale offline ad alta risoluzione (`DeviceBezelService`).
  - Separazione netta tra **Bezel dispositivo** (controllabile in **Preferenze → Comportamento di gioco** con opzioni *Mostra cornici / bezel dispositivo* e *Solo a schermo intero*, sempre al 100% di opacità) e **Overlay sopra lo schermo** nell'HUD (visibile solo sui sistemi compatibili e regolabile con slider trasparenza).
- **Nuovo filtro GPU `Bicubico HD` (`Bicubic.fx` / `.ps`)**: upscaling **Catmull-Rom 16-tap (`4×4`)** in luce lineare con anti-ringing `2×2` per console 3D (`N64`, `PSX`, `PSP`, `GameCube`) e giochi VGA senza scanline.

### Migliorato e Corretto
- **Interpolazione GPU & Zero-Moiré su tutti i filtri**:
  - `SyncShaderSizes()` in `GameCanvasView` trasmette ora `OutputSize` in **pixel fisici reali** (`TransformToDevice` + aggiornamento `OnDpiChanged` e `UseLayoutRounding`), allineando 1:1 Aperture Grille, Slot Mask 2D sfalsata e griglia LCD su display con scaling DPI (`125%`, `150%`, `200%`).
  - Disattivato il pre-blur `Linear` di WPF sui filtri raster (`BitmapScalingMode.NearestNeighbor` sul buffer di ingresso) così ogni shader ricostruisce direttamente i texel originali in luce lineare (`c * c`).
  - Aggiornati `CrtLottes.fx`, `CrtArcade.fx` e `CrtRfAntenna.fx` con ricostruzione orizzontale cubica Catmull-Rom anti-ringing, scanline Nyquist anti-moiré (`Sinc`) e media lineare delle coppie di righe per sorgenti interlacciate/raddoppiate (`>= 440` linee).
  - Corretto il bug di clamping in `SharpBilinear.fx` e aggiunta gestione lineare ad alta risoluzione in `LcdHandheld.fx`.
- **Centramento Bezel & Sostituzione Copertine**:
  - Incapsulamento di `GameImage` in `GameViewportBox` per centrare e scalare con precisione qualsiasi aspect ratio dentro la finestra del bezel in modalità finestra e a schermo intero.
  - Sostituzione manuale delle copertine resa deterministica (`CoverPickerWindow` / `BoxArtService` / `MainWindow`) con evizione della cache LRU per path, fallback byte di anteprima e transcodifica WebP → PNG.
- **Tassonomia Dati Portatile & Pulizia Storage (`DataTaxonomyService`)**:
  - Organizzazione automatica di `BIOS\<system>\` per piattaforma, nomenclatura portatile `<system>_<titolo>_<NN>.<ext>` con underscore per copertine/screenshot/salvataggi, consolidamento `Saves\`, rimozione di metadati macOS `._*`/`.DS_Store` e pulizia cartelle `_extracted`.

## [1.6.1] - 2026-12-15

### Aggiunto
- **Nuovo shader GPU `CRT Antenna RF` (`CrtRfAntenna.fx` / `.ps`)**:
  - Simula il segnale televisivo su cavo antenna coassiale (separazione YIQ con *chroma bleed* e *dot crawl*, eco/ghosting multipath, neve RF dinamica, jitter di sincronismo orizzontale, banda hum-bar e scanline CRT TV).
  - Impostato come filtro predefinito per **Atari 2600**, **Atari 5200**, **Atari 7800**, **Intellivision**, **ColecoVision** e **Odyssey² / Videopac+**, e selezionabile per qualsiasi altra piattaforma dall'HUD o da Preferenze.
  - 3 slider live nel popup Filtri (**Sintonia Fine**, **Neve / Rumore RF**, **Sbavatura & Ghost**) + Reset con persistenza in `settings.json`.
- **Screenshot con Effetti CRT / Overlay (`Shift + F12`)**: cattura opzionale del viewport renderizzato (shader CRT/RF/Vector + Overlay, esclusi HUD e LED), impostabile come predefinita per `F12` in Preferenze.
- **Audio Altoparlante TV CRT**: filtro passa-banda vintage (140 Hz – 4.6 kHz) con toggle rapido **`TV`** nell'HUD visibile e attivo esclusivamente sui sistemi collegati a TV CRT (esclusi portatili, Arcade, Vectrex, Virtual Boy, MS-DOS e ScummVM).
- **Effetto Accensione Tubo Catodico (CRT Warmup)**: breve animazione di espansione verticale e flash iniziale (260 ms) all'avvio su filtri CRT/RF/Vector (disattivabile in Preferenze).
- **Ordinamento in Vista Griglia & Filtro "Solo popolati"**: selettore di ordinamento (`A → Z`, `Z → A`, `Sistema`, `Recenti`) nella toolbar e pulsante filtro nella sidebar per mostrare solo i sistemi con giochi in libreria.
- **Menu Rapido Controller (`Select + Start`) esteso**: aggiunte le voci interattive **Slot stato (`Slot 1..5`)** e **Filtro video** regolabili con `Sinistra/Destra` o `A`.

### Ottimizzato e Corretto
- **Prestazioni Libreria & Startup (Fase A & B)**:
  - Decodifica copertine con `DecodePixelWidth` mirato (solo su immagini più grandi, evitando upscaling) + cache LRU in memoria da 240 voci con auto-invalidazione via timestamp.
  - Virtualizzazione viewport-aware della griglia giochi e costruzione lazy del `ContextMenu` (`ContextMenuOpening`) per azzerare i blocchi e mantenere la RAM `O(viewport)` su librerie numerose.
  - Ridimensionamento/ottimizzazione dei PNG controller (`Assets\ConsoleControllers`: `10,52 MB → 4,93 MB`, eseguibile finale più leggero di ~`5,5 MB`) e `LibraryJsonContext` (System.Text.Json Source Generation + stream I/O).
  - Pipeline video con ring a 4 slot zero-copy (`LibretroHost` → `GameCanvasView`), accelerazione SIMD `Avx2` su persistenza fosfori/backdrop statico, `RotateBgra` 32-bit tiled `16×16` e branching dinamico su `VectorCrt.fx`.
- **Fix scanline Arcade TATE (`CrtArcade.fx` / `CrtLottes.fx`)**: le scanline vengono dimezzate solo per il vero interlacciato orizzontale (`src.y >= 440.0 && src.x >= src.y`), mantenendo il mapping 1:1 sui giochi verticali progressivi come *1945k III*.

## [1.6.0] - 2026-12-15

### Aggiunto
- **Nuova categoria "Home Computer & Retro PC" (8 sistemi completi)** nella barra laterale, con icone hardware dedicate, schede enciclopedia in italiano e diagrammi controller interattivi:
  - **Tier 1**: **Commodore Amiga** (`puae_libretro.dll`), **Commodore 64** (`vice_x64_libretro.dll`), **MS-DOS / Retro PC** (`dosbox_pure_libretro.dll`), **ScummVM** (`scummvm_libretro.dll`).
  - **Tier 2**: **MSX / MSX2** (`bluemsx_libretro.dll` con download automatico risorse `blueMSX.zip` in `BIOS\`), **Sinclair ZX Spectrum** (`fuse_libretro.dll`), **Atari ST / STE** (`hatari_libretro.dll`), **Amstrad CPC** (`cap32_libretro.dll`).
- **Tastiera PC Passthrough, Mouse Desktop & Avvio senza disco**:
  - Modalità **Tastiera ON/OFF** (`Scroll Lock` / pulsante HUD) per inviare tutti i tasti direttamente al computer emulato senza attivare le scorciatoie dell'app.
  - Gestione **Mouse Desktop** con aggancio automatico al click sul canvas e rilascio immediato con `Ctrl + Alt` / `Alt + Tab` per accedere sempre ai controlli HUD.
  - Pulsante **Avvia senza disco** per accedere direttamente a BASIC, Kickstart/Workbench, AmigaDOS, MS-DOS o al launcher ScummVM.
- **Gestione Dischi ibrida Amiga (`DF0:–DF3:` + `HD0:`) e Raggruppamento Multi-Disco**:
  - Rilevamento e impilamento automatico dei set multi-dischetto in sottocartelle dedicate con playlist `.m3u` (con avvio dal primo disco).
  - Popup **Dischi** con cambio rapido a caldo (`⚡`) su `DF0:` per set `.m3u`, configurazione completa dei 4 drive floppy (`DF0:`–`DF3:`) e dello slot Hard Disk **`HD0:`** (`.hdf`) con generazione automatica `.uae`.
- **LED Hardware di Sistema in tempo reale (`RETRO_ENVIRONMENT_GET_LED_INTERFACE`)**:
  - Pannello LED nell'angolo superiore destro durante l'emulazione (`PWR` con lampeggio/attenuazione, `DF0–DF3`, `HD`, `D8`, `TAPE`, `CD`) con toggle dedicato nell'HUD.
- **Configurazione Hardware per Sistema e per Gioco (`HardwareConfigWindow`)**:
  - Finestra gerarchica ridimensionabile (**Macchina di base** + parametri secondari a 2 colonne) accessibile dalla toolbar (`⚙ Hardware`) o dal menu contestuale di ogni programma.
  - Filtri automatici di compatibilità per **Amiga** (modello → CPU/ChipRAM/SlowRAM), **MS-DOS** (CPU → RAM max) e **Atari ST/STE** (modello → ST-RAM/TT-RAM/CPU/Clock/Blitter), oltre ai profili per **C64**, **MSX**, **ZX Spectrum** e **Amstrad CPC**.
- **Placeholder fisici & Gestione Copertine migliorata**:
  - Copertine fallback realistiche per programmi homebrew/demoscene senza box art (floppy 3.5" blu Amiga, floppy 3.5" nero PC/ST/MSX, floppy 5.25" C64, cassette C64/Spectrum/CPC, CD-ROM DOS).
  - Nuova voce **Rimuovi copertina** nel menu contestuale e filtraggio più rigoroso della descrizione web per evitare falsi positivi non videoludici.
- **Sidebar ridisegnata con tab paritari `Console | Computer`**:
  - Selettore compatto a 2 tab in cima alla barra laterale (con cambio automatico selezionando un sistema da controller o finestra info) e blocco **`LIBRERIA` + `COLLEZIONI`** ancorato in basso sempre accessibile.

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
