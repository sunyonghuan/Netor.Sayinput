#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Position = 0)][string[]]$Path,
    [switch]$Workbench,
    [switch]$ReadOnly
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root 'src/Netor.Model3D.DreamStudio/bin/Release/net10.0'
$exe = Join-Path $bin 'Netor.Model3D.DreamStudio.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Release executable not found: $exe" }
if ($ReadOnly -and -not $Workbench) { throw '-ReadOnly requires -Workbench.' }
$mode = '--mesh'
if ($Workbench) {
    $mode = if ($ReadOnly) { '--studio-mesh' } else { '--shape-mesh' }
    if (-not $PSBoundParameters.ContainsKey('Path')) {
        $installed = Join-Path $bin 'models/02-Hairless.obj'
        if (Test-Path -LiteralPath $installed -PathType Leaf) {
            $Path = @($installed)
        } else {
            $Path = @(Join-Path $root '.tmp/DreamStudio/mesh-review/result/02-Hairless.obj')
        }
    }
    if ($Path.Count -ne 1) { throw 'Supply exactly one local OBJ for -Workbench.' }
    # Older builds ignore unknown flags and may initialize the editable workspace.
    $dll = Join-Path $bin 'Netor.Model3D.DreamStudio.dll'
    $entry = Join-Path $root 'src/Netor.Model3D.DreamStudio/Program.cs'
    if (-not (Test-Path -LiteralPath $dll -PathType Leaf) -or
        (Get-Item -LiteralPath $dll).LastWriteTimeUtc -lt (Get-Item -LiteralPath $entry).LastWriteTimeUtc) {
        throw 'Release is missing or older than the workbench entry point. Rebuild before using -Workbench.'
    }
} elseif (-not $Path) {
    $meshDir = Join-Path $root '.tmp/DreamStudio/mesh-review/result'
    $Path = @('02-Hairless.obj', '01-NoOrnament.obj', '00-Original.obj') |
        ForEach-Object { Join-Path $meshDir $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
}
if (-not $Path -or $Path.Count -gt 8) { throw 'Supply 1 to 8 local OBJ paths with -Path.' }
$files = foreach ($name in $Path) {
    if ($name -match '^[\\/]{2}' -or [IO.Path]::GetExtension($name) -ine '.obj') { throw 'Local OBJ files only.' }
    $resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($name)
    if ($resolved -match '^[\\/]{2}' -or ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($resolved))).DriveType -eq 'Network') {
        throw 'Local OBJ files only.'
    }
    $item = Get-Item -LiteralPath $name
    if ($item.PSIsContainer -or $item.PSProvider.Name -ne 'FileSystem') { throw 'Expected a local file.' }
    '"' + $item.FullName + '"'
}
Start-Process -FilePath $exe -WorkingDirectory $bin -ArgumentList ($mode + ' ' + ($files -join ' ')) -PassThru
