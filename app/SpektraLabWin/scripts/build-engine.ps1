[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug', 'RelWithDebInfo')]
    [string]$Configuration = 'Release',
    [string]$BuildDirectory = '',
    [string]$DependencyDirectory = '',
    [switch]$BuildWinApp,
    [switch]$BuildDesktop,
    [switch]$RunTests,
    [switch]$Fresh
)

$ErrorActionPreference = 'Stop'

$RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
if (-not $DependencyDirectory) {
    $parentDir = Split-Path -Parent $RepoRoot
    $grandParentDir = Split-Path -Parent $parentDir
    if ((Split-Path -Leaf $parentDir) -eq 'worktrees' -and (Split-Path -Leaf $grandParentDir) -eq '.claude') {
        $mainRoot = Split-Path -Parent $grandParentDir
        $DependencyDirectory = Join-Path $mainRoot 'build\deps'
    } else {
        $DependencyDirectory = Join-Path $RepoRoot 'build\deps'
    }
}
$deps = [IO.Path]::GetFullPath($DependencyDirectory)

if (-not $BuildDirectory) {
    $BuildDirectory = Join-Path $RepoRoot ("build\win-msvc-" + $Configuration.ToLowerInvariant())
}
$buildDir = [IO.Path]::GetFullPath($BuildDirectory)

# Locate vcvars64.bat
$vcvars = $null
$vswhere = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe'
if (Test-Path -LiteralPath $vswhere) {
    $vsRoot = (& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null | Select-Object -First 1)
    if ($vsRoot) {
        $cand = Join-Path $vsRoot 'VC\Auxiliary\Build\vcvars64.bat'
        if (Test-Path -LiteralPath $cand) { $vcvars = $cand }
    }
}
if (-not $vcvars) {
    foreach ($ed in @('BuildTools', 'Community', 'Professional', 'Enterprise')) {
        $cand = "C:\Program Files (x86)\Microsoft Visual Studio\2022\$ed\VC\Auxiliary\Build\vcvars64.bat"
        if (Test-Path -LiteralPath $cand) { $vcvars = $cand; break }
    }
}
if (-not $vcvars) { throw "vcvars64.bat not found" }

# Import MSVC x64 environment
$envLines = & cmd.exe /d /s /c """$vcvars"" >nul && set"
if ($LASTEXITCODE -ne 0) { throw "vcvars64.bat failed with exit code $LASTEXITCODE" }
foreach ($line in $envLines) {
    $eq = $line.IndexOf('=')
    if ($eq -gt 0) {
        $k = $line.Substring(0, $eq)
        $v = $line.Substring($eq + 1)
        [Environment]::SetEnvironmentVariable($k, $v, 'Process')
    }
}

# Locate CMake and Ninja
$cmake = (Get-Command cmake.exe -ErrorAction SilentlyContinue).Source
if (-not $cmake -and (Test-Path -LiteralPath 'D:\dev\cmake\bin\cmake.exe')) { $cmake = 'D:\dev\cmake\bin\cmake.exe' }
if (-not $cmake) { throw "cmake.exe not found" }
$ctest = Join-Path (Split-Path -Parent $cmake) 'ctest.exe'

$ninja = (Get-Command ninja.exe -ErrorAction SilentlyContinue).Source
if (-not $ninja) {
    $vsBase = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $vcvars)))
    $vsNinja = Join-Path $vsBase 'Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe'
    if (Test-Path -LiteralPath $vsNinja) { $ninja = $vsNinja }
}
if (-not $ninja) { throw "ninja.exe not found" }

$vkHeaders = Join-Path $deps 'Vulkan-Headers\include'
$glslang = Join-Path $deps 'glslang-16.6.0\bin\glslang.exe'
$libraw = Join-Path $deps 'LibRaw-0.22.2'
foreach ($req in @($vkHeaders, $glslang, $libraw)) {
    if (-not (Test-Path -LiteralPath $req)) {
        throw "Missing dependency $req. Run app/SpektraLabWin/scripts/setup-windows-deps.ps1 first."
    }
}

if ($Fresh -and (Test-Path -LiteralPath $buildDir)) {
    Remove-Item -LiteralPath $buildDir -Recurse -Force
}

$desktopOpt = if ($BuildDesktop) { 'ON' } else { 'OFF' }
$winAppOpt = if ($BuildWinApp) { 'ON' } else { 'OFF' }
$testOpt = if ($RunTests -or -not $BuildWinApp) { 'ON' } else { 'OFF' }

$configureArgs = @(
    '-S', $RepoRoot,
    '-B', $buildDir,
    '-G', 'Ninja',
    "-DCMAKE_MAKE_PROGRAM=$ninja",
    "-DCMAKE_BUILD_TYPE=$Configuration",
    "-DSPEKTRALAB_VULKAN_HEADERS=$vkHeaders",
    "-DSPEKTRALAB_GLSLANG=$glslang",
    "-DSPEKTRALAB_LIBRAW_SOURCE=$libraw",
    '-DSPEKTRALAB_REQUIRE_VULKAN=ON',
    '-DSPEKTRALAB_LIBRAW_OPENMP=OFF',
    '-DSPEKTRALAB_BUILD_NATIVE_RAW=ON',
    '-DSPEKTRALAB_BUILD_HOST=OFF',
    "-DSPEKTRALAB_BUILD_DESKTOP=$desktopOpt",
    "-DSPEKTRALAB_BUILD_WIN_APP=$winAppOpt",
    "-DBUILD_TESTING=$testOpt",
    '-DCMAKE_C_FLAGS=/utf-8',
    '-DCMAKE_CXX_FLAGS=/utf-8 /EHsc'
)

# The portable app ships the native DLL beside the self-contained .NET runtime.
# Match the CRT across the DLL and its static C/C++ libraries.
$runtime = if ($BuildWinApp) { 'MultiThreaded$<$<CONFIG:Debug>:Debug>' } else { 'MultiThreaded$<$<CONFIG:Debug>:Debug>DLL' }
$configureArgs += "-DCMAKE_MSVC_RUNTIME_LIBRARY=$runtime"

Write-Host "Configuring CMake ($Configuration) into $buildDir..."
& $cmake @configureArgs
if ($LASTEXITCODE -ne 0) { throw "CMake configure failed ($LASTEXITCODE)" }

Write-Host "Building..."
& $cmake --build $buildDir --parallel
if ($LASTEXITCODE -ne 0) { throw "CMake build failed ($LASTEXITCODE)" }

if ($RunTests) {
    Write-Host "Running CTest on local GPU..."
    & $ctest --test-dir $buildDir --output-on-failure
    if ($LASTEXITCODE -ne 0) { throw "CTest failed ($LASTEXITCODE)" }
}

Write-Host "Engine build succeeded: $buildDir"
