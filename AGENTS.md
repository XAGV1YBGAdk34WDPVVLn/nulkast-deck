# NulKast-Deck — Project Agent Instructions

## Mandatory End-to-End Release Pipeline

Whenever you finish making code changes to **NulKast-Deck**, **NEVER stop at `dotnet build`**.
The user launches NulKast-Deck via **`Win + R` → `nulkast-deck`**, Start Menu (`NulKast-Deck`), or `run-nulkast-deck.bat`, which execute `%LOCALAPPDATA%\Programs\NulKast-Deck\NulKast-Deck.exe`.

After any code change, always run the end-to-end release pipeline:

- **Linux (`linux-x64`):**
  ```bash
  ./install-linux.sh
  ```
- **Windows (from WSL2):**
  ```bash
  ./install-windows.sh
  ```
- **From Windows PowerShell:**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .\release.ps1
  ```

What the pipeline does automatically every time:
1. Verifies a clean `Release` build *before* touching any running instance.
2. Stops any running `NulKast-Deck` (or legacy `SonicDeck`) process so executables are never file-locked.
3. Publishes a fresh self-contained `win-x64` build to `.\publish\` and installs it to `%LOCALAPPDATA%\Programs\NulKast-Deck\`.
4. Ensures Windows `HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\nulkast-deck.exe` (`Win+R` → `nulkast-deck`) and the Start Menu shortcut (`NulKast-Deck.lnk`) point to `%LOCALAPPDATA%\Programs\NulKast-Deck\NulKast-Deck.exe`.
5. Relaunches `NulKast-Deck.exe` so the user immediately sees the updated build (pass `--no-launch` / `-NoLaunch` only if explicitly requested).

If committing and pushing from PowerShell, pass `-Commit "<message>" -Push`:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\release.ps1 -Commit "Your commit message" -Push
```

## Environment & Git Notes

- **.NET SDK:** WSL uses `/home/user/.dotnet/dotnet`; Windows PowerShell locates `dotnet` on PATH or `C:\Users\oz_co\.dotnet\dotnet.exe`.
- **GitHub Repository:** `https://github.com/XAGV1YBGAdk34WDPVVLn/nulkast-deck`
- **Never commit `.agents/`:** Local agent metadata lives in `.agents/` and must never be staged or committed.

## Graphics / SkiaSharp 2.88.8 Architecture Note

- WPF `SKElement` renders on CPU raster surfaces.
- On Windows x64, `SkiaSharp 2.88.8` (`libSkiaSharp.dll` m88) crashes with `SEHException` when drawing `SKRuntimeEffect` (SkSL) shaders on CPU raster surfaces.
- For high-FPS shader-style visualizers (`CymaticSingularityEngine`, `EventHorizonEngine`, `HyperdriveVortexEngine`), use `unsafe` multithreaded `Parallel.For` pixel kernels writing directly to scaled `SKBitmap` buffers (`AllowUnsafeBlocks` is enabled in `NulKastDeck.csproj`), combined with full-resolution Skia vector/additive layers (`SKBlendMode.Plus`) instead of expensive full-screen CPU `SKMaskFilter.CreateBlur`.
