[CmdletBinding()]
param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$exe = Join-Path $root "dist\CodexHarbor.exe"

if (-not (Test-Path -LiteralPath $exe)) {
    throw "先运行 build.ps1"
}

$stage = Join-Path $root "dist\package"
$fullRoot = [System.IO.Path]::GetFullPath($root)
$fullStage = [System.IO.Path]::GetFullPath($stage)
$rootPrefix = $fullRoot.TrimEnd([System.IO.Path]::DirectorySeparatorChar) +
    [System.IO.Path]::DirectorySeparatorChar
if (-not $fullStage.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "拒绝清理工作区外的打包目录: $fullStage"
}
if (Test-Path -LiteralPath $stage) {
    [System.IO.Directory]::Delete($fullStage, $true)
}

New-Item -ItemType Directory -Path $stage -Force | Out-Null
Copy-Item -LiteralPath $exe -Destination (Join-Path $stage "CodexHarbor.exe")
Copy-Item -Path (Join-Path $root "*.cmd") -Destination $stage
Copy-Item -LiteralPath (Join-Path $root "README.md") -Destination $stage

$zip = Join-Path $root ("dist\codex-harbor-" + $Version + ".zip")
if (Test-Path -LiteralPath $zip) {
    Remove-Item -LiteralPath $zip -Force
}

Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip -CompressionLevel Optimal
Write-Host "Package: $zip"
