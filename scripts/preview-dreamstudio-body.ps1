# 在独立的可编辑工作区预览新体型，不改动程序旁 data 或已编辑的预览文件。
[CmdletBinding()]
param([switch]$Review)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($Review) {
    # Keep the script compatible with Windows PowerShell's default encoding.
    $reviewFolder = Join-Path $root ([Uri]::UnescapeDataString('docs/%E7%89%88%E6%9C%AC%E5%BC%80%E5%8F%91/0.3.0/%E4%B8%89%E7%BB%B4%E5%8A%A9%E7%90%86/%E8%AE%B0%E5%BD%95/%E4%BD%93%E5%9E%8B%E7%B2%BE%E4%BF%AE'))
    Invoke-Item -LiteralPath $reviewFolder
    return
}

$assets = Join-Path $root 'res/DreamStudio'
$bin = Join-Path $root 'src/Netor.Model3D.DreamStudio/bin/Release/net10.0'
$exe = Join-Path $bin 'Netor.Model3D.DreamStudio.exe'
$workspace = Join-Path $root '.tmp/DreamStudio/body13/JiangxueNatural'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Release executable not found: $exe" }

$dll = Join-Path $bin 'Netor.Model3D.DreamStudio.dll'
$rendering = Join-Path $root 'src/Netor.Model3D.DreamStudio/Rendering'
if (Test-Path -LiteralPath $dll) {
    $built = (Get-Item -LiteralPath $dll).LastWriteTimeUtc
    if (Get-ChildItem -LiteralPath $rendering -Filter 'Figure*.cs' | Where-Object { $_.LastWriteTimeUtc -gt $built }) {
        Write-Warning 'Release predates the figure source. Use -Review for the saved candidate previews.'
    }
}

function Copy-IfMissing([string]$Source, [string]$Destination) {
    if (-not (Test-Path -LiteralPath $Destination)) {
        [IO.File]::Copy($Source, $Destination, $false)
    }
}

foreach ($sub in 'textures', 'catalog/parts', 'catalog/outfits', 'catalog/clips', 'exports') {
    [void][IO.Directory]::CreateDirectory((Join-Path $workspace $sub))
}
foreach ($name in 'body.json', 'studio.json') {
    Copy-IfMissing (Join-Path $assets "JiangxueNatural/$name") (Join-Path $workspace $name)
}
foreach ($id in 'skin', 'eye', 'brow', 'brow_lash', 'skin_blush', 'lip', 'nostril_detail') {
    Copy-IfMissing (Join-Path $assets "$id.png") (Join-Path $workspace "textures/$id.png")
}
Start-Process -FilePath $exe -WorkingDirectory $bin -ArgumentList ('"' + $workspace + '"') -PassThru
