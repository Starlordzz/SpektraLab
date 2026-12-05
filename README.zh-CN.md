# SpektraLab（Windows x64 非官方原生移植版）

[English](README.md) · **简体中文** · [发行版下载（`Starlordzz/SpektraLab`）](https://github.com/Starlordzz/SpektraLab/releases) · [上游仓库（`JamesQiu2005/SpektraLab`）](https://github.com/JamesQiu2005/SpektraLab)

> 本仓库为 [JamesQiu2005/SpektraLab](https://github.com/JamesQiu2005/SpektraLab)（2.5.0）的**非官方 Windows x64 原生移植 / 个人 Fork**，引擎派生自 Andrea Volpato 的 [spektrafilm](https://github.com/andreavolpato/spektrafilm)（`GPL-3.0-or-later`）。

面向 Windows x64 的物理胶片暗房应用。打开一张 RAW 或位图照片，选定胶片与相纸型号，由 **WPF（.NET 8 自包含）+ Direct3D 11 硬件画布 + C++20/Vulkan 2.5.0 光谱引擎**沿 81 个波长追踪胶片与相纸染料层、银盐颗粒、光晕、DIR 成色剂与放大机滤色过程。便携压缩包开箱即用，无需预先安装 Python、.NET 运行时或 Visual C++ 运行库。

![SpektraLab 冲洗页面：一头马鹿，Kodak Portra 400 胶片，Kodak Portra Endura 相纸](screenshots/Screenshot_v2.png)

## Windows 快速开始

1. 前往 [`https://github.com/Starlordzz/SpektraLab/releases`](https://github.com/Starlordzz/SpektraLab/releases) 下载 **`SpektraLabWin-2.5.0-win-x64.zip`**（可结合同页 `SpektraLabWin-2.5.0-win-x64.sha256.txt` 校验文件完整性）。
2. 解压至本地任意文件夹，直接双击 **`SpektraLab.exe`** 启动。
3. 首次启动完成 Vulkan 管线初始化（约 1 秒）后，将 RAW、TIFF、PNG 或 JPEG 照片拖入窗口即可开始冲洗。

**系统要求：**
- Windows 10 或 Windows 11（64 位，x64）
- 支持 Vulkan 1.2+ 与 Direct3D 11 的显卡（NVIDIA / AMD / Intel 核显或独显均可）
- 免安装 Python、.NET 8 Desktop Runtime 与 Visual C++ 可再发行组件包

## 功能

- **光谱计算，不是 LUT。** 光线以 81 个波长穿过 130 款实测与自研胶片/相纸配置（彩色负片、反转片、电影负片与拷贝片、彩色及黑白相纸），内置 `English`、`简体中文`、`繁體中文`、`日本語` 四语胶片/相纸简介。
- **物理尺度。** 指定 135 或 120 等画幅规格后，颗粒、光晕与成色剂扩散均按真实微米尺度随画幅比例缩放。
- **冲洗与编辑。**
  - **冲洗（Develop）：** 原片白平衡与曝光解码、自动测光、5 通道场景曲线（主曲线 / R / G / B / 亮度）、**场景宽容度（Scene Latitude）** 自动适配、相纸选型，以及颗粒、光晕、散射、眩光、DIR 成色剂等光学与化学效应。
  - **编辑（Edit）：** Layer-2 印放精修，涵盖亮度、对比度、影调、曲线、HSL、通道、色轮、自然饱和度、饱和度、色温与暗角，支持画笔/径向/线性局部蒙版、污点修复及相机/胶片信息水印。
- **片边、日期与创意暗房。**
  - **片边与日期后背：** 按真实片基、齿孔、片边文字与格号印制 135、半格、XPan、645 至 6×9、6×12 与 6×17 画幅，或将拍摄日期曝印到底片之上。
  - **半格拼片与双重曝光：** 支持单格 135 胶片双帧拼片及双重曝光合成，各底片保留独立曝光、白平衡与印放参数。
- **图库与看片台。** 本地目录与会话管理，支持相册、评级、色标、变体、拖拽导入、跨照片复制/粘贴调色参数、冲洗/编辑页底部缩略图胶片条，以及按毫米真实比例排布和导出印样（Contact Sheet）的看片台。
- **导出与排版印张。** 支持全分辨率 **JPEG**、**PNG（8 位 / 16 位）**、**TIFF（16 位）**、**HEIF**、**16 位 DI TIFF** 与 **`.cube` 3D LUT**，可选 **sRGB**、**Display P3**、**Adobe RGB** 与 **ProPhoto RGB** 色彩空间；支持配方保存、批量无人值守导出及带纸张预设、边距和裁切线的**排版印张**输出。
- **四语界面。** 设置中即时切换 `English`、`简体中文`、`繁體中文` 与 `日本語`。

| RAW 解码 ⟷ 胶片与相纸 | 1:1 颗粒 |
|---|---|
| ![前后对比](screenshots/natural_halation.png) | ![1:1 颗粒](screenshots/physically_accurate_grain.png) |

## Windows 构建与测试（`app/SpektraLabWin/`）

需要 Visual Studio 2022（MSVC x64 工具链与 Windows SDK）及 CMake；其余依赖（`glslang`、Khronos Vulkan Headers、`LibRaw 0.22.2`、便携 `.NET 8.0 SDK`）由脚本自动拉取校验并放入 `build/deps/`：

```powershell
# 1. 拉取并校验固定版本依赖（glslang、Vulkan 头文件、LibRaw 0.22.2、.NET 8 SDK）
powershell -ExecutionPolicy Bypass -File app\SpektraLabWin\scripts\setup-windows-deps.ps1

# 2. 编译原生 C++20/Vulkan 引擎、着色器、静态 CRT 桥接库（spektralab_win_native.dll）与原生测试
powershell -ExecutionPolicy Bypass -File app\SpektraLabWin\scripts\build-engine.ps1 -Configuration Release -BuildWinApp -RunTests

# 3. 运行 .NET 8 xUnit 单元测试
build\deps\dotnet-sdk\dotnet.exe test app\SpektraLabWin\tests\SpektraLab.Tests\SpektraLab.Tests.csproj -c Release

# 4. 生成自包含便携发行目录及压缩包（build\SpektraLabWin-2.5.0-win-x64.zip）
powershell -ExecutionPolicy Bypass -File app\SpektraLabWin\scripts\build-windows.ps1 -SkipNativeBuild -Version 2.5.0
```

原生引擎独立编译说明及早期桌面前端覆盖情况见 [engine/WINDOWS.md](engine/WINDOWS.md) 与 [engine/WINDOWS_FEATURE_COVERAGE.md](engine/WINDOWS_FEATURE_COVERAGE.md)。

## macOS 构建说明（`app/SpektraLab/`）

上游 Mac Catalyst 应用位于 `app/SpektraLab/`，需要 Apple 芯片、macOS 14 或更高版本，以及带 Metal 工具链的 **Xcode 27 或更高版本**（`xcodebuild -downloadComponent MetalToolchain`）：

```bash
app/SpektraLab/tools/build_engine_mac.sh      # 为 Mac Catalyst 构建 SpektraLab 引擎、着色器与资源
cd app/SpektraLab
python3 gen_project.py                        # 按源码目录生成 SpektraLab.xcodeproj
xcodebuild -project SpektraLab.xcodeproj -scheme SpektraLab -configuration Debug \
    -destination 'platform=macOS,variant=Mac Catalyst' \
    -derivedDataPath build/DerivedData build
open build/DerivedData/Build/Products/Debug-maccatalyst/SpektraLab.app
```

- `cd app/SpektraLab && tools/selftest.sh` 运行模型与页面自检；`python3 tools/localization_check.py` 校验四语词表。
- 引擎一致性检验（`engine/tests/parity_*.py`）需在 `PYTHONPATH` 中提供上游 `spektrafilm` 检出，详见 [`docs/agents/BUILD-AND-TEST.md`](docs/agents/BUILD-AND-TEST.md)。

## 目录结构

| | |
|---|---|
| `app/SpektraLabWin/` | Windows 原生应用：WPF（.NET 8）、Direct3D 11 画布及 C++/Vulkan 桥接 |
| `app/SpektraLab/` | Mac 应用：Mac Catalyst 下的 SwiftUI、UIKit 与 Metal |
| `engine/` | SpektraLab 引擎：C++20、Metal/Vulkan 计算着色器与 C ABI（`spk_*`） |
| `engine/resources/` | 预烘焙常量、spektrafilm 的 28 款胶片与相纸配置、放大 LUT |
| `engine/resources_product/` | SpektraLab 自己的黑白胶片与相纸配置，以及 CineStill 800T |
| `vendor/spklib/` | macOS 图库助手，由 spklib 预编译 |
| `ARCHITECTURE.md` | 引擎的整体结构 |
| `AGENTS.md` | 开发约定与已排查记录 |

## 支持上游 SpektraLab

SpektraLab 免费且开源。如需支持上游作者（[JamesQiu2005/SpektraLab](https://github.com/JamesQiu2005/SpektraLab)），欢迎关注 App Store 上的 **SpektraLab iPhone 与 iPad 版**（优惠码 **25OFF** 可享 75 折）。

## 致谢与许可

**SpektraLab 引擎是基于 Andrea Volpato 的 spektrafilm（`GPL-3.0-or-later`）派生而来的实现。** 胶片过程模型、28 款实测彩色配置与放大 LUT 来自 [spektrafilm](https://github.com/andreavolpato/spektrafilm)。4 款黑白胶片配置与 Multigrade 相纸配置是 SpektraLab 自己的，依据厂商公开技术资料构建（`engine/resources_product/NOTICE.md`）。派生与修改说明见 `license/NOTICE.md`。

| | |
|---|---|
| 应用与引擎 | GPL-3.0-or-later（`license/LICENSE`） |
| spektrafilm 的胶片与相纸配置、放大 LUT | CC BY-SA 4.0（`license/SPEKTRAFILM_LICENSE.txt`） |
| metal-cpp | Apache-2.0 |
| 图库助手 spklib（macOS） | MIT，以预编译助手二进制随应用附带 |
| RAW 解码器 LibRaw | LGPL-2.1（LibRaw 为 LGPL-2.1 / CDDL-1.0 双许可）；macOS 端通过独立助手 `spkraw-host`（`vendor/libraw/`）调用，Windows 端由 LibRaw `0.22.2` 源码编译进 `spektralab_win_native.dll` |

<!-- 下方 spklib 链接要等该仓库公开后才能打开。 -->
macOS 版通过 spklib（MIT，`https://github.com/JamesQiu2005/SpektraLab_library`）只读读取 Capture One 目录；可选 LibRaw 解码器在 macOS 上链接进独立进程 `spkraw-host`，许可声明见 `vendor/libraw/` 与 `Licenses/`。

上游官方维护的 AtomGit 镜像见 [SpektraLab](https://atomgit.com/DomesticDragon05/SpektraLab)。

## 商标与非官方说明

本仓库为基于 [JamesQiu2005/SpektraLab](https://github.com/JamesQiu2005/SpektraLab) 的 **Windows x64 非官方个人 Fork**，与上游维护者无隶属或背书关系。

SpektraLab™ 与 SpektraLab 图标由广州松子智能技术服务有限公司管理，商标正在注册中。个人 Fork 中可保留原名与图标，但若面向公众二次分发独立构建（包括免费分发），应更换独立名称与图标，并明确说明基于 SpektraLab 的非官方派生性质。

Capture One 是 Capture One A/S 的商标。SpektraLab 与 spklib 与其无关联，也未获其认可；它们只读取目录，从不写入。SpektraLab 与 spektrafilm 项目无关联，也未获其认可。胶片与相纸名称是各自所有者的商标，仅用于说明配置依据的公开资料。
