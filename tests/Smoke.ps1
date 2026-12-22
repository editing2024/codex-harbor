[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root "dist\CodexHarbor.exe"

if (-not (Test-Path -LiteralPath $exe)) {
    throw "先运行 build.ps1"
}

& $exe help | Out-String | Write-Host
if ($LASTEXITCODE -ne 0) {
    throw "help 失败"
}

$dest = Join-Path $env:TEMP ("codex-harbor-smoke-" + [guid]::NewGuid().ToString("N"))
try {
    & $exe status --dest $dest | Out-String | Write-Host
    if ($LASTEXITCODE -ne 0) {
        throw "status 失败"
    }
}
finally {
    if (Test-Path -LiteralPath $dest) {
        Remove-Item -LiteralPath $dest -Recurse -Force
    }
}

Write-Host "Smoke test passed."
