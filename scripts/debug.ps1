#Requires -Version 7.0
<#
.SYNOPSIS
    一键构建并启动 Sayinput 调试实例，用于开发期直接看界面与联调整条链路。

.DESCRIPTION
    按固定顺序做几件事，任一环节失败立即停止并打印原因：

    1. 环境自检：dotnet SDK、Desktop 工程、models/ 关键资产是否存在。
    2. 单实例自检：已在运行的 Sayinput 会与新实例抢托盘与日志，默认拦下，-Kill 先结束。
3. 供应商产物自检：speechs/<id>/<rid>/<段名>(.exe) 缺失时调用 dev-providers.ps1 补齐，
       否则设置页的供应商下拉是空的（ManifestValidator 规则 13 判定入口缺失）。
    4. 构建并启动：dotnet build 后启动 bin 目录下的可执行文件，
       退出或启动稳定后打印日志尾部与新增 ERROR 摘要。

    另外会临时把 userData 下的 .launch-count 改写为 1，让本次启动直接打开主界面；
    否则累计启动次数 >= 2 时只出现托盘图标与悬浮胶囊，容易被误判为「没启动起来」。
    脚本结束（含 Ctrl+C 与异常）会把原值写回，-KeepLaunchCounter 可关掉这一改写。

.PARAMETER Configuration
    构建配置，默认 Debug。Release 只影响构建，不改变 AOT 发布链路。

.PARAMETER Detached
    后台启动并立即返回，不占用当前控制台。适合启动后长时间手动点验。

.PARAMETER Kill
    启动前结束已在运行的 Sayinput 进程。

.PARAMETER SkipProviders
    跳过供应商产物自检与补齐，直接构建启动。

.PARAMETER ForceProviders
    强制重新发布宿主 RID 的供应商子进程（AOT 发布较慢，仅在改了供应商代码时用）。

.PARAMETER NoBuild
    跳过 dotnet build，直接用现有 bin 产物启动。

.PARAMETER KeepLaunchCounter
    不改写 .launch-count，保持真实启动次数（本次可能只出托盘，不开主界面）。

.PARAMETER LogTail
    退出时打印日志末尾行数，默认 40，0 表示不打印。

.EXAMPLE
    pwsh scripts/debug.ps1

.EXAMPLE
    pwsh scripts/debug.ps1 -Kill -Detached

.EXAMPLE
    pwsh scripts/debug.ps1 -ForceProviders -Configuration Release
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [switch] $Detached,
    [switch] $Kill,
    [switch] $SkipProviders,
    [switch] $ForceProviders,
    [switch] $NoBuild,
    [switch] $KeepLaunchCounter,
    [ValidateRange(0, 500)]
    [int] $LogTail = 40
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Root = Split-Path -Parent $PSScriptRoot
$Project = Join-Path $Root 'src/Netor.Sayinput.Desktop/Netor.Sayinput.Desktop.csproj'
$UserData = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Sayinput'
$LogDir = Join-Path $UserData 'logs'
$ProcessName = 'Sayinput'
$LaunchCountPath = Join-Path $UserData '.launch-count'

function Write-Step([string] $text) { Write-Host "==> $text" -ForegroundColor Cyan }
function Write-Ok([string] $text) { Write-Host "  ok  $text" -ForegroundColor Green }
function Write-Note([string] $text) { Write-Host "  .   $text" -ForegroundColor DarkGray }
function Write-Warn2([string] $text) { Write-Host "  !   $text" -ForegroundColor Yellow }
function Fail([string] $text) { Write-Host "  x   $text" -ForegroundColor Red; exit 1 }

function Resolve-HostRid {
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture
    if ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Windows)) {
        if ($arch -eq 'X64') { return 'win-x64' }
        if ($arch -eq 'Arm64') { return 'win-arm64' }
    }
    elseif ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::OSX)) {
        if ($arch -eq 'X64') { return 'osx-x64' }
        if ($arch -eq 'Arm64') { return 'osx-arm64' }
    }
    elseif ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Linux)) {
        if ($arch -eq 'X64') { return 'linux-x64' }
        if ($arch -eq 'Arm64') { return 'linux-arm64' }
    }

    Fail "无法把宿主平台 $arch 映射到受支持的 RID"
}

function Get-ProviderIds {
    $speechsRoot = Join-Path $Root 'speechs'
    if (-not (Test-Path -LiteralPath $speechsRoot)) { return @() }

    $ids = @()
    foreach ($dir in Get-ChildItem -LiteralPath $speechsRoot -Directory) {
        if (Test-Path -LiteralPath (Join-Path $dir.FullName 'manifest.json')) { $ids += $dir.Name }
    }

    return @($ids | Sort-Object)
}

function Get-ProviderExecutableName([string] $id, [string] $rid) {
    # 与 release.ps1 / dev-providers.ps1 同一规则（05 §3.2）：provider id 的连字符分段逐段首字母大写后拼接。
    # echo -> Echo；mosslive -> Mosslive；qianwen-asr -> QianwenAsr；Windows 加 .exe。
    $base = ((($id -split '-') | ForEach-Object { if ($_) { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) } }) -join '')
    if ($rid.StartsWith('win')) { return "$base.exe" }
    return $base
}

function Get-MissingProviderIds([string] $rid) {
    $missing = @()
    foreach ($id in Get-ProviderIds) {
        $exePath = Join-Path (Join-Path (Join-Path (Join-Path $Root 'speechs') $id) $rid) (Get-ProviderExecutableName $id $rid)
        if (-not (Test-Path -LiteralPath $exePath)) { $missing += $id }
    }

    return $missing
}

function Get-CurrentLogPath {
    if (-not (Test-Path -LiteralPath $LogDir)) { return $null }

    $log = Get-ChildItem -LiteralPath $LogDir -Filter 'app-*.log' -File |
        Sort-Object -Property LastWriteTime -Descending |
        Select-Object -First 1
    if ($null -eq $log) { return $null }

    return $log.FullName
}

function Get-ActiveCaptureDevices {
    $devices = @()
    if (-not $IsWindows) { return $devices }

    $base = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture'
    if (-not (Test-Path -LiteralPath $base)) { return $devices }

    foreach ($key in Get-ChildItem -LiteralPath $base) {
        $state = (Get-ItemProperty -LiteralPath $key.PSPath -ErrorAction SilentlyContinue).DeviceState
        # DEVICE_STATE_ACTIVE = 0x1；未插入/已禁用/不存在都不算可用。
        if ($null -eq $state -or ($state -band 1) -ne 1) { continue }

        $name = (Get-ItemProperty -LiteralPath (Join-Path $key.PSPath 'Properties') -ErrorAction SilentlyContinue).'{a45c254e-df1c-4efd-8020-67d146a850e0},2'
        $devices += [pscustomobject]@{
            Name = if ($name) { $name } else { '(未命名)' }
            Id = $key.PSChildName
        }
    }

    return $devices
}

function Show-RecentErrors {
    $logPath = Get-CurrentLogPath
    if ($null -eq $logPath) { return }

    $tail = @(Get-Content -LiteralPath $logPath -Tail 400)
    $errors = @($tail | Where-Object { $_ -match '\[ERROR\]' })

    # 「设备不可用」现在记在 WARN：不能只看 ERROR，否则会把修复前的旧堆栈当成当前病因。
    $deviceMissing = @($tail | Where-Object { $_ -match '没有可用的录音设备|WASAPI 无法打开采集设备' }).Count -gt 0

    if ($errors.Count -eq 0 -and -not $deviceMissing) {
        Write-Ok '日志无 ERROR'
        return
    }

    if ($errors.Count -gt 0) {
        Write-Host ''
        Write-Warn2 "日志最近有 $($errors.Count) 条 ERROR，前 5 条："
        $errors | Select-Object -First 5 | ForEach-Object { Write-Host "    $_" -ForegroundColor DarkYellow }
    }

    if ($deviceMissing) {
        Write-Host ''
        Write-Warn2 '采集打不开：系统没有可见的录音端点'
        Write-Host '    处理：接上麦克风，或在设置页点「重新检测」后选一个设备；也可直接改 config.json 的 audio.inputDevice。' -ForegroundColor Yellow

        # 注册表里的 DeviceState 与 WASAPI 实际可见的端点不是一回事：
        # 远程会话（RDP）未重定向麦克风时，注册表仍有 ACTIVE 条目，但应用枚举出来是 0 个。
        # 早期版本只读注册表，于是对用户报出 6 个“可用”设备，反而误导排查。
        $devices = @(Get-ActiveCaptureDevices)
        if ($devices.Count -eq 0) {
            Write-Host '    注册表里也没有 ACTIVE 录音设备。' -ForegroundColor Yellow
        }
        else {
            Write-Host "    注册表里有 $($devices.Count) 个 ACTIVE 录音设备，但应用枚举到 0 个。" -ForegroundColor Yellow
            Write-Host '    常见原因：当前在远程桌面会话中，且未开启麦克风重定向（mstsc → 本地资源 → 远程音频 → 录音）。' -ForegroundColor Yellow
            Write-Host '    注册表条目仅作参考，不一定能被本会话打开：' -ForegroundColor DarkYellow
            foreach ($device in $devices) { Write-Host "      $($device.Name)  ->  $($device.Id)" -ForegroundColor DarkYellow }
        }
    }
}

function Show-LogTail {
    if ($LogTail -le 0) { return }

    $logPath = Get-CurrentLogPath
    if ($null -eq $logPath) { return }

    Write-Host ''
    Write-Step "日志尾部：$logPath"
    Get-Content -LiteralPath $logPath -Tail $LogTail | ForEach-Object { Write-Host "    $_" }
}

# ---------------------------------------------------------------- 1 环境自检

Write-Step "仓库根：$Root"

if (-not (Test-Path -LiteralPath $Project)) { Fail "Desktop 工程不存在：$Project" }

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($null -eq $dotnet) { Fail '.NET SDK 不在 PATH：请安装 .NET 10 SDK 后重试' }
Write-Ok ".NET SDK $( & dotnet --version )"

$missingModels = @()
$modelsDir = Join-Path $Root 'models'
foreach ($item in @('silero_vad.onnx', 'Qwen3-ASR-1.7B-GGUF', 'polish_lora')) {
    if (-not (Test-Path -LiteralPath (Join-Path $modelsDir $item))) { $missingModels += $item }
}
if ($missingModels.Count -gt 0) {
    Write-Warn2 "models/ 缺少：$($missingModels -join ', ')（模型获取方式见 README），进程内推理不可用"
}
else {
    Write-Ok 'models/ 关键资产就位'
}

New-Item -ItemType Directory -Path $UserData -Force | Out-Null
Write-Note "用户数据目录：$UserData"

# ---------------------------------------------------------------- 2 单实例自检

$running = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    $pids = ($running | ForEach-Object { $_.Id }) -join ', '
    if ($Kill) {
        Write-Step "结束已在运行的实例（PID $pids）"
        $running | Stop-Process -Force
        Start-Sleep -Milliseconds 800
    }
    else {
        Fail "已有 Sayinput 在运行（PID $pids）。开发实例与原实例共用托盘与单实例锁，先退出或用 -Kill。"
    }
}

# ---------------------------------------------------------------- 3 供应商产物

$hostRid = Resolve-HostRid

if ($SkipProviders) {
    Write-Note '按 -SkipProviders 跳过供应商产物检查'
}
else {
    $providerIds = @(Get-ProviderIds)
    if ($providerIds.Count -eq 0) {
        Write-Warn2 'speechs/ 下没有带 manifest.json 的供应商，设置页供应商下拉会是空的'
    }
    elseif ($ForceProviders) {
        Write-Step "重新发布供应商子进程（$hostRid：$($providerIds -join ', ')）"
        & pwsh -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dev-providers.ps1') -Force
        if ($LASTEXITCODE -ne 0) { Fail "dev-providers.ps1 失败（退出码 $LASTEXITCODE）" }
    }
    else {
        $missingProviders = @(Get-MissingProviderIds $hostRid)
        if ($missingProviders.Count -eq 0) {
            Write-Ok "供应商子进程就位（$hostRid：$($providerIds -join ', ')）"
        }
        else {
            Write-Step "补齐供应商子进程（$hostRid：$($missingProviders -join ', ')）"
            & pwsh -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'dev-providers.ps1') -ProviderId $missingProviders
            if ($LASTEXITCODE -ne 0) { Fail "dev-providers.ps1 失败（退出码 $LASTEXITCODE）" }
        }
    }
}

# ---------------------------------------------------------------- 4 构建

if ($NoBuild) {
    Write-Note '按 -NoBuild 跳过构建，直接用现有 bin 产物'
}
else {
    Write-Step "构建 $Configuration"
    $buildArgs = @('build', $Project, '-c', $Configuration, '-nologo', '-v', 'minimal')
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) { Fail "构建失败（退出码 $LASTEXITCODE）" }
    Write-Ok '构建通过'
}

$targetDir = Join-Path $Root "src/Netor.Sayinput.Desktop/bin/$Configuration/net10.0"
$appExe = Join-Path $targetDir $ProcessName
if ($hostRid.StartsWith('win')) { $appExe = "$appExe.exe" }
if (-not (Test-Path -LiteralPath $appExe)) { Fail "未找到可执行产物：$appExe" }

# 开发期 speechs/ 与 models/ 由 csproj 的 junction 挂到输出目录，缺失时供应商与模型都读不到。
foreach ($link in @('speechs', 'models')) {
    if (Test-Path -LiteralPath (Join-Path $targetDir $link)) { continue }

    Write-Warn2 "输出目录缺少 $link/ 链接，模型或供应商会读不到；重新构建可自动创建"
}

# ---------------------------------------------------------------- 5 启动

$savedLaunchCount = $null
$counterPatched = $false
if (-not $KeepLaunchCounter) {
    try {
        if (Test-Path -LiteralPath $LaunchCountPath) {
            $savedLaunchCount = [System.IO.File]::ReadAllText($LaunchCountPath)
        }

        [System.IO.File]::WriteAllText($LaunchCountPath, '1')
        $counterPatched = $true
        Write-Note '已临时把 .launch-count 置为 1，本次启动会直接打开主界面（退出后还原）'
    }
    catch {
        Write-Warn2 "改写 .launch-count 失败：$($_.Exception.Message)（本次可能只出现托盘图标）"
    }
}

$exitCode = 0
try {
    Write-Step "启动 $appExe"
    $process = Start-Process -FilePath $appExe -WorkingDirectory $targetDir -PassThru

    if ($Detached) {
        Start-Sleep -Seconds 8
        if ($process.HasExited) {
            $exitCode = 1
            Write-Warn2 "进程已退出（退出码 $($process.ExitCode)），说明启动阶段就失败了"
        }
        else {
            Write-Ok "已启动，PID $($process.Id)"
            Write-Note '托盘图标在通知区域，右键「设置」打开主界面；悬浮胶囊默认在屏幕右上。'
            Write-Note '结束：pwsh scripts/debug.ps1 -Kill'
        }
    }
    else {
        Write-Note '前台模式：关闭主窗口或按 Ctrl+C 结束'
        $process.WaitForExit()
        $exitCode = $process.ExitCode
        if ($exitCode -ne 0) { Write-Warn2 "进程退出码 $exitCode" }
        else { Write-Ok '进程已退出（0）' }
    }
}
finally {
    if ($counterPatched) {
        try {
            if ($null -eq $savedLaunchCount) {
                Remove-Item -LiteralPath $LaunchCountPath -Force -ErrorAction SilentlyContinue
            }
            else {
                [System.IO.File]::WriteAllText($LaunchCountPath, $savedLaunchCount)
            }
        }
        catch {
            Write-Warn2 "还原 .launch-count 失败：$($_.Exception.Message)"
        }
    }
}

Show-RecentErrors
Show-LogTail
exit $exitCode
