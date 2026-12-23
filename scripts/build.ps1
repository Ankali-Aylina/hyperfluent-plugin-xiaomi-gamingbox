[CmdletBinding()]
param(
    [string]$HyperFluentRoot = "",
    [string]$OutputDirectory = "",
    [switch]$FetchUpstream,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$manifest = Get-Content (Join-Path $repo 'plugin.json') -Raw | ConvertFrom-Json
$version = $manifest.version
$upstreamUrl = 'https://github.com/xiaobaiwud12/HyperFluent.git'

function Test-HyperFluentRoot([string]$candidate) {
    if (-not $candidate) { return $false }
    return Test-Path -LiteralPath (Join-Path $candidate 'hardware\HyperFluent.Hardware.csproj')
}

function Get-PinnedCommit {
    $line = Get-Content (Join-Path $repo 'upstream-commit.txt') |
        ForEach-Object { $_.Trim() } |
        Where-Object { $_ -and -not $_.StartsWith('#') } |
        Select-Object -First 1
    if (-not $line) { throw 'upstream-commit.txt does not contain a commit SHA.' }
    return $line
}

$root = $null
if ($HyperFluentRoot) {
    if (-not (Test-HyperFluentRoot $HyperFluentRoot)) {
        throw "HyperFluentRoot does not contain hardware\HyperFluent.Hardware.csproj: $HyperFluentRoot"
    }
    $root = (Resolve-Path -LiteralPath $HyperFluentRoot).Path
}
elseif (-not $FetchUpstream) {
    foreach ($candidate in @((Join-Path $repo '..\HyperFluent'), (Join-Path $repo '.deps\HyperFluent'))) {
        if (Test-HyperFluentRoot $candidate) {
            $root = (Resolve-Path -LiteralPath $candidate).Path
            break
        }
    }
}

if (-not $root) {
    $deps = Join-Path $repo '.deps\HyperFluent'
    if (-not (Test-HyperFluentRoot $deps)) {
        $commit = Get-PinnedCommit
        if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
            throw 'git is required to fetch the pinned HyperFluent source. Pass -HyperFluentRoot with a local checkout instead.'
        }
        if (-not (Test-Path -LiteralPath (Split-Path -Parent $deps))) {
            New-Item -ItemType Directory -Path (Split-Path -Parent $deps) -Force | Out-Null
        }
        Write-Host "Fetching HyperFluent source (pinned $commit) ..."
        & git clone --filter=blob:none --no-checkout $upstreamUrl $deps
        if ($LASTEXITCODE -ne 0) { throw 'git clone failed.' }
        Push-Location $deps
        try {
            & git checkout $commit
            if ($LASTEXITCODE -ne 0) { throw "git checkout $commit failed." }
        }
        finally { Pop-Location }
    }
    if (-not (Test-HyperFluentRoot $deps)) {
        throw 'Could not resolve the HyperFluent source. Use -HyperFluentRoot or -FetchUpstream.'
    }
    $root = (Resolve-Path -LiteralPath $deps).Path
}

if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'dist' }
if (-not (Test-Path -LiteralPath $OutputDirectory)) {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
}

$hyperFluentProperty = "-p:HyperFluentRoot=$root"
Write-Host "HyperFluent source: $root"

if (-not $SkipTests) {
    Write-Host 'Running GamingBox tests ...'
    & dotnet run --project (Join-Path $repo 'tests\HyperFluent.GamingBoxTests.csproj') -c Release --nologo $hyperFluentProperty
    if ($LASTEXITCODE -ne 0) { throw 'GamingBox tests failed.' }
}

Write-Host 'Building plugin ...'
& dotnet build (Join-Path $repo 'src\HyperFluent.XiaomiGamingBox.csproj') -c Release --nologo $hyperFluentProperty
if ($LASTEXITCODE -ne 0) { throw 'Plugin build failed.' }

$builtDll = Join-Path $repo 'src\bin\Release\net10.0-windows\HyperFluent.XiaomiGamingBox.dll'
if (-not (Test-Path -LiteralPath $builtDll)) { throw "Built plugin DLL not found: $builtDll" }

$stage = Join-Path $OutputDirectory "XiaomiGamingBox-$version"
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null
foreach ($name in @('plugin.json', 'README.md', 'PROTOCOL.md', 'confirmation.png', 'cancelled.png')) {
    Copy-Item -LiteralPath (Join-Path $repo $name) -Destination $stage
}
Copy-Item -LiteralPath $builtDll -Destination $stage

$zip = Join-Path $OutputDirectory "XiaomiGamingBox-$version.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal

$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
Write-Host ''
Write-Host "Package: $zip"
Write-Host "SHA256:  $hash"
Write-Host "Files:   $((Get-ChildItem -LiteralPath $stage).Count)"
