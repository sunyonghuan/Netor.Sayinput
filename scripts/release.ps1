<#
.SYNOPSIS
    Netor.Sayinput 发布脚本：出可运行程序、记本版功能、推送到 GitHub。

.DESCRIPTION
    默认行为（不带 -Final）：递增预览号 → AOT 发布 → 生成版本记录 → 提交版本号与记录 → 推送 master。
    带 -Final：把预览号收成正式版 → 打 tag → 建 GitHub Release。

    模型（models/、kws-model/）不提交仓库、也不上传 Release：压缩后约 3.2 GB，
    超过 GitHub 单文件 2 GiB 硬限制，上传必定失败。模型只挂接到本地发布目录，随程序目录自行提供。
    例外：线上卷只带 VAD、整理提示词与唤醒模型（约 11 MB），这三样是线上模式的硬依赖。

    每个平台按卷出包，靠文件名后缀区分，二进制完全相同，差别只在打包内容与 edition.json：
      -local          本地完整版：带 runtimes/（含 CUDA），默认进程内转写 + 本地整理
      -local-nocuda   本地精简版：去掉 runtimes/<rid>/native/cuda12（约 230 MB），仅 win/linux x64
      -online         线上版：不带 runtimes/，默认语音供应商转写 + 线上整理

 .EXAMPLE
    release.cmd
    release.cmd -Note "修复首字丢失"
    release.cmd -Platform win-x64,linux-x64
    release.cmd -Editions online
    release.cmd -Final
#>
[CmdletBinding()]
param(
    # 默认三平台与《09》目标平台一致。Native AOT 交叉编译由 PublishAotCross.Tools 承担，
    # 因此单台机器即可产出全部平台；用 -Platform 指定单个 RID 可以只发一台。
    [string]$Platform = 'win-x64,linux-x64,osx-arm64',
    [string]$Note = '',
    [string]$Version = '',
    [switch]$Final,
    [switch]$NoPush,
    [switch]$NoModels,
    [switch]$AllowDirty,
    # 要打哪几卷，逗号分隔；all = local,local-nocuda,online（无 CUDA 目录的 RID 自动跳过 nocuda）。
    [string]$Editions = 'all',
    # 只出程序包，不当正式发布：不打 tag、不建 GitHub Release。
    # 用途是在预览期验证分卷打包本身（体积、内容断言、解压可运行），
    # 否则「打包」只在 -Final 时执行，等于到正式发布那天才第一次跑通。
    [switch]$Package,
    [switch]$Help
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# ---------------------------------------------------------------- 常量

$SupportedRids = [ordered]@{
    'win-x64'    = 'Windows x64'
    'osx-x64'    = 'macOS x64'
    'osx-arm64'  = 'macOS Arm64'
    'linux-x64'  = 'Linux x64'
    'linux-arm64' = 'Linux Arm64'
}

$Root        = Split-Path -Parent $PSScriptRoot
$PropsPath   = Join-Path $Root 'src/Directory.Build.props'
$ProjectPath = Join-Path $Root 'src/Netor.Sayinput.Desktop/Netor.Sayinput.Desktop.csproj'
# 对外可执行体名称由 Desktop.csproj 的 AssemblyName 决定（Sayinput.exe / Sayinput）。
# 这里不写死，直接从工程文件读，避免改名后脚本与产线不一致。
$ExeBase     = (Select-String -LiteralPath $ProjectPath -Pattern '<AssemblyName>\s*([^<]+?)\s*</AssemblyName>' |
                Select-Object -First 1).Matches.Groups[1].Value
if (-not $ExeBase) { throw "发布中止：未能从 $ProjectPath 读取 AssemblyName" }
$ModelsDir   = Join-Path $Root 'models'
$KwsDir      = Join-Path $Root 'models/kws-model'
# 发行版预设：按卷挑一份写成包内 edition.json，运行时由 EditionProfileReader 读。
$PresetsDir  = Join-Path $Root 'res/presets'
$ReleasesDir = Join-Path $Root 'releases'
$RecordPath  = Join-Path $Root 'docs/发布/记录/版本记录.md'
$RecordsDir  = Join-Path $Root 'docs/发布/记录'
$MarkerTag   = 'last-release'

function Write-Step([string]$text) { Write-Host "`n==> $text" -ForegroundColor Cyan }
function Write-Ok([string]$text)   { Write-Host "    OK  $text" -ForegroundColor Green }
function Write-Warn2([string]$text){ Write-Host "    !!  $text" -ForegroundColor Yellow }
function Write-Info([string]$text) { Write-Host "        $text" -ForegroundColor DarkGray }
function Fail([string]$text) { throw "发布中止：$text" }

function Invoke-Checked {
    param([string]$Exe, [string[]]$Arguments, [string]$What)
    Write-Info "$Exe $($Arguments -join ' ')"
    # 必须用 Out-Host 消费子进程输出。若直接写管道，dotnet 的输出会混进函数返回值，
    # 使 Publish-Rid 的 return $outDir 变成「输出行 + 目录」的数组，后续 Join-Path 拿到乱码文本。
    # 同时把输出存到 $script:LastInvokeOutput，供 Assert-OwnWarnings 检查自家警告。
    $script:LastInvokeOutput = @(
        & $Exe @Arguments 2>&1 | ForEach-Object {
            $line = "$_"
            $line | Out-Host
            $line
        }
    )
    if ($LASTEXITCODE -ne 0) { Fail "$What 失败，退出码 $LASTEXITCODE" }
}

if ($Help) {
    Write-Host @'
用法: release.cmd [选项]

  -Platform win-x64,linux-x64   发布平台，逗号分隔，all 表示全部
                                默认 win-x64,linux-x64,osx-arm64
  -Note "文字"                   本版做了什么，写进版本记录
  -Final                        正式发布：去掉预览号、打 tag、建 GitHub Release
  -Version 0.2.0-preview.1      强制指定版本号
  -NoPush                       只出产物和记录，不推送
  -NoModels                     不挂接模型（仅本地目录，不影响上传）
  -Editions online              只打指定卷：local / local-nocuda / online，逗号分隔
                                默认 all = local,local-nocuda,online
                                没有 CUDA 目录的 RID（macOS、linux-arm64）自动跳过 nocuda
  -AllowDirty                   允许工作区有未提交改动时打正式 tag
   -Package                      出程序包但不当正式发布（不打 tag、不建 Release），用于验证分卷打包

不带 -Final 时递增预览号；带 -Final 时把预览期功能收成正式版。

每个平台按卷出包，同一份二进制，靠后缀区分：
  <名称>-<版本>-<rid>-local.zip         本地完整版（带 CUDA，约 294 MB）
  <名称>-<版本>-<rid>-local-nocuda.zip  本地无 CUDA（约 63 MB，仅 win/linux x64）
  <名称>-<版本>-<rid>-online.zip        线上版（不带 runtimes，约 43 MB）
线上卷自带 VAD、整理提示词与唤醒模型：这三样是线上模式必需，不能省。

模型不经过 GitHub：
  models/ 与 kws-model/ 不提交仓库，也不作为 Release 资产（压缩后约 3.2 GB，超过单文件 2 GiB 上限）。
  脚本只把它们链接到本地 releases/<版本>/<平台>/ 下便于直接运行；拿到本地包后请自备模型目录。
  Linux / macOS 程序包会写入 Unix 权限位（可执行体 0755），解压即可运行。
'@ -ForegroundColor Gray
    exit 0
}

# ---------------------------------------------------------------- 1. 平台

Write-Step '检查平台参数'

$rids = @(
    if ($Platform -eq 'all') {
        $SupportedRids.Keys
    }
    else {
        $Platform -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ }
    }
)

if ($rids.Count -eq 0) { Fail '未指定任何平台' }
foreach ($rid in $rids) {
    if (-not $SupportedRids.Contains($rid)) {
        Fail "不支持的平台 '$rid'。可用：$($SupportedRids.Keys -join ', ') 或 all"
    }
}

# ---------------------------------------------------------------- 1.1 发行卷
#
# 同一份 AOT 二进制，按打包内容分卷。三卷的差别全在打包阶段：
#   local        保留 runtimes/ 全部后端（含 CUDA），带本地推理
#   local-nocuda 保留 runtimes/ 但删掉 native/cuda12，体积降约 230 MB
#   online       整个 runtimes/ 不进包，只靠语音供应商 + 线上整理
# 默认三卷全出；-Editions 可只出其中几卷。

$KnownEditions = @('local', 'local-nocuda', 'online')

# local-nocuda 只对带 CUDA 子目录的 RID 有意义：macOS 与 arm 平台的 cuda12 本来就不存在，
# 那两卷内容会完全一样，出两份同样的包只会让用户选错。
$CudaEditionRids = @('win-x64', 'linux-x64')

# 注意：变量名不能叫 $editions —— PowerShell 变量名大小写不敏感，
# 它会与上方 [string]$Editions 参数是同一个变量，赋值时被强制转成字符串，
# 之后 $x.Count 在 StrictMode 下直接抛「找不到属性 Count」。
$editionList = @(
    if ($Editions -eq 'all') { $KnownEditions }
    else { $Editions -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ } }
)
if ($editionList.Count -eq 0) { Fail '未指定任何发行卷' }
foreach ($e in $editionList) {
    if ($KnownEditions -notcontains $e) {
        Fail "不支持的发行卷 '$e'。可用：$($KnownEditions -join ', ') 或 all"
    }
}
$editionList = @($editionList | Select-Object -Unique)

# 实际出包矩阵：RID × 可用卷。无 CUDA 的 RID 跳过 local-nocuda，但要播报一句，
# 否则用户以为漏打了。
$packageMatrix = [ordered]@{}
foreach ($rid in $rids) {
    $packageMatrix[$rid] = @($editionList | Where-Object {
        $_ -ne 'local-nocuda' -or $CudaEditionRids -contains $rid
    })
}
foreach ($rid in $rids) {
    if ($editionList -contains 'local-nocuda' -and $CudaEditionRids -notcontains $rid) {
        Write-Info "$rid 没有 CUDA 运行时，跳过 local-nocuda 卷（与 local 内容相同）"
    }
}
Write-Ok "发行卷：$($editionList -join ', ')"


# Native AOT 交叉编译由 PublishAotCross.Tools 提供（Zig + LLD + XWin + macOS SDK）。
# 宿主 RID 走本机工具链，其余 RID 走包内工具链，因此一台 Windows 机器可以产出全部平台。
# 注意：交叉产物无法在宿主上运行，只能校验格式与内容，运行验证必须在目标系统进行。
$hostRid =
    if ($IsWindows) { 'win-x64' }
    elseif ($IsMacOS) { if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'osx-arm64' } else { 'osx-x64' } }
    else { if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'linux-arm64' } else { 'linux-x64' } }

$crossRids = @($rids | Where-Object { $_ -ne $hostRid })
Write-Ok "宿主 $hostRid，目标：$($rids -join ', ')"
if ($crossRids.Count -gt 0) {
    Write-Info "交叉编译：$($crossRids -join ', ')"
    Write-Warn2 "交叉产物无法在 $hostRid 上运行；脚本只校验文件格式，功能验证须在目标系统进行。"
}

# ---------------------------------------------------------------- 2. 工作区与 git

Write-Step '检查 Git 状态'

Push-Location $Root
try {
    git rev-parse --is-inside-work-tree *> $null
    if ($LASTEXITCODE -ne 0) { Fail '当前目录不是 Git 仓库' }

    $branch = (git rev-parse --abbrev-ref HEAD).Trim()
    $sourceCommit = (git rev-parse HEAD).Trim()
    $sourceShort = (git rev-parse --short HEAD).Trim()
    $dirtyLines = @(git status --porcelain)
    $dirty = $dirtyLines.Count -gt 0

    Write-Ok "分支 $branch，源码提交 $sourceShort"
    if ($dirty) {
        Write-Warn2 "工作区有 $($dirtyLines.Count) 项未提交改动"
        if ($Final -and -not $AllowDirty) {
            Fail '工作区有未提交改动，不允许打正式 tag。先提交，或显式加 -AllowDirty。'
        }
    }

    $remote = ''
    try { $remote = (git remote get-url origin).Trim() } catch { $remote = '' }
    if (-not $remote) { Fail '未配置 origin 远程' }
    Write-Ok "远程 origin：$remote"
}
finally { Pop-Location }

# ---------------------------------------------------------------- 3. 版本号

Write-Step '计算版本号'

function Get-CurrentVersion {
    if (-not (Test-Path $PropsPath)) { return '' }
    $text = Get-Content -LiteralPath $PropsPath -Raw -Encoding utf8
    $m = [regex]::Match($text, '<Version>\s*([^<]+?)\s*</Version>')
    if ($m.Success) { return $m.Groups[1].Value }
    return ''
}

function Set-CurrentVersion([string]$value) {
    $text = Get-Content -LiteralPath $PropsPath -Raw -Encoding utf8
    if ($text -match '<Version>\s*[^<]*\s*</Version>') {
        $text = [regex]::Replace($text, '<Version>\s*[^<]*\s*</Version>', "<Version>$value</Version>", 1)
    }
    else {
        # 插到第一个 PropertyGroup 内结尾处
        $text = [regex]::Replace(
            $text,
            '(?s)<PropertyGroup>(.*?)</PropertyGroup>',
            "<PropertyGroup>`$1    <Version>$value</Version>`n  </PropertyGroup>",
            1)
    }
    Set-Content -LiteralPath $PropsPath -Value $text -Encoding utf8 -NoNewline
}

$VersionPattern = '^(?<maj>\d+)\.(?<min>\d+)\.(?<pat>\d+)(?:-preview\.(?<prev>\d+))?$'

$current = Get-CurrentVersion
Write-Info "当前版本：$(if ($current) { $current } else { '(未设置)' })"

if ($Version) {
    if ($Version -notmatch $VersionPattern) { Fail "版本号格式不合法：$Version（应为 x.y.z 或 x.y.z-preview.N）" }
    if ($Final -and $Version -match '-preview\.') { Fail '-Final 不能与预览版本号一起使用' }
    $target = $Version
}
elseif ($Final) {
    if ($current -match $VersionPattern) {
        $mm = [regex]::Match($current, $VersionPattern)
        $base = "$($mm.Groups['maj'].Value).$($mm.Groups['min'].Value).$($mm.Groups['pat'].Value)"
    }
    else {
        $base = '0.1.0'
    }
    $existing = @(git tag --list "v$base")
    if ($existing.Count -gt 0) { Fail "标签 v$base 已存在，不能重复发布同一正式版本。请先用 -Version 指定新版本。" }
    $target = $base
}
else {
    if (-not $current -or $current -notmatch $VersionPattern) {
        $target = '0.1.0-preview.1'
    }
    else {
        $mm = [regex]::Match($current, $VersionPattern)
        $maj = $mm.Groups['maj'].Value
        $min = $mm.Groups['min'].Value
        $pat = $mm.Groups['pat'].Value
        if ($mm.Groups['prev'].Success) {
            $next = [int]$mm.Groups['prev'].Value + 1
            $target = "$maj.$min.$pat-preview.$next"
        }
        else {
            # 上一版是正式版：若该正式 tag 已存在则进入下一个补丁号的预览
            if (@(git tag --list "v$maj.$min.$pat").Count -gt 0) { $pat = [string]([int]$pat + 1) }
            $target = "$maj.$min.$pat-preview.1"
        }
    }
}

$isPreview = $target -match '-preview\.'
Write-Ok "本次发布版本：$target（$(if ($isPreview) { '预览版' } else { '正式版' })）"

# ---------------------------------------------------------------- 4. 发布目录

$VersionDir = Join-Path $ReleasesDir $target
Write-Step "发布到 releases/$target"

# ---------------------------------------------------------------- 5. 逐平台 AOT 发布

function Trim-PublishDir([string]$outDir, [string]$rid) {
    # LLamaSharp / sherpa 把全部平台的原生库都放进 runtimes/，且 PDB 不受 DebugType=none 控制。
    # 发布目录只保留目标平台，否则 win-x64 单包会多背 600MB+ 无用资产。
    $before = (Get-ChildItem -LiteralPath $outDir -Recurse -File | Measure-Object -Property Length -Sum).Sum

    $runtimes = Join-Path $outDir 'runtimes'
    if (Test-Path $runtimes) {
        # linux 目标同时需要 glibc 与 musl 变体；其余只留同名 RID。
        $keep = @($rid)
        if ($rid.StartsWith('linux-', [StringComparison]::Ordinal)) {
            $keep += ($rid -replace '^linux-', 'linux-musl-')
        }

        Get-ChildItem -LiteralPath $runtimes -Directory | Where-Object { $keep -notcontains $_.Name } | ForEach-Object {
            Remove-Item -LiteralPath $_.FullName -Recurse -Force
        }
        Write-Info "runtimes/ 保留：$($keep -join ', ')"
    }

    # PDB 只是调试符号，运行不需要；第三方包会随内容目录带进来。
    # 必须用 @() 包住：Set-StrictMode 下只有一个 PDB 时返回标量，$pdbs.Count 会直接抛错。
    $pdbs = @(Get-ChildItem -LiteralPath $outDir -Recurse -File -Filter '*.pdb' -ErrorAction SilentlyContinue)
    if ($pdbs.Count -gt 0) {
        $pdbs | Remove-Item -Force
        Write-Info "移除 PDB $($pdbs.Count) 个"
    }

    $after = (Get-ChildItem -LiteralPath $outDir -Recurse -File | Measure-Object -Property Length -Sum).Sum
    $saved = [math]::Round(($before - $after) / 1MB, 1)
    Write-Ok "$rid 已裁剪非目标平台资产与 PDB，节省 $saved MB，现 $([math]::Round($after / 1MB, 1)) MB"
}

function Assert-TargetBinary([string]$exePath, [string]$rid) {
    # AOT 产物必须是目标平台的原生可执行体。交叉编译最容易出的错是「编了半天还是宿主格式」，
    # 所以这里直接读文件头判定 ELF / Mach-O / PE，而不相信退出码。
    $fs = [System.IO.File]::OpenRead($exePath)
    try {
        $buf = [byte[]]::new(64)
        $read = $fs.Read($buf, 0, 64)
    }
    finally { $fs.Dispose() }
    if ($read -lt 32) { Fail "$rid 可执行体过小，无法判定格式" }

    $want = if ($rid.StartsWith('linux')) { 'ELF' } elseif ($rid.StartsWith('osx')) { 'MachO' } else { 'PE' }

    # 一律按字节判定，不碰大十六进制字面量：PowerShell 的 0x 字面量超过 Int32.MaxValue 会变成负数
    # （0xFEEDFACF 实为 -17958193），与 ToUInt32 的无符号结果相减永远不等，实测踩过这个坑。
    $isElf = $buf[0] -eq 0x7F -and $buf[1] -eq 0x45 -and $buf[2] -eq 0x4C -and $buf[3] -eq 0x46
    # CF FA ED FE = Mach-O 64 位小端；CA FE BA BE = Mach-O 通用二进制(fat)。
    $isMachO = ($buf[0] -eq 0xCF -and $buf[1] -eq 0xFA -and $buf[2] -eq 0xED -and $buf[3] -eq 0xFE) -or
               ($buf[0] -eq 0xCA -and $buf[1] -eq 0xFE -and $buf[2] -eq 0xBA -and $buf[3] -eq 0xBE)
    $isPE = $buf[0] -eq 0x4D -and $buf[1] -eq 0x5A

    switch ($want) {
        'ELF' {
            if (-not $isElf) { Fail "$rid 产物不是 ELF（实际文件头 $((($buf[0..3]) | ForEach-Object { $_.ToString('X2') }) -join ' ')）" }
            $machine = [BitConverter]::ToUInt16($buf, 0x12)
            $arch = switch ($machine) { 0x003E { 'x86-64' } 0x00B7 { 'aarch64' } default { "machine=0x$($machine.ToString('X4'))" } }
            $expectArch = if ($rid.EndsWith('arm64')) { 'aarch64' } else { 'x86-64' }
            if ($arch -ne $expectArch) { Fail "$rid 产物 ELF 架构为 $arch，期望 $expectArch" }
            return "ELF $arch"
        }
        'MachO' {
            if (-not $isMachO) {
                Fail "$rid 产物不是 Mach-O（实际文件头 $((($buf[0..3]) | ForEach-Object { $_.ToString('X2') }) -join ' ')）"
            }
            # cpuType 取值都小于 Int32.MaxValue（arm64=0x0100000C、x86_64=0x01000007），可直接比较。
            $cpu = [BitConverter]::ToUInt32($buf, 4)
            $arch = if ($cpu -eq 0x0100000C) { 'arm64' } elseif ($cpu -eq 0x01000007) { 'x86_64' } else { "cpu=0x$($cpu.ToString('X8'))" }
            $expectArch = if ($rid -eq 'osx-arm64') { 'arm64' } else { 'x86_64' }
            if ($arch -ne $expectArch) { Fail "$rid 产物 Mach-O 架构为 $arch，期望 $expectArch" }
            return "Mach-O $arch"
        }
        'PE' {
            if (-not $isPE) { Fail "$rid 产物不是 PE" }
            return 'PE'
        }
    }
}

function Read-AotWarningBaseline {
    $path = Join-Path $Root 'build/aot-warnings.txt'
    if (-not (Test-Path -LiteralPath $path)) {
        Fail "缺少 AOT 警告基线 build/aot-warnings.txt，无法判定第三方 ILC 警告是否已知"
    }

    $entries = @()
    foreach ($raw in [System.IO.File]::ReadAllLines($path)) {
        $line = $raw.Trim()
        if ($line -eq '' -or $line.StartsWith('#')) { continue }
        $parts = $line -split '\s+'
        if ($parts.Count -lt 2) { Fail "build/aot-warnings.txt 格式错误（应为「警告码 成员标识」）：$line" }
        $entries += [pscustomobject]@{ Code = $parts[0]; Member = $parts[1] }
    }
    return $entries
}

function Assert-OwnWarnings([string]$rid) {
    # 只查「本仓源码产生的警告」，一条都不放过；ILC 开头的交给 Assert-AotWarnings。
    # 判定依据是 warning 之前的「文件路径」，不靠正文关键词：
    #   - 本仓源码：路径以仓库根开头，形如 ...\src\Netor.Sayinput.X\Foo.cs(1,2): warning CS0169
    #   - 第三方包：路径落在 NuGet 缓存或 ilcompiler 包目录
    #   - ILC 链分析：没有文件路径，以 "ILC : " 开头，属于被引用程序集
    $escRoot = [regex]::Escape($Root)
    $own = @()
    foreach ($raw in $script:LastInvokeOutput) {
        $line = "$raw"
        if ($line -notmatch 'warning\s+(IL|CS|CA|MSB)?\d+') { continue }
        if ($line -match '^\s*ILC\s*:') { continue }
        $head = ($line -split '\bwarning\s')[0]
        if ($head -match '(?i)\\Packages\\|\\.nuget\\|ilcompiler') { continue }
        if ($head -match $escRoot) { $own += $line }
    }
    if ($own.Count -gt 0) {
        Write-Warn2 "$rid 本项目源码产生 $($own.Count) 条警告："
        $own | Select-Object -First 5 | ForEach-Object { Write-Info $_.Trim() }
        Fail "$rid 存在本项目源码的编译/裁剪警告"
    }
    Write-Ok "$rid 本项目源码零警告"
}

function Assert-AotWarnings([string]$rid) {
    # 第三方 ILC 警告按白名单账本判定：命中基线才放行，未登记即失败。
    # 旧实现把「ILC 开头」一律当成第三方忽略，等于永久静音；升级依赖后新增问题也看不见。
    # 行样例：ILC : Trim analysis warning IL2026: LLama.Abstractions.Foo.Read(Utf8JsonReader&,...): ...
    $baseline = Read-AotWarningBaseline
    $allowed = @{}
    foreach ($entry in $baseline) { $allowed["$($entry.Code) $($entry.Member)"] = 0 }

    $unexpected = @()
    $matched = 0
    foreach ($raw in $script:LastInvokeOutput) {
        $line = "$raw"
        if ($line -notmatch '^\s*ILC\s*:') { continue }
        if ($line -notmatch 'warning\s+(IL\d+)') { continue }
        $code = $matches[1]

        # 成员名取 "warning <code>: " 之后、第一个括号之前的部分。
        $member = ''
        if ($line -match "warning\s+${code}\s*:\s*([^():]+)") { $member = $matches[1].Trim() }
        $key = "$code $member"

        if ($member -ne '' -and $allowed.ContainsKey($key)) {
            $allowed[$key] = $allowed[$key] + 1
            $matched++
            continue
        }

        $unexpected += $line
    }

    if ($unexpected.Count -gt 0) {
        Write-Warn2 "$rid 有 $($unexpected.Count) 条未登记的 ILC 警告："
        $unexpected | Select-Object -First 8 | ForEach-Object { Write-Info $_.Trim() }
        Fail "$rid 的 ILC 警告未登记在 build/aot-warnings.txt（新增依赖或升级后须重新核对）"
    }

    # 基线里已不再触发的条目要报出来，否则账本只增不减，最终变成万能放行。
    $stale = @($allowed.Keys | Where-Object { $allowed[$_] -eq 0 })
    if ($stale.Count -gt 0) {
        Write-Warn2 "$rid 基线中有 $($stale.Count) 条已不再触发，请从 build/aot-warnings.txt 删除："
        $stale | ForEach-Object { Write-Info $_ }
    }

    Write-Ok "$rid ILC 警告全部命中基线（$matched 条，均已记账）"
}

function Publish-Rid([string]$rid) {
    $outDir = Join-Path $VersionDir $rid
    if (Test-Path $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null

    $publishArgs = @(
        'publish', $ProjectPath,
        '-c', 'Release',
        '-r', $rid,
        '--self-contained', 'true',
        '-p:PublishAot=true',
        '-p:PlatformTarget=AnyCPU',
        "-p:Version=$target",
        "-p:InformationalVersion=$target",
        "-p:FileVersion=$($target.Split('-')[0])",
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-p:InvariantGlobalization=false',
        # 只放宽 ILC（裁剪/AOT 链分析）的错误化，不关总开关：
        # LLamaSharp 0.30.0 内部的 IL3000/IL2026/IL3050 代码上无法消除，而 IlcTreatWarningsAsErrors
        # 默认继承 TreatWarningsAsErrors。放宽后，本仓源码的 CS/CA/IL 警告仍然一律是错误。
        # 第三方 ILC 警告不靠「静音」过关，而由 Assert-AotWarnings 对照 build/aot-warnings.txt 逐条记账。
        '-p:IlcTreatWarningsAsErrors=false',
        '-p:TrimmerSingleWarn=false',
        '-o', $outDir
    )
    # 宿主的 RID 不引入交叉工具链，保持与既有发布路径完全一致；只有交叉 RID 才付这份代价。
    if ($rid -ne $hostRid) {
        $publishArgs += '-p:UsePublishAotCross=true'
        $publishArgs += '-p:PublishAotCrossDebug=false'
    }

    Invoke-Checked 'dotnet' $publishArgs "dotnet publish ($rid)"

    Assert-OwnWarnings $rid
    Assert-AotWarnings $rid


    # AOT 断言
    $exeName = if ($rid.StartsWith('win')) { "$ExeBase.exe" } else { $ExeBase }
    $exePath = Join-Path $outDir $exeName
    if (-not (Test-Path $exePath)) { Fail "$rid 未产出可执行体 $exeName" }
    # AOT 宿主的托管运行时标记。Linux/macOS 上是 .so/.dylib，不能只查 .dll。
    $aotMarkers = @()
    foreach ($pattern in 'hostfxr.*', 'coreclr.*', 'libhostfxr.*', 'libcoreclr.*', "$ExeBase.dll") {
        $aotMarkers += @(Get-ChildItem -LiteralPath $outDir -File -Filter $pattern -ErrorAction SilentlyContinue)
    }
    if ($aotMarkers.Count -gt 0) {
        Fail "$rid 产物含托管运行时/程序集（$($aotMarkers.Name -join ', ')），不是真正的 Native AOT 输出"
    }

    $binaryKind = Assert-TargetBinary $exePath $rid
    Write-Ok "$rid 已产出 AOT 可执行体（$binaryKind，$([math]::Round((Get-Item $exePath).Length / 1MB, 1)) MB）"
    Trim-PublishDir $outDir $rid
    return $outDir
}

$publishDirs = [ordered]@{}
foreach ($rid in $rids) {
    $publishDirs[$rid] = Publish-Rid $rid
}

# ---------------------------------------------------------------- 5.1 供应商子进程
#
# 05 §9.2：逐 provider × 逐 RID 发布子进程，产物写入 speechs/<id>/<rid>/；
# 打包时只带当前 RID 子目录，并在「产物副本」上裁剪 manifest.runtimes 至一条（A3）。
# 仓库里的 manifest 是人工维护的权威契约，发布过程绝不回写。

$SpeechsRoot = Join-Path $Root 'speechs'

function Get-ProviderExecutableBase([string]$id) {
    # 可执行体名 = provider id 的连字符分段逐段首字母大写后拼接（05 §3.2）：
    # echo -> Echo；mosslive -> Mosslive；qianwen-asr -> QianwenAsr。
    # 与 Get-ProviderProject 的工程名推导同一条规则，两边漂移会导致找不到刚发布的产物。
    return ((($id -split '-') | ForEach-Object { if ($_) { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) } }) -join '')
}

function Get-ProviderExecutableName([string]$id, [string]$rid) {
    $base = Get-ProviderExecutableBase $id
    if ($rid.StartsWith('win')) { return "$base.exe" }
    return $base
}


function Get-ProviderProject([string]$id) {
    # 约定：provider id 的连字符分段转 PascalCase，得到工程名。
    # echo -> Netor.Sayinput.Providers.Echo；my-asr -> Netor.Sayinput.Providers.MyAsr。
    $suffix = (($id -split '-') | ForEach-Object { if ($_) { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) } }) -join ''
    $csproj = Join-Path $Root "src/providers/Netor.Sayinput.Providers.$suffix/Netor.Sayinput.Providers.$suffix.csproj"
    if (-not (Test-Path -LiteralPath $csproj)) {
        Fail "供应商 $id 的工程不存在：$csproj"
    }
    return $csproj
}

function Publish-ProviderRid([string]$id, [string]$csproj, [string]$rid) {
    $outDir = Join-Path (Join-Path (Join-Path $ReleasesDir '.provider-publish') $id) $rid
    if (Test-Path $outDir) { Remove-Item -LiteralPath $outDir -Recurse -Force }
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null

    $publishArgs = @(
        'publish', $csproj,
        '-c', 'Release',
        '-r', $rid,
        '--self-contained', 'true',
        '-p:PublishAot=true',
        '-p:DebugType=none',
        # 子进程不引用 LLamaSharp，实测三平台均零 ILC 警告，因此保持严格：
        # TreatWarningsAsErrors 不关，任何编译或裁剪警告直接失败。
        '-p:TrimmerSingleWarn=false',
        '-o', $outDir
    )
    if ($rid -ne $hostRid) {
        $publishArgs += '-p:UsePublishAotCross=true'
        $publishArgs += '-p:PublishAotCrossDebug=false'
    }

    Invoke-Checked 'dotnet' $publishArgs "dotnet publish ($id/$rid)"

    # 子进程比宿主更严：不适用基线，本仓源码与 ILC 警告都要求为零。
    Assert-OwnWarnings "$id/$rid"
    $ilc = @($script:LastInvokeOutput | Where-Object { "$_" -match '^\s*ILC\s*:' -and "$_" -match 'warning\s+IL\d+' })
    if ($ilc.Count -gt 0) {
        Write-Warn2 "$id/$rid 有 $($ilc.Count) 条 ILC 警告："
        $ilc | Select-Object -First 5 | ForEach-Object { Write-Info "$_".Trim() }
        Fail "$id/$rid 的 AOT 发布产生 ILC 警告（子进程不引用 LLamaSharp，须逐个消除）"
    }


    $exeName = Get-ProviderExecutableName $id $rid
    $exePath = Join-Path $outDir $exeName
    if (-not (Test-Path -LiteralPath $exePath)) { Fail "$id/$rid 未产出 $exeName（csproj 的 AssemblyName 必须等于 $((Get-ProviderExecutableBase $id))）" }

    # 05 §9.4 第 5 项：子进程必须是自包含单文件，不能带托管运行时或程序集。
    $stray = @(Get-ChildItem -LiteralPath $outDir -Recurse -File |
        Where-Object { $_.Name -match '\.(dll|deps\.json|runtimeconfig\.json)$' -or $_.Name -match '^hostfxr' })
    if ($stray.Count -gt 0) {
        Fail "$id/$rid 产物含托管运行时/程序集（$($stray.Name -join ', ')），不是 Native AOT 单文件"
    }

    $binaryKind = Assert-TargetBinary $exePath $rid
    Write-Ok "$id/$rid 子进程已产出（$binaryKind，$([math]::Round((Get-Item $exePath).Length / 1MB, 1)) MB）"
    return $exePath
}

function Write-TrimmedManifest([string]$sourceManifest, [string]$destManifest, [string]$rid) {
    $json = [System.IO.File]::ReadAllText($sourceManifest)
    $node = [System.Text.Json.Nodes.JsonNode]::Parse($json)
    $runtimes = $node['runtimes']
    if ($null -eq $runtimes) { Fail "$sourceManifest 缺少 runtimes" }

    $kept = [System.Text.Json.Nodes.JsonArray]::new()
    foreach ($item in $runtimes) {
        if ("$($item['rid'])" -eq $rid) { $kept.Add($item.DeepClone()) }
    }
    if ($kept.Count -ne 1) {
        Fail "$sourceManifest 中 rid=$rid 的 runtimes 应恰有一条，实际 $($kept.Count) 条"
    }

    $node['runtimes'] = $kept
    $options = [System.Text.Json.JsonSerializerOptions]::new()
    $options.WriteIndented = $true
    # 中文原样输出，不转 \uXXXX，便于人工核对发布包内的 manifest。
    $options.Encoder = [System.Text.Encodings.Web.JavaScriptEncoder]::UnsafeRelaxedJsonEscaping
    $text = $node.ToJsonString($options)

    $directory = Split-Path -Parent $destManifest
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    [System.IO.File]::WriteAllText($destManifest, $text + "`n", [System.Text.UTF8Encoding]::new($false))
}

function Assert-ProviderArtifacts([string]$providerDir, [string]$id, [string]$rid) {
    # 05 §9.4 的六项断言（第 6 项冒烟在调用方按宿主 RID 执行）。
    $manifestPath = Join-Path $providerDir 'manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) { Fail "$id/$rid 缺少 manifest.json" }

    $bytes = [System.IO.File]::ReadAllBytes($manifestPath)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        Fail "$id manifest 带 UTF-8 BOM"
    }

    $node = [System.Text.Json.Nodes.JsonNode]::Parse([System.Text.Encoding]::UTF8.GetString($bytes))
    $runtimes = @($node['runtimes'])
    if ($runtimes.Count -ne 1) { Fail "$id 产物 manifest runtimes 应为 1 条，实际 $($runtimes.Count) 条" }
    if ("$($runtimes[0]['rid'])" -ne $rid) { Fail "$id 产物 manifest 的 rid 不是 $rid" }

    $entry = "$($runtimes[0]['entry'])"
    $entryPath = Join-Path $providerDir ($entry -replace '/', [System.IO.Path]::DirectorySeparatorChar)
    if (-not (Test-Path -LiteralPath $entryPath)) { Fail "$id 产物的入口文件不存在：$entry" }
    if ((Get-Item -LiteralPath $entryPath).Length -le 0) { Fail "$id 产物的入口文件为空：$entry" }

    $subDirs = @(Get-ChildItem -LiteralPath $providerDir -Directory | Select-Object -ExpandProperty Name)
    if ($subDirs.Count -ne 1 -or $subDirs[0] -ne $rid) {
        Fail "$id 产物只应包含 $rid 子目录，实际：$($subDirs -join ', ')"
    }

    $stray = @(Get-ChildItem -LiteralPath $providerDir -Recurse -File |
        Where-Object { $_.Name -match '\.(dll|deps\.json|runtimeconfig\.json)$' -or $_.Name -match '^hostfxr' })
    if ($stray.Count -gt 0) {
        Fail "$id 产物含托管运行时/程序集（$($stray.Name -join ', ')）"
    }
}

if (Test-Path -LiteralPath $SpeechsRoot) {
    $providerIds = @(Get-ChildItem -LiteralPath $SpeechsRoot -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'manifest.json') } |
        Select-Object -ExpandProperty Name | Sort-Object)
}
else {
    $providerIds = @()
}

if ($providerIds.Count -eq 0) {
    Write-Step '发布供应商子进程'
    Write-Warn2 'speechs/ 下没有带 manifest.json 的供应商，产物不含任何子进程'
}
else {
    Write-Step "发布供应商子进程（$($providerIds -join ', ')）"
    $projects = @{}
    foreach ($id in $providerIds) { $projects[$id] = Get-ProviderProject $id }

    foreach ($rid in $rids) {
        foreach ($id in $providerIds) {
            $exePath = Publish-ProviderRid $id $projects[$id] $rid

            $ridDir = Join-Path (Join-Path (Join-Path $publishDirs[$rid] 'speechs') $id) $rid
            New-Item -ItemType Directory -Path $ridDir -Force | Out-Null
            Copy-Item -LiteralPath $exePath -Destination (Join-Path $ridDir (Split-Path -Leaf $exePath)) -Force

            $providerOut = Join-Path (Join-Path $publishDirs[$rid] 'speechs') $id
            $sourceManifest = Join-Path (Join-Path $SpeechsRoot $id) 'manifest.json'
            Write-TrimmedManifest $sourceManifest (Join-Path $providerOut 'manifest.json') $rid
            Assert-ProviderArtifacts $providerOut $id $rid
        }

        Write-Ok "$rid 供应商目录就位：$($providerIds -join ', ')"
    }

    # 第 6 项冒烟：只有宿主 RID 的产物能在本机执行，交叉产物只做结构断言。
    if ($rids -contains $hostRid) {
        foreach ($id in $providerIds) {
            $smokeName = Get-ProviderExecutableName $id $hostRid
            $smoke = Join-Path (Join-Path (Join-Path (Join-Path $publishDirs[$hostRid] 'speechs') $id) $hostRid) $smokeName
            $script:LastInvokeOutput = @(& $smoke '--help' 2>&1 | ForEach-Object { "$_" })
            $smokeCode = $LASTEXITCODE
            # 约定：--help 属于参数层成功或参数错误，两者都算通过（05 §9.4 第 6 项）。
            if ($smokeCode -gt 2) { Fail "$id/$hostRid 冒烟失败：$smokeName --help 退出码 $smokeCode" }
            Write-Ok "$id/$hostRid 冒烟通过（--help 退出码 $smokeCode）"
        }
    }
    else {
        Write-Warn2 "本次未发布宿主 $hostRid，跳过供应商 --help 冒烟"
    }

    # 子进程已拷进各 RID 产物目录，临时发布目录不再需要。
    $providerStaging = Join-Path $ReleasesDir '.provider-publish'
    if (Test-Path -LiteralPath $providerStaging) {
        Remove-Item -LiteralPath $providerStaging -Recurse -Force
    }
}

# ---------------------------------------------------------------- 6. 模型

Write-Step '挂接模型与运行资源'

function Test-Junction([string]$path) {
    if (-not (Test-Path $path)) { return $false }
    $item = Get-Item -LiteralPath $path -Force
    return [bool]($item.Attributes -band [IO.FileAttributes]::ReparsePoint)
}

function Copy-Tree([string]$source, [string]$dest) {
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    if ($IsWindows) {
        # /E 全含子目录（含空目录）；退出码 < 8 视为成功
        & robocopy $source $dest /E /NFL /NDL /NJH /NJS /NP /R:1 /W:1 | Out-Null
        if ($LASTEXITCODE -ge 8) { Fail "复制 $source 到 $dest 失败，robocopy 退出码 $LASTEXITCODE" }
    }
    else {
        Copy-Item -Path (Join-Path $source '*') -Destination $dest -Recurse -Force
    }
}

function Copy-TreeHardlink([string]$source, [string]$dest) {
    # 打包暂存阶段用：Compress-Archive 会跟随 junction，必须得到「真实目录」，
    # 但逐字节拷贝几百 MB 的 runtimes/speechs × 平台数毫无意义。硬链接下每个文件是独立目录项、
    # 内容与源文件共享磁盘块：对打包、校验、运行完全等价，且不占额外空间。
    # 跨卷或非 NTFS 时 CreateHardLink 会失败，自动退回真实拷贝。
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    $srcRoot = (Resolve-Path -LiteralPath $source).Path
    $linked = 0
    $copied = 0
    foreach ($dir in Get-ChildItem -LiteralPath $srcRoot -Directory -Recurse -Force) {
        $rel = $dir.FullName.Substring($srcRoot.Length).TrimStart('\', '/')
        New-Item -ItemType Directory -Path (Join-Path $dest $rel) -Force | Out-Null
    }
    foreach ($file in Get-ChildItem -LiteralPath $srcRoot -File -Recurse -Force) {
        $rel = $file.FullName.Substring($srcRoot.Length).TrimStart('\', '/')
        $target = Join-Path $dest $rel
        try {
            if (-not [System.IO.File]::Exists($target)) {
                # CreateHardLink 在 .NET 10 下会向管道输出 FileInfo，必须吞掉：
                # 否则调用方用 @(...) 捕获时会混进 FileInfo，控制台还会跳出多余表格。
                $null = [System.IO.File]::CreateHardLink($target, $file.FullName)
            }
            $linked++
        }
        catch {
            Copy-Item -LiteralPath $file.FullName -Destination $target -Force
            $copied++
        }
    }
    if ($copied -gt 0) {
        Write-Info "  硬链接 $linked 个，实拷 $copied 个（跨卷或非 NTFS）"
    }
    else {
        Write-Info "  全部 $linked 个文件硬链接完成（不额外占盘）"
    }
}

function Connect-Models([string]$outDir, [string]$name, [string]$source) {
    # 模型只留在本地，不进 GitHub（见 §9）：因此不需要真实目录，Windows 用 junction 即可，
    # 1.6 GB 不重复占盘，也不需要在发布前为打包再造一份硬链接副本。
    if (-not (Test-Path $source)) { Fail "模型目录不存在：$source" }
    $dest = Join-Path $outDir $name
    if (Test-Junction $dest) { & cmd /c rmdir "`"$dest`"" | Out-Null }
    elseif (Test-Path $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }

    if (-not $IsWindows) { Copy-Tree $source $dest; Write-Ok "$name 已拷贝"; return }
    & cmd /c mklink /J "`"$dest`"" "`"$source`"" | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail "创建 $name 目录链接失败" }
    Write-Ok "$name 已链接到仓库 models（不占额外磁盘）"
}

if ($NoModels) {
    Write-Warn2 '按 -NoModels 跳过模型，产物不能直接运行'
}
else {
    foreach ($rid in $publishDirs.Keys) {
        $outDir = $publishDirs[$rid]
        Connect-Models $outDir 'models' $ModelsDir
        Connect-Models $outDir 'kws-model' $KwsDir
    }
}

# ---------------------------------------------------------------- 7. 版本记录

Write-Step '生成本版功能记录'

Push-Location $Root
try {
    $markerMatch = [regex]::Match((Get-Content -LiteralPath $RecordPath -Raw -Encoding utf8), "<!--\s*${MarkerTag}:\s*(\S+)\s*-->")
    $marker = if ($markerMatch.Success) { $markerMatch.Groups[1].Value } else { 'none' }

    $logArgs = if ($marker -and $marker -ne 'none') { @('log', "$marker..HEAD", '--pretty=format:%s') } else { @('log', '--pretty=format:%s', '-15') }
    # git 输出是 UTF-8，而 PowerShell 默认按本地代码页解码，中文提交标题会成乱码。
    $prevEncoding = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        $subjects = @(& git @logArgs)
    }
    finally {
        [Console]::OutputEncoding = $prevEncoding
    }
    if ($LASTEXITCODE -ne 0) { Fail '读取 git 提交历史失败' }

    # 过滤掉发布自身的提交。除了「发布 x.y.z」，还要排掉「补记发布 x.y.z 的版本记录」：
    # 那是上一轮产的记录提交，不是用户看的功能条目；漏掉会把它当功能写进下一版说明。
    $features = @($subjects | Where-Object { $_ -and $_ -notmatch '^(补记)?发布\s' })
    if ($features.Count -eq 0) { $features = @('（本版无新增提交，仅为版本号推进）') }
}
finally { Pop-Location }

$now = Get-Date
$timeText = $now.ToString('yyyy-MM-dd HH:mm')
$kindText = if ($isPreview) { '预览版' } else { '正式版' }
$dirtyText = if ($dirty) { "有 $($dirtyLines.Count) 项未提交改动" } else { '干净' }
$platformText = $rids -join '、'

$sb = [System.Text.StringBuilder]::new()
[void]$sb.AppendLine("## $target（$kindText）")
[void]$sb.AppendLine("")
[void]$sb.AppendLine("- 日期：$timeText")
[void]$sb.AppendLine("- 平台：$platformText")
[void]$sb.AppendLine("- 提交：$sourceShort（工作区：$dirtyText）")
[void]$sb.AppendLine("- 本版功能与改动：")
foreach ($f in $features) { [void]$sb.AppendLine("  - $f") }
if ($Note) { [void]$sb.AppendLine("  - 手填说明：$Note") }
[void]$sb.AppendLine("- 产物：$ExeBase、terms.txt、note/（模型为本地挂接，不入库不上传）")
if ($Final -or $Package) {
    [void]$sb.AppendLine("- 发行卷：$($editionList -join '、')（同一份二进制，差别只在打包内容与 edition.json）")
    [void]$sb.AppendLine("- 模型：不进 GitHub 仓库与 Release（压缩包超 2 GiB 单文件上限）；需自备 models/、kws-model/。")
    [void]$sb.AppendLine("- 安装：按需要选一个包解压（后缀 -local / -local-nocuda / -online），将 models/ 与 kws-model/ 放到与 $ExeBase 同级的目录。")
    [void]$sb.AppendLine("  - online：已自带 VAD、整理提示词与唤醒模型，不用再放 models/；首次启动按供应商转写 + 线上整理，Base URL 与 API Key 由用户自己填。")
    [void]$sb.AppendLine("  - local：完整本地推理，含 CUDA；-local-nocuda 不含 CUDA，体积小约 230 MB，自动退回 Vulkan/CPU。")
    [void]$sb.AppendLine("- Linux / macOS 首次运行：zip 已写入权限位（可执行体 0755）；若解压工具丢失权限，手动执行 chmod +x $ExeBase。")
}
[void]$sb.AppendLine("")
# 统一收尾成「正文 + 单个换行」：否则每轮追加到版本记录时，会在文件末尾堆出空行。
$noteBody = $sb.ToString().TrimEnd() + "`n"

foreach ($rid in $publishDirs.Keys) {
    $noteDir = Join-Path $publishDirs[$rid] 'note'
    New-Item -ItemType Directory -Path $noteDir -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $noteDir "$target.md") -Value $noteBody -Encoding utf8 -NoNewline
}
Write-Ok "已写入 releases/$target/<平台>/note/$target.md"

# ---------------------------------------------------------------- 8. 改写版本号并提交

Write-Step '提交版本号与版本记录'

Set-CurrentVersion $target
Write-Ok "src/Directory.Build.props 的 Version 已改为 $target"

Push-Location $Root
try {
    git add -- 'src/Directory.Build.props'
    if ($LASTEXITCODE -ne 0) { Fail 'git add 失败' }

    $staged = @(git diff --cached --name-only)
    if ($staged.Count -gt 0) {
        $commitMsg = "发布 $target"
        if ($Note) { $commitMsg = "$commitMsg：$Note" }
        Invoke-Checked 'git' @('commit', '-m', $commitMsg) '发布提交'
        $newShort = (git rev-parse --short HEAD).Trim()
        Write-Ok "已提交 $newShort（$commitMsg）"
    }
    else {
        $newShort = $sourceShort
        Write-Info '版本号无变化，跳过发布提交'
    }
}
finally { Pop-Location }

# 版本记录必须在拿到本次提交 ID 之后再写：
#   1. 标记要指向发布提交之后，否则下次会把同一批提交标题再收一遍；
#   2. 先删同名条目，避免重跑同一版本号时堆出两条。
$recordText = Get-Content -LiteralPath $RecordPath -Raw -Encoding utf8
$recordText = [regex]::Replace($recordText, '(?ms)^##\s+' + [regex]::Escape($target) + '[^\n]*\n.*?(?=^##\s|\z)', '')
$recordText = [regex]::Replace($recordText, '(?s)（尚无记录）\s*$', '')
$recordText = [regex]::Replace($recordText, "<!--\s*${MarkerTag}:\s*\S+\s*-->", "<!-- ${MarkerTag}: $newShort -->")
$recordText = $recordText.TrimEnd() + "`n`n" + $noteBody
Set-Content -LiteralPath $RecordPath -Value $recordText -Encoding utf8
Write-Ok "已追加到 docs/发布/记录/版本记录.md（标记指向 $newShort）"

Push-Location $Root
try {
    git add -- 'docs/发布/记录/版本记录.md'
    if ($LASTEXITCODE -ne 0) { Fail 'git add 版本记录失败' }
    $stagedRecord = @(git diff --cached --name-only)
    if ($stagedRecord.Count -gt 0) {
        Invoke-Checked 'git' @('commit', '-m', "补记发布 $target 的版本记录") '版本记录提交'
        Write-Ok "已提交版本记录 $((git rev-parse --short HEAD).Trim())"
    }
}
finally { Pop-Location }


# ---------------------------------------------------------------- 9. 打包

# 打包与上传需要在仓库根下跑 git / gh。
# 打包与上传需要在仓库根下跑 git / gh。

# 仅本地模型的说明：模型（models/、kws-model/ 共约 3.3 GB）压缩后近 3.2 GB，
# 超过 GitHub 单文件 2 GiB 硬限制，上传必然失败。因此模型一律不进 GitHub：
# 既不提交仓库，亦不作为 Release 资产。程序包只含可执行体与运行资源。
# Compress-Archive 写出的条目 ExternalAttributes 恒为 0，解压到 Unix 得到权限 000，
# 用户必须先 chmod +x 才能运行。这里只改中央目录里的权限位，
# 实测 287 MB 的包耗时 0.00 s、字节数不变、CRC 不变，不会重新压缩。
function Set-ZipUnixPermissions([string]$zipPath, [string[]]$executables) {
    $archive = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Update)
    try {
        $fixed = 0
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName.TrimEnd('/')
            # 0x81A4 = -rw-r--r--，0x81ED = -rwxr-xr-x；高位 0x8 表示普通文件
            $mode = if ($executables -contains $name) { 0x81ED } else { 0x81A4 }
            if ($entry.ExternalAttributes -ne ($mode -shl 16)) {
                $entry.ExternalAttributes = [int]($mode -shl 16)
                $fixed++
            }
        }
    }
    finally { $archive.Dispose() }
    return $fixed
}

# 线上卷必须自带的模型资产。线上模式不跑本地大模型，但三样东西仍然是硬依赖：
#   models/silero_vad.onnx      VAD 切句，缺了就降级到 RMS，安静环境会切错
#   models/polish_lora/*.txt   三种整理实现都从本地读人格 system，线上整理也不例外
#   models/kws-model          语音唤醒；只取代码硬编码的那 4 个文件，其余变体是死文件
# 注：唤醒模型实际落在安装目录根的 kws-model/（WakeOptions.ModelDir 默认值），不在 models/ 下。
# 本地卷不带这些：本地用户本来就要自备整套 models，多打一份只会重复。
function Copy-OnlineModelAssets([string]$stage) {
    $modelsOut = Join-Path $stage 'models'
    New-Item -ItemType Directory -Path $modelsOut -Force | Out-Null

    $vad = Join-Path $ModelsDir 'silero_vad.onnx'
    if (-not (Test-Path -LiteralPath $vad)) { Fail "线上卷需要 $vad，但仓库里不存在" }
    Copy-Item -LiteralPath $vad -Destination (Join-Path $modelsOut 'silero_vad.onnx') -Force

    $loraSrc = Join-Path $ModelsDir 'polish_lora'
    if (-not (Test-Path -LiteralPath $loraSrc)) { Fail "线上卷需要 $loraSrc，但仓库里不存在" }
    $loraOut = Join-Path $modelsOut 'polish_lora'
    New-Item -ItemType Directory -Path $loraOut -Force | Out-Null
    $prompts = @(Get-ChildItem -LiteralPath $loraSrc -File -Filter '*_prompt.txt')
    if ($prompts.Count -eq 0) { Fail "$loraSrc 下没有 *_prompt.txt，线上整理会因缺提示词失败" }
    foreach ($p in $prompts) { Copy-Item -LiteralPath $p.FullName -Destination $loraOut -Force }

    # 唤醒模型：与 SherpaWakeWordSpotter 里的常量逐字对应。
    # chunk-8 变体和 fp32 encoder 从不被读取，打完就是 26 MB 无用体积，故不入包。
    # en.phone 只在唤醒词含英文时用到，缺了会按无读音跳过并记一条警告，这 3 MB 不赚。
    $kwsFiles = @(
        'encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx',
        'decoder-epoch-13-avg-2-chunk-16-left-64.onnx',
        'joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx',
        'tokens.txt'
    )
    if (-not (Test-Path -LiteralPath $KwsDir)) {
        Fail "线上卷需要唤醒模型 $KwsDir，但仓库里不存在。若本次不打算带唤醒，请先修订本节白名单"
    }
    $kwsOut = Join-Path $stage 'kws-model'
    New-Item -ItemType Directory -Path $kwsOut -Force | Out-Null
    foreach ($name in $kwsFiles) {
        $src = Join-Path $KwsDir $name
        if (-not (Test-Path -LiteralPath $src)) { Fail "唤醒模型缺少 $name（预期在 $KwsDir）" }
        Copy-Item -LiteralPath $src -Destination $kwsOut -Force
    }
}

function Assert-PackageContent([string]$zipPath, [string]$rid, [string]$edition) {
    # 三卷的差异全在「打进去什么」上，所以这里按卷反查内容。
    # 只看中央目录，不解压：几百 MB 的包解一遍只为数文件不划算。
    $archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $names = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
    }
    finally { $archive.Dispose() }

    $has = {
        param([string]$pattern)
        return [bool]($names | Where-Object { $_ -like $pattern } | Select-Object -First 1)
    }
    $exe = if ($rid.StartsWith('win')) { "$ExeBase.exe" } else { $ExeBase }

    if ((& $has 'data') -or (& $has 'data/*')) { Fail "$zipPath 含用户数据目录 data/" }
    if (-not (& $has $exe)) { Fail "$zipPath 缺少可执行体 $exe" }
    if (-not (& $has 'edition.json')) { Fail "$zipPath 缺少 edition.json，首启会退回硬编码默认值" }

    switch ($edition) {
        'online' {
            if (& $has 'runtimes/*') { Fail "$zipPath 是线上卷，不应含 runtimes/" }
            foreach ($required in @(
                'models/silero_vad.onnx',
                'models/polish_lora/basic_prompt.txt',
                'models/polish_lora/review_prompt.txt',
                'kws-model/tokens.txt',
                'kws-model/encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx',
                'kws-model/decoder-epoch-13-avg-2-chunk-16-left-64.onnx',
                'kws-model/joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx')) {
                if (-not (& $has $required)) { Fail "$zipPath 缺少线上模式必需的 $required" }
            }
            if (& $has 'models/Qwen*') { Fail "$zipPath 不应包含 ASR 主模型" }
        }
        'local' {
            if (-not (& $has "runtimes/$rid/native/*")) { Fail "$zipPath 是本地卷，应含 runtimes/$rid/native/" }
        }
        'local-nocuda' {
            if (-not (& $has "runtimes/$rid/native/*")) { Fail "$zipPath 是本地卷，应含 runtimes/$rid/native/" }
            if (& $has "runtimes/$rid/native/cuda12/*") { Fail "$zipPath 是 local-nocuda 卷，不应含 cuda12" }
            if (($names | Where-Object { $_ -like "runtimes/$rid/native/vulkan/*" }).Count -eq 0) {
                Fail "$zipPath 删了 CUDA 又没留 Vulkan，本地推理将只能跑 CPU"
            }
        }
    }

    # 供应商子进程是线上模式的命脉，三卷都必须有。
    foreach ($id in $providerIds) {
        $entry = "speechs/$id/$rid/$(Get-ProviderExecutableName $id $rid)"
        if (-not (& $has $entry)) { Fail "$zipPath 缺少供应商子进程 $entry" }
    }
}

function New-EditionPackage([string]$rid, [string]$outDir, [string]$edition) {
    $zipName = "$ExeBase-$target-$rid-$edition.zip"
    $zipPath = Join-Path $VersionDir $zipName
    if (Test-Path $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

    # Compress-Archive 没有排除参数，先把要进包的内容复制/硬链接到暂存目录再压；
    # 否则模型目录（junction）会被跟随压进每个平台包。
    $stage = Join-Path $VersionDir ".stage-$rid-$edition"
    if (Test-Path $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    try {
        foreach ($item in Get-ChildItem -LiteralPath $outDir -Force) {
            # 模型目录是 junction 且不随包分发；其余（包括 note/）照旧进包。
            if ($item.Name -in @('data', 'models', 'kws-model')) { continue }
            # 线上卷整个 runtimes/ 都不进包：那是本地推理的原生后端，里面全是用不上的 llama/ggml。
            if ($edition -eq 'online' -and $item.Name -eq 'runtimes') { continue }
            if ($item.PSIsContainer) {
                if ($IsWindows) { Copy-TreeHardlink $item.FullName (Join-Path $stage $item.Name) }
                else { Copy-Item -LiteralPath $item.FullName -Destination $stage -Recurse -Force }
            }
            else {
                Copy-Item -LiteralPath $item.FullName -Destination $stage -Force
            }
        }

        if ($edition -eq 'local-nocuda') {
            # ggml-cuda 单个目录就占整包 78%，没有 NVIDIA 卡的用户白下 230 MB。
            # 删掉后 Auto 探测会自然落到 Vulkan 或 CPU（LlamaNativeBackend 是逐个试的）。
            $cuda = Join-Path $stage (Join-Path 'runtimes' (Join-Path $rid 'native/cuda12'))
            if (Test-Path -LiteralPath $cuda) {
                Remove-Item -LiteralPath $cuda -Recurse -Force
                Write-Info "$rid 已移除 runtimes/$rid/native/cuda12"
            }
            else {
                Write-Warn2 "$rid 产物没有 cuda12，local-nocuda 与 local 内容相同"
            }
        }

        if ($edition -eq 'online') { Copy-OnlineModelAssets $stage }

        # 发行版预设：线上卷写线上默认配置，其余两卷写本地默认配置。
        # 运行时只在用户还没有 config.json 时用它，已安装用户的配置不受影响。
        $preset = if ($edition -eq 'online') { 'edition-online.json' } else { 'edition-local.json' }
        $presetPath = Join-Path $PresetsDir $preset
        if (-not (Test-Path -LiteralPath $presetPath)) { Fail "缺少发行版预设 $presetPath" }
        Copy-Item -LiteralPath $presetPath -Destination (Join-Path $stage 'edition.json') -Force

        Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zipPath -CompressionLevel Optimal
    }
    finally { if (Test-Path $stage) { Remove-Item -LiteralPath $stage -Recurse -Force } }

    # Windows 靠扩展名识别可执行体，无需权限位；Linux / macOS 必须补上。
    if (-not $rid.StartsWith('win')) {
        $executables = @($ExeBase)
        foreach ($id in $providerIds) {
            $executables += "speechs/$id/$rid/$(Get-ProviderExecutableName $id $rid)"
        }
        $fixedCount = Set-ZipUnixPermissions $zipPath $executables
        Write-Info "$zipName 已补 Unix 权限位（$($executables -join ', ') = 0755，$fixedCount 个条目）"
    }

    Assert-PackageContent $zipPath $rid $edition

    $zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
    Write-Ok "$zipName（$zipMb MB）"
    if ($zipMb -ge 2048) { Fail "$zipPath 达 $zipMb MB，超过 GitHub 单附件 2 GiB 上限" }
    return $zipPath
}

$packagePaths = @()
if ($Final -or $Package) {
    Write-Step '打包程序包（按发行卷）'

    Push-Location $Root
    try {
        foreach ($rid in $publishDirs.Keys) {
            foreach ($edition in $packageMatrix[$rid]) {
                $packagePaths += New-EditionPackage $rid $publishDirs[$rid] $edition
            }
        }
        Write-Ok "共 $($packagePaths.Count) 个程序包"
    }
    finally { Pop-Location }
}


Write-Step '推送'

Push-Location $Root
try {
    if ($NoPush) {
        Write-Warn2 '按 -NoPush 跳过推送（模型不上传，仅程序包会推送）'
    }
    else {
        Invoke-Checked 'git' @('push', 'origin', 'HEAD') '推送 master'
        Write-Ok '代码已推送到 origin'

        if ($Final) {
            # 版本 Release：只带本次实打出来的卷。不从目录 glob——
            # 重跑同一版本号时旧文件还在，glob 会把上一轮删掉卷的包也传上去。
            $noteFile = Join-Path (Join-Path $publishDirs[$rids[0]] 'note') "$target.md"
            $assets = @($packagePaths | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Get-Item -LiteralPath $_ })
            if ($assets.Count -eq 0) { Fail '未找到平台程序包，无法创建 Release' }
            # 上限校验必须放在打 tag 之前：先建 tag 再发现超限，会留下「有 tag 没 Release」的半成品，
            # 而 tag 一旦推送就不该移动。GitHub 超过 2 GiB 会直接拒收，这里提前报清是哪个文件。
            foreach ($a in $assets) {
                $mb = [math]::Round($a.Length / 1MB, 1)
                if ($mb -ge 2048) { Fail "$($a.Name) 达 $mb MB，超过 GitHub 单文件 2 GiB 上限，无法上传" }
            }

            if (@(git tag --list "v$target").Count -gt 0) { Fail "标签 v$target 已存在" }
            Invoke-Checked 'git' @('tag', '-a', "v$target", '-m', "发布 $target") "创建标签 v$target"
            Invoke-Checked 'git' @('push', 'origin', "v$target") "推送标签 v$target"

            $ghArgs = @('release', 'create', "v$target") + @($assets | ForEach-Object { $_.FullName }) + @('--title', "v$target", '--notes-file', $noteFile)
            Invoke-Checked 'gh' $ghArgs "创建 GitHub Release v$target"
            Write-Ok "GitHub Release 已创建：v$target（$($assets.Count) 个程序包）"
        }
    }
}
finally { Pop-Location }

# ---------------------------------------------------------------- 10. 汇总

Write-Step '完成'

$modelsSummary =
    if ($NoModels) { '未挂接（按 -NoModels）' }
    else { '已挂接到各平台目录（仅本地，不上传）' }

# 实际出包清单：每个文件一行，带卷名与体积，便于核对漏打或多打。
$packageSummary = ''
if ($packagePaths.Count -gt 0) {
    $packageSummary = ($packagePaths | ForEach-Object {
        $n = Split-Path -Leaf $_
        $m = [math]::Round((Get-Item $_).Length / 1MB, 1)
        "       $n  $m MB"
    }) -join "`n"
}

Write-Host @"
    版本    $target（$kindText）
    平台    $platformText
    提交    $sourceShort
    目录    releases/$target/
    记录    docs/发布/记录/版本记录.md
    分发    $(if ($Final) { '程序包上传 GitHub；模型不上传，需本地 models/ 提供' } elseif ($Package) { '仅本地出包，未上传（-Package）；模型不上传' } else { '未打包（预览版只出目录与记录）；模型不上传' })
"@ -ForegroundColor Gray

if ($packageSummary) {
    Write-Host "    程序包" -ForegroundColor Gray
    Write-Host $packageSummary -ForegroundColor Gray
}


exit 0
