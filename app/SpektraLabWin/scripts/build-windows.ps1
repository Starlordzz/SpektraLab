[CmdletBinding()]
param(
    [switch]$SkipNativeBuild,
    [string]$Version = '2.5.0',
    [string]$OutputDirectory = '',
    [string]$DependencyDirectory = ''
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

if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $RepoRoot 'build\SpektraLabWin-Release'
}
$outDir = [IO.Path]::GetFullPath($OutputDirectory)

$dotnetCand = Join-Path $deps 'dotnet-sdk\dotnet.exe'
if (Test-Path -LiteralPath $dotnetCand) {
    $dotnet = $dotnetCand
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    $env:DOTNET_MULTILEVEL_LOOKUP = '0'
} else {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $cmd) { throw "Could not find dotnet SDK at '$dotnetCand' or on PATH." }
    $dotnet = $cmd.Source
}

if (-not $SkipNativeBuild) {
    Write-Host "Building native C++/Vulkan/D3D11 engine (Release)..."
    & (Join-Path $PSScriptRoot 'build-engine.ps1') -Configuration Release -BuildWinApp -DependencyDirectory $deps
    if ($LASTEXITCODE -ne 0) { throw "Native engine build failed ($LASTEXITCODE)." }
}

if (Test-Path -LiteralPath $outDir) {
    Remove-Item -LiteralPath $outDir -Recurse -Force
}
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

$csproj = Join-Path $RepoRoot 'app\SpektraLabWin\src\SpektraLab.App\SpektraLab.App.csproj'
Write-Host "Publishing self-contained Windows x64 package to $outDir..."
& $dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false --disable-build-servers -nodeReuse:false -o $outDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }

# Defensive resource staging so portable zip always carries every required asset
$nativeRoot = Join-Path $RepoRoot 'build\win-msvc-release\engine'
$dllSrc = Join-Path $nativeRoot 'win_native\spektralab_win_native.dll'
if ((Test-Path -LiteralPath $dllSrc) -and -not (Test-Path -LiteralPath (Join-Path $outDir 'spektralab_win_native.dll'))) {
    Copy-Item -LiteralPath $dllSrc -Destination (Join-Path $outDir 'spektralab_win_native.dll') -Force
}

$engResSrc = Join-Path $nativeRoot 'resources'
$engResDst = Join-Path $outDir 'EngineResources'
if ((Test-Path -LiteralPath $engResSrc) -and -not (Test-Path -LiteralPath (Join-Path $engResDst 'spektralab_constants.bin'))) {
    Copy-Item -Path $engResSrc -Destination $engResDst -Recurse -Force
}

$resDst = Join-Path $outDir 'Resources'
New-Item -ItemType Directory -Path $resDst -Force | Out-Null
$coreResSrc = Join-Path $RepoRoot 'app\SpektraLabWin\src\SpektraLab.Core\Resources'
Get-ChildItem -Path $coreResSrc -Filter 'Strings.*.json' -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $resDst $_.Name) -Force
}
Copy-Item -LiteralPath (Join-Path $coreResSrc 'StockDescriptions.json') -Destination (Join-Path $resDst 'StockDescriptions.json') -Force
foreach ($macAsset in @('StockCatalog.json', 'DIView-Cineon-to-ProPhoto.cube')) {
    $src = Join-Path $RepoRoot "app\SpektraLab\Resources\$macAsset"
    $dst = Join-Path $resDst $macAsset
    if ((Test-Path -LiteralPath $src) -and -not (Test-Path -LiteralPath $dst)) {
        Copy-Item -LiteralPath $src -Destination $dst -Force
    }
}

$licSrc = Join-Path $RepoRoot 'LICENSE'
$licDst = Join-Path $outDir 'Licenses'
if (Test-Path -LiteralPath $licSrc) {
    New-Item -ItemType Directory -Path $licDst -Force | Out-Null
    Get-ChildItem -Path $licSrc -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $licDst $_.Name) -Force
    }
}

# Strip symbol PDBs to keep portable zip compact
Get-ChildItem -Path $outDir -Filter '*.pdb' -Recurse -File | Remove-Item -Force

$requiredFiles = @(
    'SpektraLab.exe',
    'spektralab_win_native.dll',
    'EngineResources\spektralab_constants.bin',
    'EngineResources\PRODUCT_PROFILES_NOTICE.md',
    'Resources\StockCatalog.json',
    'Resources\StockDescriptions.json',
    'Resources\Strings.en.json',
    'Resources\Strings.zh-Hans.json',
    'Resources\Strings.zh-Hant.json',
    'Resources\Strings.ja.json',
    'Resources\DIView-Cineon-to-ProPhoto.cube',
    'Licenses\LICENSE',
    'Licenses\NOTICE.md',
    'Licenses\SPEKTRAFILM_LICENSE.txt'
)

foreach ($rel in $requiredFiles) {
    $full = Join-Path $outDir $rel
    if (-not (Test-Path -LiteralPath $full)) {
        throw "Required package artifact missing: $full"
    }
}

$zipPath = Join-Path $RepoRoot "build\SpektraLabWin-$Version-win-x64.zip"
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}
Write-Host "Compressing portable archive to $zipPath..."
Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -Force

$zipMb = [Math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 2)
Write-Host "Packaged folder : $outDir"
Write-Host "Portable archive: $zipPath ($zipMb MB)"
