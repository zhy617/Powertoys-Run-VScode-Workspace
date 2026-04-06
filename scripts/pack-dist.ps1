# Pack x64 and ARM64 Release outputs into dist/ as VSCodeWorkspace-v{version}-win-{rid}.zip
#
# -Version 会写入 src\...\plugin.json 的 "Version" 字段（仅在使用 -Build 时），再编译，
#   这样 PowerToys 里显示的插件版本与 zip 文件名一致。若只打包不构建，请自行保证已编译且
#   plugin.json 版本与 -Version 一致（否则会发出警告）。
#
# Usage: .\scripts\pack-dist.ps1 -Version 1.0.0
#        .\scripts\pack-dist.ps1 -Version v2.3.4 -Build
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string] $Version,

    [switch] $Build
)

$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$PluginRoot = Join-Path $RepoRoot 'src\Community.PowerToys.Run.Plugin.VSCodeWorkspaces'
$PluginJsonPath = Join-Path $PluginRoot 'plugin.json'
$DistDir = Join-Path $RepoRoot 'dist'

$Version = $Version.Trim().TrimStart('v')
if ([string]::IsNullOrWhiteSpace($Version)) {
    throw 'Version must not be empty.'
}

function Set-PluginJsonVersion {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,
        [Parameter(Mandatory = $true)]
        [string] $NewVersion
    )
    $raw = Get-Content -LiteralPath $Path -Raw -Encoding UTF8
    $pattern = '("Version"\s*:\s*")[^"]*(")'
    if (-not [regex]::IsMatch($raw, $pattern)) {
        throw "Could not find `"Version`" field in: $Path"
    }
    # 必须用 ${1}，否则版本以数字开头时会与 $1 连成 $11… 被误解析，且会损坏 JSON
    $replacement = '${1}' + $NewVersion + '${2}'
    $updated = [regex]::Replace($raw, $pattern, $replacement, 1)
    $utf8NoBom = New-Object System.Text.UTF8Encoding $false
    [System.IO.File]::WriteAllText($Path, $updated, $utf8NoBom)
}

if ($Build) {
    Set-PluginJsonVersion -Path $PluginJsonPath -NewVersion $Version
    Write-Host "Set plugin.json Version to $Version"
    Push-Location $PluginRoot
    try {
        dotnet build -c Release -p:Platform=x64
        dotnet build -c Release -p:Platform=ARM64
    }
    finally {
        Pop-Location
    }
}
else {
    if (Test-Path -LiteralPath $PluginJsonPath) {
        $pj = Get-Content -LiteralPath $PluginJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($pj.Version -ne $Version) {
            Write-Warning "plugin.json Version is '$($pj.Version)' but -Version is '$Version'. Zip names will use '$Version'. Use -Build to sync, or edit plugin.json / rebuild manually."
        }
    }
}

if (Test-Path -LiteralPath $DistDir) {
    Remove-Item -LiteralPath $DistDir -Recurse -Force
}
New-Item -ItemType Directory -Path $DistDir -Force | Out-Null

$x64Release = Join-Path $PluginRoot 'bin\x64\Release'
$arm64Release = Join-Path $PluginRoot 'bin\ARM64\Release'

$pairs = @(
    [pscustomobject]@{ ReleaseDir = $x64Release; Rid = 'win-x64' }
    [pscustomobject]@{ ReleaseDir = $arm64Release; Rid = 'win-arm64' }
)

foreach ($p in $pairs) {
    $releaseDir = $p.ReleaseDir
    if (-not (Test-Path -LiteralPath $releaseDir)) {
        throw "Release output not found (build Release first): $releaseDir"
    }
    $items = @(Get-ChildItem -LiteralPath $releaseDir -Force)
    if ($items.Count -eq 0) {
        throw "Release folder is empty: $releaseDir"
    }

    $zipName = "VSCodeWorkspace-v$Version-$($p.Rid).zip"
    $zipPath = Join-Path $DistDir $zipName
    $glob = Join-Path $releaseDir '*'
    Compress-Archive -Path $glob -DestinationPath $zipPath -Force
    Write-Host "Created: $zipPath"
}

Write-Host "Done. Output: $DistDir"
