# Read-only validation of the Windows single-file distribution. Pass the EXE
# digest from a separately trusted build log or release entry, not from the ZIP.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Folder,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$ExpectedSha256,
    [ValidatePattern('^[a-fA-F0-9]{7,40}$')][string]$Commit,
    [switch]$AllowUnsignedPreview,
    [switch]$AllowUnsignedRelease
)
$ErrorActionPreference = "Stop"
$binary = Get-Item -LiteralPath (Join-Path $Folder "Groundfly.exe")
$actual = (Get-FileHash -LiteralPath $binary.FullName -Algorithm SHA256).Hash
$manifest = (Get-Content -LiteralPath (Join-Path $Folder "SHA256SUMS.txt") -Raw).Trim()
if ($actual -ne $ExpectedSha256 -or $manifest -ne "$actual  Groundfly.exe") {
    throw "Executable digest differs from the expected build or the package manifest."
}
$stream = $binary.OpenRead()
try {
    $reader = [System.IO.BinaryReader]::new($stream)
    if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Missing Windows executable header." }
    $stream.Position = 0x3c
    $stream.Position = $reader.ReadUInt32()
    if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
        throw "Expected a Windows x64 executable."
    }
} finally { $stream.Dispose() }

$version = $binary.VersionInfo.ProductVersion
$release = ($version -split '\+')[0]
$start = Get-Content -LiteralPath (Join-Path $Folder "START.txt") -TotalCount 1
if ($binary.VersionInfo.ProductName -ne "Groundfly" -or !$version -or
    $start -cne "Groundfly $release    Windows x64" -or
    ($release -match '^\d+\.\d+\.\d+$' -and $binary.VersionInfo.FileVersion -ne "$release.0")) {
    throw "Package instructions and executable version disagree."
}
if ($Commit -and $version -notmatch ('\+' + $Commit)) { throw "Wrong source revision." }
$signature = Get-AuthenticodeSignature -LiteralPath $binary.FullName
if ($signature.Status -eq "Valid") {
    Write-Host "Valid Authenticode signature from $($signature.SignerCertificate.Subject)"
} elseif ($AllowUnsignedPreview -and $signature.Status -eq "NotSigned" -and $version -match '-preview\.\d+(\+|$)') {
    Write-Host "Unsigned preview. No publisher identity is certified."
} elseif ($AllowUnsignedRelease -and $signature.Status -eq "NotSigned" -and
    $Commit -match '^[0-9a-f]{40}$' -and $version -match ('^\d+\.\d+\.\d+\+' + $Commit + '$')) {
    Write-Host "Unsigned release. The executable digest and full source revision match. No publisher identity is certified."
} else {
    throw "Authenticode validation failed ($($signature.Status))."
}
Write-Host "PASS / Windows x64 version $version and executable SHA-256 match."
