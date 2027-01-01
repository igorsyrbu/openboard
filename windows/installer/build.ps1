# Builds the OpenBoard Windows setup installer with Inno Setup 6.3+.
# Compatible with Windows PowerShell 5.1 and PowerShell 7+.
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,

    [ValidateSet('x64', 'arm64')]
    [string]$Arch = 'x64',

    [Parameter(Mandatory = $true)]
    [string]$Source,

    [string]$Output
)

$ErrorActionPreference = 'Stop'

if (-not $Output) {
    $Output = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'dist'
}

$iscc = $null
$cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
if ($cmd) {
    $iscc = $cmd.Source
}
if (-not $iscc) {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) {
            $iscc = $candidate
            break
        }
    }
}
if (-not $iscc) {
    throw "Inno Setup 6 (ISCC.exe) was not found. Install it with 'winget install JRSoftware.InnoSetup' or 'choco install innosetup'."
}

$src = (Resolve-Path -Path $Source).Path
if (-not (Test-Path -Path $src -PathType Container)) {
    throw "Source folder not found: $src"
}

if (-not (Test-Path -Path $Output)) {
    New-Item -ItemType Directory -Force -Path $Output | Out-Null
}
$out = (Resolve-Path -Path $Output).Path

$iss = Join-Path $PSScriptRoot 'OpenBoard.iss'
& $iscc /Qp "/DAppVersion=$Version" "/DArch=$Arch" "/DSourceDir=$src" "/DOutputDir=$out" "$iss"
if ($LASTEXITCODE -ne 0) {
    throw "ISCC failed with exit code $LASTEXITCODE."
}

$result = Join-Path $out "OpenBoard-$Version-windows-$Arch-setup.exe"
Write-Output $result
