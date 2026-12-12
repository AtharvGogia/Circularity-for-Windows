# Windows on Arm (planned for 1.0)

Goal: a native win-arm64 Circularity for Snapdragon X and other Arm PCs, built and tested without
owning an Arm machine.

## Where things stand

- **The x64 build probably already runs on Arm** through Windows' x64 emulation (Prism): the
  installer allows `x64compatible`, which includes Arm64. It's slower and uses more battery
  (FFmpeg especially), and nobody has checked it on real hardware yet.
- **Most dependencies are ready.** These NuGet packages already carry win-arm64 native files:
  `bblanchon.PDFium.Win32`, `SkiaSharp` / `HarfBuzzSharp` (through Svg.Skia) and
  `Microsoft.Web.WebView2`. Markdig, PdfPig and the notifications toolkit are managed code only.
- **Our own code is fine.** The P/Invoke and COM code (Pdfium, HeifWriter, GestureHook,
  Native, Office automation through `dynamic`) uses pointer-sized types and nothing x64-specific.
- **What has to change:**
  - `src/Circularity/Diagnostics.cs:171` hardcodes `runtimes\win-x64\native\pdfium.dll`.
  - `build/build.ps1:39` publishes only `-r win-x64`.
  - `build/installer/Circularity.iss` allows only `x64compatible`.
  - `build/ffmpeg/*` builds x86_64 only (MSYS2 UCRT64, nasm).
  - `src/Circularity/UpdateChecker.cs:165` picks the first `CircularitySetup-*.exe`, so it can't
    tell an x64 installer from an Arm64 one.
  - `.github/workflows/ci.yml` runs only on x64.

## How to test without Arm hardware

| Where | Cost | What it can check |
| --- | --- | --- |
| GitHub Actions `windows-11-arm` runner | Free for public repos (this one is public) | Native build, unit tests, engine smoke tests (FFmpeg, Pdfium, Skia, WebView2), the installer building and installing silently |
| Azure Arm64 VM with a Windows 11 Arm64 image, over Remote Desktop | Cents an hour; delete it after | Everything a person has to see: the wheel, drag gesture, notifications, HTML to PDF, Office if it's installed there |
| A Snapdragon X owner (a friend, an issue asking for testers) | Free | Real GPU rendering, the hardware H.264 encoder, Arm64 Office, battery and speed |

- **Not worth it:** QEMU emulating Arm on this PC. It's far too slow for UI and hook timing.
- **No longer available:** Windows Dev Kit 2023.

**What CI can't check:** the real Explorer drag with the hook, Snapdragon's hardware H.264
encoder, Office on Arm, and GPU rendering. Those need the VM or a real device.

## Plan

### Phase 0: now, before 1.0 (small)
Add a `windows-11-arm` job to `ci.yml` that runs today's **x64** unit tests and smoke tests under
emulation. That tells us right away whether the current build works on Arm, at no cost.

### Phase 1: code (about half a day)
- **Diagnostics.cs:** build the Pdfium path from `RuntimeInformation.ProcessArchitecture`.
- **UpdateChecker.cs:** choose the installer by architecture.
  - Look for `CircularitySetup-<ver>-arm64.exe` or `-x64.exe`, and fall back to the old
    `CircularitySetup-<ver>.exe` name for older releases.
  - Base the choice on the **OS** architecture (`RuntimeInformation.OSArchitecture`), so an x64
    copy running under emulation on an Arm PC moves to the native build at its next update.
  - Add unit tests for the matching.

### Phase 2: FFmpeg for Arm64 (the biggest piece)
- **Where to build it:** MSYS2's CLANGARM64 tools are themselves Arm64 programs, so they can't run
  on an x64 PC. Build `ffmpeg.exe` on the `windows-11-arm` runner instead, with
  `msys2/setup-msys2` (`msystem: clangarm64`; turn its cache off, which is reported to hang on
  Arm).
- **Script changes:** give `build-ffmpeg.ps1` / `.sh` an `-Arch` parameter.
  - For arm64, use the `mingw-w64-clang-aarch64-*` packages and drop nasm.
  - Configure with `--arch=aarch64 --cc=clang`.
  - Read licences from `/clangarm64/share/licenses` and check DLL imports with `llvm-objdump -p`.
- **Getting it into releases:** upload the result as a workflow artifact, cached and keyed on the
  script's hash. `build.ps1 -Arch arm64` downloads it, or uses a local copy.
- **Alternative:** cross-compile from x64 with llvm-mingw. That works, but means building all nine
  codec libraries ourselves.
- **H.264:** `h264_mf` uses Media Foundation. Windows' built-in software encoder exists on Arm.
  Snapdragon's hardware encoder and its rate-control behaviour are unconfirmed until someone tries
  it on real hardware.

### Phase 3: build and installer
- **`build.ps1 -Arch x64|arm64`:**
  - Publish with `-r win-$Arch`.
  - Use separate output folders (`artifacts\Circularity-$Arch\`).
  - Name outputs `CircularitySetup-<ver>-<arch>.exe`, and the same for the portable zip.
  - `dotnet publish -r win-arm64` runs fine on this x64 PC; only FFmpeg needs the Arm runner.
- **`Circularity.iss`:** take `/DArch`.
  - x64: `ArchitecturesAllowed=x64compatible and not arm64`.
  - arm64: `ArchitecturesAllowed=arm64`.
  - `ArchitecturesInstallIn64BitMode` matches.
  - Keep the same AppId, so an Arm64 install replaces an x64 one in place.
  - Two installers rather than one universal one: each download stays about half the size.
- **CI:** a matrix of `{windows-latest, win-x64}` and `{windows-11-arm, win-arm64}`. Both run unit
  and smoke tests, using the FFmpeg built for that architecture through `FFMPEG_PATH`.
- **winget:** one manifest with two `Installers` entries (`Architecture: x64` and
  `Architecture: arm64`), each with its own URL and SHA-256.
- **Scoop:** add an `architecture` block with the two zips.

### Phase 4: manual check on an Azure Arm64 VM (an afternoon, under a dollar)
Install the arm64 build and check:
- Task Manager shows `Circularity.exe` and `ffmpeg.exe` as **ARM64**.
- The drag gesture in Explorer: right-click and Shift, plus Ctrl+Alt+C.
- The wheel draws with the right colours.
- Notification buttons, including Undo.
- Conversions: image, video, PDF, HTML to PDF and SVG.
- Update check: it must choose the arm64 installer.
- The portable zip runs.
- Uninstalling cleans up.

Then ask one Snapdragon X user to try video compression (hardware H.264) and Office documents.

## Risks

- **Wheel colours under GPU drawing.** WPF on Arm with `AllowsTransparency="True"` and GPU drawing
  is reported to swap red and blue on Adreno (dotnet/wpf issue #11847; unconfirmed). Since the
  smooth-animation work (December 2026), Circularity draws with the GPU again (it used to force CPU
  drawing). Check the wheel's colours on Arm. If they're swapped, use CPU drawing for the wheel
  window only, on Arm only (`HwndTarget.RenderMode`).
- **The hardware H.264 encoder** may produce different sizes than our target-size retries expect.
- **Office** is native Arm64 on Arm PCs, and automating it from an Arm64 process should work.
  Unconfirmed until tried.
- **GitHub's Arm runner** is newer; MSYS2 packages there can lag behind x64.
