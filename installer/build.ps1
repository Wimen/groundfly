#Requires -Version 7.4
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use Windows x64 PowerShell.' }

$repo = Split-Path $PSScriptRoot -Parent
$inputDir = Join-Path $repo 'artifacts/app'
$outputDir = Join-Path $repo 'artifacts/installer'
$app = Get-Item -LiteralPath (Join-Path $inputDir 'Groundfly.exe')
$digest = (Get-FileHash -LiteralPath $app.FullName -Algorithm SHA256).Hash
$commit = git -C $repo rev-parse --verify HEAD
if ($LASTEXITCODE -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'No source revision for the package.' }
& (Join-Path $repo 'scripts/verify-windows.ps1') -Folder $inputDir -ExpectedSha256 $digest -Commit $commit -AllowUnsignedRelease
$version = ($app.VersionInfo.ProductVersion -split '\+')[0]
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part Groundfly release version.' }

function Test-GroundflyCompiler([string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    $v = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    # Some ISCC builds lack numeric file metadata. The script also checks
    # PREPROCVER against the version compiled into the actual engine.
    if (!$v.FileMajorPart) { return $true }
    return $v.FileMajorPart -eq 6 -and $v.FileMinorPart -eq 7 -and $v.FileBuildPart -eq 1
}

# The hosted image already includes ISCC. If the image changes, fetch only
# the upstream compiler release whose hash was pinned from Microsoft's manifest.
$compiler = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6\ISCC.exe'
$scratch = $null
try {
    if (!(Test-GroundflyCompiler $compiler)) {
        if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
            $env:GITHUB_REPOSITORY -ne 'Wimen/groundfly' -or $env:GITHUB_WORKFLOW -ne 'Windows validation') {
            throw 'Install Inno Setup 6.7.1 in its default Program Files (x86) location.'
        }
        $scratch = [IO.Directory]::CreateTempSubdirectory('Groundfly-inno-')
        $bootstrap = Join-Path $scratch.FullName 'innosetup-6.7.1.exe'
        $portable = Join-Path $scratch.FullName 'compiler'
        $url = 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_1/innosetup-6.7.1.exe'
        $sha256 = '4d11e8050b6185e0d49bd9e8cc661a7a59f44959a621d31d11033124c4e8a7b0'
        Invoke-WebRequest -Uri $url -OutFile $bootstrap -TimeoutSec 90
        if ((Get-FileHash -LiteralPath $bootstrap -Algorithm SHA256).Hash -ne $sha256) {
            throw 'Unexpected Inno Setup installer digest.'
        }
        $flags = '/CURRENTUSER /PORTABLE=1 /SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /DIR="' + $portable + '"'
        $process = Start-Process -FilePath $bootstrap -ArgumentList $flags -PassThru -NoNewWindow -Wait
        $compiler = Join-Path $portable 'ISCC.exe'
        if ($process.ExitCode -ne 0 -or !(Test-GroundflyCompiler $compiler)) {
            throw 'Could not prepare the verified portable Inno Setup 6.7.1 compiler.'
        }
    }
    Write-Host "Building Groundfly $version with Inno Setup 6.7.1"
    & $compiler /Q "/DAppVersion=$version" (Join-Path $PSScriptRoot 'Groundfly.iss')
    if ($LASTEXITCODE) { throw "Inno Setup failed with exit code $LASTEXITCODE." }
} finally {
    if ($scratch) { $scratch.Delete($true) }
}

$setup = Get-Item -LiteralPath (Join-Path $outputDir 'Groundfly-Setup.exe')
$meta = [Diagnostics.FileVersionInfo]::GetVersionInfo($setup.FullName)
# Inno Setup reserves fixed-width fields in the loader's version resource.
Write-Host "Setup resource product=[$($meta.ProductName)] description=[$($meta.FileDescription)] version=[$($meta.ProductVersion)]"
if (([string]$meta.ProductName).Trim() -cne 'Groundfly' -or
    ([string]$meta.FileDescription).Trim() -cne 'Groundfly Setup' -or
    ([string]$meta.ProductVersion).Trim() -cne $version -or
    "$($meta.FileMajorPart).$($meta.FileMinorPart).$($meta.FileBuildPart)" -ne $version) {
    throw 'Unexpected setup product, description or file version.'
}
if ((Get-FileHash -LiteralPath $app.FullName -Algorithm SHA256).Hash -ne $digest) {
    throw 'Packaging changed the portable executable.'
}
$hash = (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  Groundfly-Setup.exe" | Set-Content -LiteralPath (Join-Path $outputDir 'SHA256SUMS.txt') -Encoding ascii
Write-Host "Groundfly-Setup.exe SHA256 $hash"
