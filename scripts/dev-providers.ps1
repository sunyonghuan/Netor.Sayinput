#Requires -Version 7.0
<#
.SYNOPSIS
    为宿主 RID 发布 speechs/ 下所有供应商子进程，供 dotnet run / F5 调试使用。

.DESCRIPTION
开发期跑起来看不到供应商下拉，最常见的原因是仓库里没有 speechs/<id>/<rid>/<段名>(.exe)：
    ManifestValidator 规则 13 判定入口缺失 → 该供应商按不可用处理 → 设置页不渲染字段表单。

    本脚本只发布宿主 RID（交叉产物无法在本机执行），产物写入 speechs/<id>/<rid>/，
    与 release.ps1 的落盘位置一致；这些文件已被 .gitignore 忽略，不入库。

.PARAMETER ProviderId
    只发布指定供应商，可重复。缺省发布 speechs/ 下全部带 manifest.json 的供应商。

.PARAMETER Force
    即使目标已存在也重新发布。缺省跳过已存在的产物。

.EXAMPLE
    pwsh scripts/dev-providers.ps1

.EXAMPLE
    pwsh scripts/dev-providers.ps1 -ProviderId mosslive -Force
#>
[CmdletBinding()]
param(
    [string[]] $ProviderId = @(),
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Root = Split-Path -Parent $PSScriptRoot
$SpeechsRoot = Join-Path $Root 'speechs'

function Write-Step([string] $text) { Write-Host "==> $text" -ForegroundColor Cyan }
function Write-Ok([string] $text) { Write-Host "  ok  $text" -ForegroundColor Green }
function Write-Warn2([string] $text) { Write-Host "  !   $text" -ForegroundColor Yellow }
function Fail([string] $text) { Write-Host "  x   $text" -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------- 宿主 RID

function Resolve-HostRid {
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture
    if ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Windows)) {
        if ($arch -eq 'X64') { return 'win-x64' }
    }
    elseif ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::OSX)) {
        if ($arch -eq 'X64') { return 'osx-x64' }
        if ($arch -eq 'Arm64') { return 'osx-arm64' }
    }
    elseif ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Linux)) {
        if ($arch -eq 'X64') { return 'linux-x64' }
        if ($arch -eq 'Arm64') { return 'linux-arm64' }
    }
    Fail "无法映射宿主平台（$( $arch )）到受支持的 RID"
}

# ---------------------------------------------------------------- 工程定位

function Get-ProviderProject([string] $id) {
    # 与 release.ps1 同一约定：连字符分段转 PascalCase。
    $suffix = (($id -split '-') | ForEach-Object { if ($_) { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) } }) -join ''
    $csproj = Join-Path $Root "src/providers/Netor.Sayinput.Providers.$suffix/Netor.Sayinput.Providers.$suffix.csproj"
    if (-not (Test-Path -LiteralPath $csproj)) { Fail "供应商 $id 的工程不存在：$csproj" }
    return $csproj
}

function Get-ProviderExecutableBase([string] $id) {
    # 可执行体名 = provider id 的连字符分段逐段首字母大写后拼接（05 §3.2）：
    # echo -> Echo；mosslive -> Mosslive；qianwen-asr -> QianwenAsr。
    # 与 Get-ProviderProject 的工程名推导同一条规则，两边漂移会导致找不到刚发布的产物。
    return ((($id -split '-') | ForEach-Object { if ($_) { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) } }) -join '')
}

function Get-ProviderExecutableName([string] $id, [string] $rid) {
    $base = Get-ProviderExecutableBase $id
    if ($rid.StartsWith('win')) { return "$base.exe" }
    return $base
}

# ---------------------------------------------------------------- 发布

$hostRid = Resolve-HostRid


if (-not (Test-Path -LiteralPath $SpeechsRoot)) { Fail "speechs/ 不存在：$SpeechsRoot" }

if ($ProviderId.Count -gt 0) {
    $ids = @($ProviderId)
}
else {
    $ids = @(Get-ChildItem -LiteralPath $SpeechsRoot -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'manifest.json') } |
        Select-Object -ExpandProperty Name | Sort-Object)
}

if ($ids.Count -eq 0) { Fail 'speechs/ 下没有带 manifest.json 的供应商' }

Write-Step "为 $hostRid 发布供应商子进程（$( $ids -join ', ' )）"

$published = 0
$skipped = 0

foreach ($id in $ids) {
    $providerDir = Join-Path $SpeechsRoot $id
    $manifestPath = Join-Path $providerDir 'manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) { Fail "$id 缺 manifest.json：$manifestPath" }

    $ridDir = Join-Path $providerDir $hostRid
    $exeName = Get-ProviderExecutableName $id $hostRid
    $exePath = Join-Path $ridDir $exeName

    if ((Test-Path -LiteralPath $exePath) -and -not $Force) {
        Write-Warn2 "$id/$hostRid 已存在，跳过（要重发加 -Force）"
        $skipped++
        continue
    }

    $csproj = Get-ProviderProject $id
    $stagingDir = Join-Path $Root '.tmp/dev-providers'
    $outDir = Join-Path (Join-Path $stagingDir $id) $hostRid
    if (Test-Path -LiteralPath $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null

    Write-Step "$id/$hostRid 发布中"
    $args = @(
        'publish', $csproj,
        '-c', 'Release',
        '-r', $hostRid,
        '--self-contained', 'true',
        '-p:PublishAot=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-o', $outDir,
        '-nologo'
    )
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { Fail "$id/$hostRid 发布失败（dotnet publish 退出码 $LASTEXITCODE）" }

    $produced = Join-Path $outDir $exeName
    if (-not (Test-Path -LiteralPath $produced)) { Fail "$id/$hostRid 未产出 $exeName" }

    # 05 §9.4 第 5 项：必须是自包含单文件，同目录不得残留托管运行时。
    $stray = @(Get-ChildItem -LiteralPath $outDir -Recurse -File |
        Where-Object { $_.Name -match '\.(dll|deps\.json|runtimeconfig\.json)$' -or $_.Name -match '^hostfxr' })
    if ($stray.Count -gt 0) {
        Fail "$id/$hostRid 产物含托管运行时/程序集（$( $stray.Name -join ', ')），不是 Native AOT 单文件"
    }

    New-Item -ItemType Directory -Path $ridDir -Force | Out-Null
    Copy-Item -LiteralPath $produced -Destination $exePath -Force
    Write-Ok "$id/$hostRid -> speechs/$id/$hostRid/$exeName（$( '{0:N2}' -f ((Get-Item -LiteralPath $exePath).Length / 1MB) ) MB）"
    $published++
}

$staging = Join-Path $Root '.tmp/dev-providers'
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }

Write-Step "完成：新发布 $published，跳过 $skipped"
Write-Host '   下一步：dotnet run --project src/Netor.Sayinput.Desktop' -ForegroundColor Gray
exit 0
