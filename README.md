# SpektraLab (Windows x64 Unofficial Port)

**English** · [简体中文](README.zh-CN.md) · [Releases (`Starlordzz/SpektraLab`)](https://github.com/Starlordzz/SpektraLab/releases) · [Upstream (`JamesQiu2005/SpektraLab`)](https://github.com/JamesQiu2005/SpektraLab)

> **Unofficial Windows x64 native port / personal fork** of [JamesQiu2005/SpektraLab](https://github.com/JamesQiu2005/SpektraLab) (2.5.0). Derived from [spektrafilm](https://github.com/andreavolpato/spektrafilm) by Andrea Volpato (`GPL-3.0-or-later`).

A physically modelled film-emulation darkroom for Windows x64: open a RAW or raster photograph, choose a film and paper stock, and render light traced through 81 wavelengths of dye layers, grain, halation, DIR couplers, and enlarger filtration on a **WPF (.NET 8 self-contained) + Direct3D 11 viewport + C++20/Vulkan 2.5.0 spectral engine**. The portable Windows package runs directly out of the box—no Python, .NET Runtime, or Visual C++ Redistributable installation required.

![SpektraLab's Develop page: an elk on Kodak Portra 400, printed on Kodak Portra Endura](screenshots/Screenshot_v2.png)

## Windows Quick Start (Download & Run)

1. Download **`SpektraLabWin-2.5.0-win-x64.zip`** from [`https://github.com/Starlordzz/SpektraLab/releases`](https://github.com/Starlordzz/SpektraLab/releases) (and optionally verify its checksum against `SpektraLabWin-2.5.0-win-x64.sha256.txt`).
2. Extract the archive to any local folder and double-click **`SpektraLab.exe`**.
3. Wait for the first-run Vulkan pipeline initialization (~1 second), then drag and drop a RAW, TIFF, PNG, or JPEG file into the window to start developing.

**System requirements:**
- Windows 10 or Windows 11 (64-bit, x64)
- GPU with Vulkan 1.2+ and Direct3D 11 support (NVIDIA, AMD, or Intel integrated/discrete graphics)
- No Python, .NET 8 Desktop Runtime, or Visual C++ Redistributable required

## What it does

- **Spectral, not a LUT.** Light is traced through 81 wavelengths across 130 measured and manufactured film/paper profiles (colour negative, slide, cine negative and print film, colour and black-and-white papers), accompanied by built-in stock briefs in `English`, `简体中文`, `繁體中文`, and `日本語`.
- **Physical units.** Specify negative gauges such as 135 or 120 so grain, halation, and coupler diffusion scale physically in micrometres relative to the frame.
- **Develop and Edit.**
  - **Develop:** decode white balance, scene exposure, auto-exposure, 5-channel scene curves (`Master`, `R`, `G`, `B`, `Luma`), **Scene Latitude** auto-fit, paper selection, and optical/chemical effects (`grain`, `halation`, `scatter`, `glare`, `DIR couplers`).
  - **Edit:** Layer-2 print grading with brightness, contrast, tone, curves, HSL, channels, colour wheels, vibrance, saturation, temperature, vignette, brush/radial/linear local masks, spot repair, and camera/stock watermarks.
- **Film & Darkroom Composers.**
  - **Film Edge & Date Back:** print frames on their own rebate and perforations in 135, half frame, XPan, 645 to 6×9, 6×12, and 6×17 formats, or expose a custom date imprint onto the negative.
  - **Half-Frame Pairs & Double Exposure:** compose two frames side-by-side on a single 135 strip or blend double exposures with independent per-frame exposure and filtration.
- **Library & Light Table.** Local catalogs and sessions with albums, ratings, colour labels, variants, drag-and-drop import, copy/paste develop settings, interactive Develop/Edit filmstrip thumbnails, and a millimetre-scale Light Table with contact sheet export.
- **Export & Print Layout.** Full-resolution export in **JPEG**, **PNG (8-bit / 16-bit)**, **TIFF (16-bit)**, **HEIF**, **16-bit DI TIFF**, and **`.cube` 3D LUT**, across **sRGB**, **Display P3**, **Adobe RGB**, and **ProPhoto RGB** colour spaces, with saved recipes, unattended batch export, and a **Print Layout** composer with paper presets, margins, and crop marks.
- **Multilingual UI.** Switch live between `English`, `简体中文`, `繁體中文`, and `日本語` in Settings.

| RAW decode ⟷ film and paper | grain at 1:1 |
|---|---|
| ![Before and after](screenshots/natural_halation.png) | ![Grain at 1:1](screenshots/physically_accurate_grain.png) |

## Build & Test on Windows (`app/SpektraLabWin/`)

Requires Visual Studio 2022 (MSVC x64 toolset + Windows SDK) and CMake. Pinned dependencies (`glslang`, Khronos Vulkan Headers, `LibRaw 0.22.2`, and portable `.NET 8.0 SDK`) are bootstrapped automatically into `build/deps/`:

```powershell
# 1. Bootstrap pinned dependencies (glslang, Vulkan headers, LibRaw 0.22.2, .NET 8 SDK)
powershell -ExecutionPolicy Bypass -File app\SpektraLabWin\scripts\setup-windows-deps.ps1

# 2. Build the native C++20/Vulkan engine, shaders, static CRT bridge (spektralab_win_native.dll), and native tests
powershell -ExecutionPolicy Bypass -File app\SpektraLabWin\scripts\build-engine.ps1 -Configuration Release -BuildWinApp -RunTests

# 3. Run the .NET 8 xUnit test suite
build\deps\dotnet-sdk\dotnet.exe test app\SpektraLabWin\tests\SpektraLab.Tests\SpektraLab.Tests.csproj -c Release

# 4. Build self-contained portable release folder + zip (build\SpektraLabWin-2.5.0-win-x64.zip)
powershell -ExecutionPolicy Bypass -File app\SpektraLabWin\scripts\build-windows.ps1 -SkipNativeBuild -Version 2.5.0
```

Additional standalone engine and legacy Windows documentation is under [engine/WINDOWS.md](engine/WINDOWS.md) and [engine/WINDOWS_FEATURE_COVERAGE.md](engine/WINDOWS_FEATURE_COVERAGE.md).

## Build on macOS (`app/SpektraLab/`)

The upstream Mac Catalyst app lives in `app/SpektraLab/` and requires macOS 14 or later on Apple silicon with **Xcode 27 or later** and its Metal toolchain (`xcodebuild -downloadComponent MetalToolchain`):

```bash
app/SpektraLab/tools/build_engine_mac.sh      # the SpektraLab engine for Mac Catalyst, its kernels and resources
cd app/SpektraLab
python3 gen_project.py                        # writes SpektraLab.xcodeproj from the source tree
xcodebuild -project SpektraLab.xcodeproj -scheme SpektraLab -configuration Debug \
    -destination 'platform=macOS,variant=Mac Catalyst' \
    -derivedDataPath build/DerivedData build
open build/DerivedData/Build/Products/Debug-maccatalyst/SpektraLab.app
```

- `cd app/SpektraLab && tools/selftest.sh` runs model/page self-tests; `python3 tools/localization_check.py` checks localization strings.
- Engine parity harnesses (`engine/tests/parity_*.py`) compare against upstream `spektrafilm` on `PYTHONPATH`; see [`docs/agents/BUILD-AND-TEST.md`](docs/agents/BUILD-AND-TEST.md).

## Layout

| | |
|---|---|
| `app/SpektraLabWin/` | the Windows native app: WPF (.NET 8), Direct3D 11 viewport, and C++/Vulkan native bridge |
| `app/SpektraLab/` | the Mac app: SwiftUI, UIKit and Metal under Mac Catalyst |
| `engine/` | the SpektraLab engine: C++20, Metal/Vulkan compute kernels, and C ABI (`spk_*`) |
| `engine/resources/` | baked constants, spektrafilm's 28 film and paper profiles, print LUTs |
| `engine/resources_product/` | SpektraLab's own black-and-white films and paper, and CineStill 800T |
| `vendor/spklib/` | the macOS Capture One library helper, prebuilt from spklib |
| `ARCHITECTURE.md` | how the engine fits together |
| `AGENTS.md` | conventions and the traps that cost real time |

## Support Upstream SpektraLab

SpektraLab is free and open source. To support the upstream author ([JamesQiu2005/SpektraLab](https://github.com/JamesQiu2005/SpektraLab)), please consider **SpektraLab for iPhone and iPad** on the App Store (code **25OFF** takes 25% off).

## Credits and licence

**The SpektraLab engine is derived from spektrafilm by Andrea Volpato (`GPL-3.0-or-later`).** The film process model, its 28 measured colour profiles and the print LUTs are [spektrafilm](https://github.com/andreavolpato/spektrafilm)'s. The four black-and-white film profiles and the Multigrade paper profile are SpektraLab's own, built from the manufacturers' published data sheets (`engine/resources_product/NOTICE.md`). `license/NOTICE.md` says what was derived and what was changed.

| | |
|---|---|
| the app and the engine | GPL-3.0-or-later (`license/LICENSE`) |
| spektrafilm's film and paper profiles, the print LUTs | CC BY-SA 4.0 (`license/SPEKTRAFILM_LICENSE.txt`) |
| metal-cpp | Apache-2.0 |
| spklib, the macOS library helper | MIT, shipped as a prebuilt helper binary |
| LibRaw, RAW decoder | LGPL-2.1 (of LibRaw's LGPL-2.1 / CDDL-1.0); on macOS in separate helper `spkraw-host` (`vendor/libraw/`); on Windows built from LibRaw `0.22.2` into `spektralab_win_native.dll` |

<!-- The spklib link below resolves only once that repository is published. -->
On macOS, Capture One catalogs are read by spklib (MIT, https://github.com/JamesQiu2005/SpektraLab_library); the Mac app ships its prebuilt helper.

On macOS, the optional RAW decoder (**Settings › Develop › RAW decoder › LibRaw**, from 2.4.2) uses [LibRaw](https://github.com/LibRaw/LibRaw) under the LGPL-2.1 option of its LGPL-2.1 / CDDL-1.0 dual licence, linked unmodified into `spkraw-host` (`Contents/Helpers`). LibRaw notices are included in `vendor/libraw/` and `Licenses/`.

Upstream Official AtomGit mirror: [SpektraLab](https://atomgit.com/DomesticDragon05/SpektraLab)

## Trademark

This repository is an **unofficial personal fork** for Windows x64 built from [JamesQiu2005/SpektraLab](https://github.com/JamesQiu2005/SpektraLab) and is not endorsed by the upstream maintainer.

SpektraLab™ and the SpektraLab icon are managed by Guangzhou Songzi Intelligent Technology Services Co., Ltd.; trademark registration is in progress.

Forks are welcome. You can study, modify, port and redistribute the code under its licences, which cover the code and data but not the name or the icon. Keeping both in a personal fork is fine. If you publish a build for other people, even a free one, please give it its own name and icon. You are welcome to say it is based on SpektraLab, as long as it is clear that your project is unofficial.

We reserve the right to act against builds that pass themselves off as official or imply our endorsement.

Capture One is a trademark of Capture One A/S. SpektraLab and spklib are not affiliated with or endorsed by it; they read a catalog and never write to it. SpektraLab is not affiliated with or endorsed by the spektrafilm project. Film and paper names are their owners' trademarks; they say which published data a profile was built from.
