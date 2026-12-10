# NulKast-Deck — System Audio Controller, Parametric EQ & Real-Time Visualizer

**NulKast-Deck** (part of the **NulKast** ecosystem) is a **cross-platform Linux & Windows** desktop audio control deck built with **.NET 8**, **Avalonia UI 11**, **SkiaSharp**, and native OS audio backends (**WASAPI + Equalizer APO** on Windows; **PipeWire / PulseAudio** on Linux). It combines a 60 FPS real-time spectrum, cymatic, and 3D kinetic visualizer, a 10-band parametric/graphic equalizer with dual DSP engines, and a per-application system volume mixer.

---

## ✨ Key Features

### 1. 60 FPS SkiaSharp Real-Time Audio Visualizer (6 Modes)
Captures system loopback audio via Windows WASAPI with zero audio interruption and renders **6 interactive visual modes**:
1. **Pro Studio RTA + Live EQ (FabFilter Style)** — Interactive 10-band EQ curve overlay where you can drag nodes horizontally (Frequency 20 Hz – 19.5 kHz), vertically (Gain ±15 dB), or scroll the mouse wheel (Q-Factor 0.30 – 8.00). Includes 4 RTA sub-styles:
   - *Mid/Side Stereo + Waterfall Strip*
   - *Micro-Bars + Liquid Spline + Waterfall*
   - *Clean Liquid Spline + EQ Curves*
   - *Deep Waterfall Spectrogram + RTA*
2. **Winamp Classic Segmented LED Bars** — 64-band retro segmented LED analyzer with gravity peak-hold caps.
3. **Harmonic Stereo Oscilloscope + XY Vectorscope** — Dual time-domain waveform plus a live Lissajous phase/stereo imaging scope.
4. **Cymatic Singularity (Harmonic Fluid + Stereo)** — Real-time Chladni/cymatic harmonic fluid shader driven by 12-semitone chromagram, harmonic modes, and stereo field width.
5. **Event Horizon (Black Hole + Warp Nebula)** — Relativistic gravitational-lensing accretion disk, warp nebula, and beat-reactive relativistic jets.
6. **Hyperdrive Vortex (3D Kinetic Tunnel + Ribbons)** — High-velocity 3D kinetic audio tunnel with beat-driven camera banking & kick recoil, multithreaded velocity-warped plasma backdrop, 28 frequency-sculpted flying warp rings & longitudinal speed rails, whip-like stereo plasma ribbons, snare lightning arcs, expanding kick shockwaves, and 360 hyperspace streak particles.

- **19 Multi-Stop Color Themes** (with live swatch previews & quick-step controls): *Cyberpunk Neon*, *Pro Studio Mastering*, *Chromatic Prism (Full Spectrum Rainbow)*, *RGB Chameleon Flow (Live Animated Color Shift)*, *Tokyo Midnight*, *Volcanic Magma*, *Bioluminescent Abyss*, *Northern Lights*, *Ultraviolet Laser*, *Solar Eclipse 24K*, *Blood Moon Noir*, *Vaporwave 1995*, *Radioactive Hazard*, *Cosmic Supernova*, *Sunset Synthwave*, *Arctic Borealis*, *Studio Pro Amber*, *Matrix Phosphor*, and *Winamp Classic LED*.
- **Pop-Out / Fullscreen Visualizer Window**: Detach the visualizer into a dedicated multi-monitor window (`F11` or double-click to toggle borderless fullscreen).

### 2. Dual-Engine 10-Band Parametric & Graphic Equalizer
- **10 Interactive Bands** (`31 Hz` Low-Shelf, `62 Hz`, `125 Hz`, `250 Hz`, `500 Hz`, `1 kHz`, `2 kHz`, `4 kHz`, `8 kHz` Peaking, and `16 kHz` High-Shelf) with individual Gain, Frequency, and Q-Factor controls.
- **Master Tone & Preamp Controls**:
  - **Preamp** (`-15 dB` to `+15 dB`) with **Auto-Gain Headroom Protection** to prevent digital clipping.
  - **Sub-Bass Boost** (`75 Hz` Low-Shelf) & **Treble Air Tilt** (`6.5 kHz` High-Shelf).
  - **Global Q Width** multiplier (`0.35x` to `2.50x`) and **Stereo L/R Balance**.
- **10 Built-in Studio & Gaming Presets**:
  - *Flat (Bypass Reference)*, *Bass Boost + Punch*, *Rock / Metal Drive*, *Electronic / Sub Club*, *Vocal & Podcast Clarity*, *V-Shape Dynamic (Winamp Classic)*, *Harman / Studio Target*, *Warm Analog Tube*, *Late Night / Quiet Listening*, and *FPS Gaming (Footsteps & Cues)*.

### 3. Per-App Windows Audio Session Mixer
- Automatically discovers active Windows audio sessions (`WASAPI AudioSessionManager`), showing per-application live peak meters, volume sliders (`0–100%`), and mute toggles alongside Master System Volume.

---

## 🚀 Prerequisites & Setup

### System Requirements
- **OS**: **Linux (x64, X11/Wayland)** or **Windows 10 / 11 (x64)**
- **Linux Audio Tools (recommended)**: `pipewire-pulse` / `pulseaudio-utils` (`pactl`, `parec`, `pacat`) and `playerctl` (for MPRIS media keys)
- **.NET Runtime / SDK**: [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (if building from source)

### Setting Up System-Wide EQ (Choose One or Both)

NulKast-Deck supports two real-time EQ processing backends selectable from the top bar (**Both**, **System EQ (APO / PipeWire)**, or **Internal C# DSP**):

#### Option A: System-Wide Zero-Latency EQ
- **Windows (Equalizer APO):** Install **[Equalizer APO](https://sourceforge.net/projects/equalizerapo/)**, enable it on your playback device, and launch **NulKast-Deck** — it automatically syncs `nulkast_deck_eq.txt` into `config.txt` in real time.
- **Linux (PipeWire Filter-Chain):** NulKast-Deck automatically writes a 12-stage BiQuad PipeWire `filter-chain` config to `~/.config/pipewire/pipewire.conf.d/99-nulkast-deck-eq.conf` as you adjust sliders or drag EQ nodes.

#### Option B: Internal C# DSP Engine (Standalone / Virtual Cable / Built-in Synth)
Works out of the box on both Linux and Windows:
- **Built-in Test Synth (`▶ Test Internal DSP Synth Groove`)**: Plays a procedural 118 BPM synthwave groove directly through NulKast-Deck's internal C# 10-band BiQuad DSP chain (via `WasapiOut` on Windows or `pacat` + direct visual tap on Linux) so you can audition EQ changes immediately.
- **Live Audio Device Routing**: Route any capture/monitor or virtual audio cable input through the C# DSP chain to any output sink using the **DSP In → DSP Out** selector.

---

## 🛠️ How to Build, Install & Run

### 1. Clone the Repository
```bash
git clone https://github.com/XAGV1YBGAdk34WDPVVLn/nulkast-deck.git
cd nulkast-deck
```

### 2. One-Command Build & Install
- **On Linux (X11 / Wayland):**
  ```bash
  ./install-linux.sh          # builds linux-x64, installs ~/.local/bin/nulkast-deck + .desktop launcher
  ./install-linux.sh --launch # also launches immediately
  ```
- **On Windows (from WSL2):**
  ```bash
  ./install-windows.sh        # builds win-x64, installs %LOCALAPPDATA%\Programs\NulKast-Deck + Win+R -> nulkast-deck
  ```
- **On Windows (PowerShell):**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .\release.ps1
  ```

### 3. Run Directly in Development Mode
```powershell
dotnet run --project NulKastDeck.csproj -c Release
```

---

## 🎛️ Controls & Shortcuts

| Control / Action | Description |
| :--- | :--- |
| **Drag EQ Node (RTA Mode)** | Drag horizontally to sweep frequency (`20 Hz – 19.5 kHz`) and vertically to adjust gain (`±15 dB`) |
| **Mouse Wheel on EQ Node** | Scroll up/down over any node in RTA Mode to narrow or widen its **Q-Factor** (`0.30 – 8.00`) |
| **Right-Click EQ Node** | Reset that band to its default center frequency, `0.0 dB` gain, and `1.41` Q |
| **Double-Click Visualizer** | Open the detached Pop-Out Visualizer window (or toggle fullscreen inside the pop-out window) |
| **`1` – `6` (Pop-Out)** | Switch directly between all 6 visualizer modes (`6` = Hyperdrive Vortex) |
| **`F11` / `Esc` (Pop-Out)** | Toggle borderless fullscreen mode in the Pop-Out Visualizer window |
| **`T` (Pop-Out / Fullscreen)** | Cycle through all 19 color themes in the Pop-Out / Fullscreen Visualizer window |

---

## 📁 Project Structure

```text
nulkast-deck/
├── App.xaml / App.xaml.cs               # Dark studio theme resources & startup lifecycle
├── MainWindow.xaml / .cs                # Main control deck UI, interactive EQ & mixer bindings
├── VisualizerPopoutWindow.xaml / .cs    # Detached multi-monitor / fullscreen visualizer window
├── NulKastDeck.csproj                   # .NET 8 WPF project (AssemblyName: NulKast-Deck)
├── install-windows.sh                   # WSL2 -> Windows build, publish & registration pipeline
├── release.ps1 / release.bat            # Windows PowerShell end-to-end release pipeline
├── run-nulkast-deck.bat                 # Direct portable launcher
├── Audio/
│   ├── AudioAnalysisEngine.cs           # WASAPI Loopback capture, 4096-pt FFT, chromagram & 3-band onsets
│   ├── SystemAudioMixerService.cs       # Per-application Windows audio session controller
│   ├── Dsp/
│   │   └── BiquadEqChain.cs             # 10-band RBJ BiQuad DSP filter cascade + magnitude response
│   └── EqEngines/
│       ├── EqualizerApoService.cs       # Live Equalizer APO config.txt / nulkast_deck_eq.txt sync
│       └── InternalDspRouter.cs         # WASAPI Input->DSP->Output router & procedural test synth
├── Models/
│   └── EqModels.cs                      # Parametric EQ band models & 10 built-in presets
└── Visuals/
    ├── AppIconGenerator.cs              # Procedural multi-resolution icon generator
    ├── CymaticSingularityEngine.cs      # Mode 4: Harmonic fluid & cymatic shader engine
    ├── EventHorizonEngine.cs            # Mode 5: Black hole accretion & warp nebula engine
    ├── HyperdriveVortexEngine.cs        # Mode 6: 3D kinetic tunnel, plasma ribbons & warp streaks
    ├── SkiaVisualizerRenderer.cs        # 60 FPS SkiaSharp renderer (6 modes, 4 RTA styles)
    └── VisualizerModels.cs              # Color palettes & 19 theme definitions
```
