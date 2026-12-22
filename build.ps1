[CmdletBinding()]
param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$dist = Join-Path $root "dist"
$out = Join-Path $dist "CodexHarbor.exe"

if (-not (Test-Path -LiteralPath $csc)) {
    throw "找不到 .NET Framework C# 编译器: $csc"
}

New-Item -ItemType Directory -Path $dist -Force | Out-Null

& $csc /nologo /codepage:65001 /target:exe /platform:anycpu /optimize+ `
    /out:$out `
    /reference:System.Web.Extensions.dll `
    /reference:Microsoft.CSharp.dll `
    (Join-Path $root "src\CodexHarbor.cs")

if ($LASTEXITCODE -ne 0) {
    throw "编译失败，exit=$LASTEXITCODE"
}

Write-Host "Built: $out ($Configuration)"
