# Changelog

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
