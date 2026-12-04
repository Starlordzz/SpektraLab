# Bootstrap pinned Windows dependencies into a shared gitignored directory.
# Installs:
#   - glslang 16.6.0 (Windows x64)
#   - Khronos Vulkan-Headers (vulkan-sdk-1.4.341.0, b5c8f996196ba4aa6d8f97e52b5d3b6e70f7e4e2)
#   - LibRaw 0.22.2 (via engine/setup-libraw.ps1)
#   - Portable .NET 8.0 SDK (via official dotnet-install.ps1)
[CmdletBinding()]
param(
    [string]$DependencyDirectory = ''
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProgressPreference = 'SilentlyContinue'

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
New-Item -ItemType Directory -Force -Path $deps | Out-Null

function Get-PinnedZip {
    param([string]$Url, [string]$Name, [string]$Sha256)
    $zip = Join-Path $deps $Name
    if ((Test-Path -LiteralPath $zip) -and
        ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant() -eq $Sha256)) {
        return $zip
    }
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    Write-Host "Downloading $Name..."
    Invoke-WebRequest -Uri $Url -OutFile $zip
    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $Sha256) {
        Remove-Item -LiteralPath $zip -Force -ErrorAction SilentlyContinue
        throw "Checksum mismatch for $Url : expected $Sha256, got $actual"
    }
    return $zip
}

# 1. glslang 16.6.0
$glslangHome = Join-Path $deps 'glslang-16.6.0'
$glslangExe = Join-Path $glslangHome 'bin\glslang.exe'
if (-not (Test-Path -LiteralPath $glslangExe)) {
    $zip = Get-PinnedZip `
        'https://github.com/KhronosGroup/glslang/releases/download/16.6.0/glslang-16.6.0-windows-x86_64-release.zip' `
        'glslang-16.6.0-windows-x86_64-release.zip' `
        '82bf434e69b9bb4829de7e2b4bc2c5e7a7861e53d66cf75e5cc70f5f694a8d9b'
    Expand-Archive -LiteralPath $zip -DestinationPath $glslangHome -Force
}
if (-not (Test-Path -LiteralPath $glslangExe)) {
    throw "glslang.exe missing at $glslangExe"
}
Write-Output "glslang 16.6.0 OK: $glslangExe"

# 2. Vulkan-Headers (vulkan-sdk-1.4.341.0)
$vkHeaders = Join-Path $deps 'Vulkan-Headers'
$expectedVkCommit = 'b5c8f996196ba4aa6d8f97e52b5d3b6e70f7e4e2'
if (-not (Test-Path -LiteralPath (Join-Path $vkHeaders 'include\vulkan\vulkan_core.h'))) {
    if (Test-Path -LiteralPath $vkHeaders) { Remove-Item -LiteralPath $vkHeaders -Recurse -Force }
    Write-Output "Cloning Vulkan-Headers vulkan-sdk-1.4.341.0..."
    & git -c advice.detachedHead=false clone --quiet --depth 1 --branch vulkan-sdk-1.4.341.0 https://github.com/KhronosGroup/Vulkan-Headers.git $vkHeaders
    if ($LASTEXITCODE -ne 0) { throw "Vulkan-Headers clone exited $LASTEXITCODE" }
}
$vkHead = (& git -C $vkHeaders rev-parse HEAD).Trim()
if ($vkHead -ne $expectedVkCommit) {
    throw "Vulkan-Headers is at $vkHead, expected $expectedVkCommit"
}
Write-Output "Vulkan-Headers OK: $vkHeaders ($vkHead)"

# 3. LibRaw 0.22.2
$librawScript = Join-Path $RepoRoot 'engine\setup-libraw.ps1'
& $librawScript -DependencyDirectory $deps

# 4. Portable .NET 8.0 SDK
$dotnetDir = Join-Path $deps 'dotnet-sdk'
$dotnetExe = Join-Path $dotnetDir 'dotnet.exe'
$hasDotnet8 = $false
if (Test-Path -LiteralPath $dotnetExe) {
    $sdks = & $dotnetExe --list-sdks 2>$null
    if ($sdks -match '^8\.0\.') { $hasDotnet8 = $true }
}
if (-not $hasDotnet8) {
    New-Item -ItemType Directory -Force -Path $dotnetDir | Out-Null
    $installScript = Join-Path $deps 'dotnet-install.ps1'
    Write-Output "Downloading dotnet-install.ps1..."
    Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installScript
    Write-Output "Installing portable .NET 8.0 SDK into $dotnetDir..."
    & powershell -NoProfile -ExecutionPolicy Bypass -File $installScript -Channel 8.0 -InstallDir $dotnetDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet-install.ps1 exited $LASTEXITCODE" }
}
$dotnetVer = (& $dotnetExe --version).Trim()
if (-not ($dotnetVer -match '^8\.0\.')) {
    throw "Expected .NET 8.0.x SDK at $dotnetExe, got '$dotnetVer'"
}
Write-Output ".NET SDK OK: $dotnetExe ($dotnetVer)"
Write-Output "All Windows dependencies ready in $deps"
