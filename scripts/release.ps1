<#
.SYNOPSIS
    Netor.Sayinput 发布脚本：出可运行程序、记本版功能、推送到 GitHub。

.DESCRIPTION
    默认行为（不带 -Final）：递增预览号 → AOT 发布 → 生成版本记录 → 提交版本号与记录 → 推送 master。
    带 -Final：把预览号收成正式版 → 真实拷贝模型 → 打 tag → 建 GitHub Release。

.EXAMPLE
    release.cmd
    release.cmd -Note "修复首字丢失"
    release.cmd -Platform win-x64,linux-x64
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
  -NoModels                     不挂接模型（产物不可直接运行）
  -AllowDirty                   允许工作区有未提交改动时打正式 tag

不带 -Final 时递增预览号；带 -Final 时把预览期功能收成正式版。

模型包与软件版本解耦：
  -Final 时按 models/ 的内容算指纹，生成 models-<指纹> 标签的独立 Release。
  远端已有同指纹资产时直接跳过，不重复打包与上传；模型不变则用户升级软件也不必重下。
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
    $pdbs = Get-ChildItem -LiteralPath $outDir -Recurse -File -Filter '*.pdb' -ErrorAction SilentlyContinue
    if ($pdbs) {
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

function Assert-OwnWarnings([string]$rid) {
    # publish 已对 LLamaSharp 的 IL3000/IL2026/IL3050 放宽了 TreatWarningsAsErrors，
    # 否则第三方库会让整个 AOT 发布失败。这里把「本项目源码产生的警告」单独查出来，一条都不放过。
    #
    # 判定依据是 warning 之前的「文件路径」，不靠正文关键词：
    #   - 本仓源码：路径以仓库根开头，形如 ...\src\Netor.Sayinput.X\Foo.cs(1,2): warning CS0169
    #   - 第三方包：路径落在 NuGet 缓存或 ilcompiler 包目录
    #   - ILC 链分析：没有文件路径，以 "ILC : " 开头，属于被引用程序集
    $escRoot = [regex]::Escape($Root)
    $own = @()
    $third = 0
    foreach ($raw in $script:LastInvokeOutput) {
        $line = "$raw"
        if ($line -notmatch 'warning\s+(IL|CS|CA|MSB)?\d+') { continue }
        if ($line -match '^\s*ILC\s*:') { $third++; continue }
        $head = ($line -split '\bwarning\s')[0]
        if ($head -match '(?i)\\Packages\\|\\.nuget\\|ilcompiler') { $third++; continue }
        if ($head -match $escRoot) { $own += $line } else { $third++ }
    }
    if ($own.Count -gt 0) {
        Write-Warn2 "$rid 本项目源码产生 $($own.Count) 条警告："
        $own | Select-Object -First 5 | ForEach-Object { Write-Info $_.Trim() }
        Fail "$rid 存在本项目源码的编译/裁剪警告（第三方库警告不算）"
    }
    Write-Ok "$rid 本项目源码零警告（第三方库警告 $third 条，已忽略）"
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
        # LLamaSharp 自带 IL3000/IL2026/IL3050（第三方程序集，本仓无法修复），而
        # Directory.Build.props 开了 TreatWarningsAsErrors，会让整个 AOT 发布失败。
        # 仅对 publish 放宽；发布后由 Assert-OwnWarnings 专查本项目源码的警告。
        '-p:TreatWarningsAsErrors=false',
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

function Get-ProviderProject([string]$id) {
    # 约定：provider id 的连字符分段转 PascalCase，得到工程名。
    # echo -> Netor.Sayinput.Providers.Echo；my-asr -> Netor.Sayinput.Providers.MyAsr。
    $suffix = (($id -split '-') | ForEach-Object { if ($_) { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) } }) -join ''
    $csproj = Join-Path $Root "src/Netor.Sayinput.Providers.$suffix/Netor.Sayinput.Providers.$suffix.csproj"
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
        '-p:DebugSymbols=false',
        '-p:TreatWarningsAsErrors=false',
        '-p:TrimmerSingleWarn=false',
        '-o', $outDir
    )
    if ($rid -ne $hostRid) {
        $publishArgs += '-p:UsePublishAotCross=true'
        $publishArgs += '-p:PublishAotCrossDebug=false'
    }

    Invoke-Checked 'dotnet' $publishArgs "dotnet publish ($id/$rid)"

    $exeName = if ($rid.StartsWith('win')) { 'provider.exe' } else { 'provider' }
    $exePath = Join-Path $outDir $exeName
    if (-not (Test-Path -LiteralPath $exePath)) { Fail "$id/$rid 未产出 $exeName" }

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
            $smoke = Join-Path (Join-Path (Join-Path (Join-Path $publishDirs[$hostRid] 'speechs') $id) $hostRid) 'provider'
            if ($hostRid.StartsWith('win')) { $smoke = "$smoke.exe" }
            $script:LastInvokeOutput = @(& $smoke '--help' 2>&1 | ForEach-Object { "$_" })
            $smokeCode = $LASTEXITCODE
            # 约定：--help 属于参数层成功或参数错误，两者都算通过（05 §9.4 第 6 项）。
            if ($smokeCode -gt 2) { Fail "$id/$hostRid 冒烟失败：provider --help 退出码 $smokeCode" }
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
    # -Final 需要「真实目录」（Compress-Archive 会跟随 junction，把整个模型目标再压一遍），
    # 但逐字节拷贝 1.6 GB × 平台数毫无意义。硬链接下每个文件是独立目录项、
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
                [System.IO.File]::CreateHardLink($target, $file.FullName)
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

function Connect-Models([string]$outDir, [string]$name, [string]$source, [bool]$realCopy) {
    if (-not (Test-Path $source)) { Fail "模型目录不存在：$source" }
    $dest = Join-Path $outDir $name
    if (Test-Junction $dest) { & cmd /c rmdir "`"$dest`"" | Out-Null }
    elseif (Test-Path $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }

    if ($realCopy) {
        if ($IsWindows) { Copy-TreeHardlink $source $dest }
        else { Copy-Tree $source $dest }
        Write-Ok "$name 已就位为真实目录（可打包，不跟 junction）"
    }
    else {
        if (-not $IsWindows) { Copy-Tree $source $dest; Write-Ok "$name 已拷贝"; return }
        & cmd /c mklink /J "`"$dest`"" "`"$source`"" | Out-Null
        if ($LASTEXITCODE -ne 0) { Fail "创建 $name 目录链接失败" }
        Write-Ok "$name 已链接到仓库 models（预览版，省磁盘）"
    }
}

if ($NoModels) {
    Write-Warn2 '按 -NoModels 跳过模型，产物不能直接运行'
}
else {
    foreach ($rid in $publishDirs.Keys) {
        $outDir = $publishDirs[$rid]
        Connect-Models $outDir 'models' $ModelsDir ([bool]$Final)
        Connect-Models $outDir 'kws-model' $KwsDir ([bool]$Final)
    }
}

# ---------------------------------------------------------------- 6.1 模型指纹

# 模型与软件版本解耦：模型没变 → 指纹不变 → tag 不变 → 后续发布直接跳过
# 1.6 GB 的打包与上传，用户升级软件也不必重下模型。
#
# 指纹取「相对路径 | 字节数」清单的 SHA256，再叠上每个文件的 SHA256。
# 实测 1.6 GB / 25 个文件全量哈希约 1.4 s，比任何分段方案都简单且无碰撞余地。
function Get-ModelsFingerprint([string]$dir) {
    if (-not (Test-Path -LiteralPath $dir)) { Fail "模型目录不存在：$dir" }
    $modelRoot = (Resolve-Path -LiteralPath $dir).Path
    $lines = @()
    foreach ($file in @(Get-ChildItem -LiteralPath $modelRoot -File -Recurse -Force | Sort-Object FullName)) {
        $rel = $file.FullName.Substring($modelRoot.Length).TrimStart('\', '/').Replace('\', '/')
        $hasher = [System.Security.Cryptography.SHA256]::Create()
        try {
            $stream = [System.IO.File]::OpenRead($file.FullName)
            try { $digest = ($hasher.ComputeHash($stream) | ForEach-Object { $_.ToString('x2') }) -join '' }
            finally { $stream.Dispose() }
        }
        finally { $hasher.Dispose() }
        $lines += "$rel|$($file.Length)|$digest"
    }
    if ($lines.Count -eq 0) { Fail "模型目录为空：$dir" }
    $listHasher = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes(($lines -join "`n"))
        $fingerprint = ($listHasher.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) -join ''
    }
    finally { $listHasher.Dispose() }
    return [pscustomobject]@{ Hash = $fingerprint; FileCount = $lines.Count }
}

# 模型包所属的固定 Release 标识。全平台共用一份资产。
$modelsTag = ''
$modelsAsset = ''
$modelsZipPath = ''
$modelsReleaseExists = $false
$modelsRemoteAsset = $false
$modelsDownloadUrl = ''

if (-not $NoModels) {
    $fpSw = [Diagnostics.Stopwatch]::StartNew()
    # 预览版不打包模型，不付这 1.4 s 哈希；只有 -Final 才需要确定身份。
    $fingerprint = if ($Final) { Get-ModelsFingerprint $ModelsDir } else { $null }
    $fpSw.Stop()
    if ($fingerprint) {
        $fpShort = $fingerprint.Hash.Substring(0, 8)
        $modelsTag = "models-$fpShort"
        $modelsAsset = "$ExeBase-models-$fpShort.zip"
        $modelsZipPath = Join-Path (Join-Path $ReleasesDir 'models') $modelsAsset
        Write-Step '模型包标识（内容寻址）'
        Write-Ok "$modelsTag / $modelsAsset（$($fingerprint.FileCount) 个文件，指纹耗时 $([math]::Round($fpSw.Elapsed.TotalSeconds, 1)) s）"

        # 拼出稳定的下载直链。只要资产不删，URL 永远可下：用户升级软件不必换链接。
        # 仓库名可能带点（Netor.Sayinput），所以 repo 段只按 / 切，最后去掉可能的 .git 后缀。
        $slug = ''
        if ($remote -match 'github\.com[:/](?<owner>[^/]+)/(?<repo>[^/]+?)(?:\.git)?/?$') {
            $slug = "$($Matches['owner'])/$($Matches['repo'])"
        }
        if ($slug) {
            $modelsDownloadUrl = "https://github.com/$slug/releases/download/$modelsTag/$modelsAsset"
        }
        else {
            Write-Warn2 '未能从 origin 解析 GitHub 仓库，模型下载链接将只写相对位置'
        }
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

    # 过滤掉发布自身的提交
    $features = @($subjects | Where-Object { $_ -and $_ -notmatch '^发布\s' })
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
[void]$sb.AppendLine("- 产物：$ExeBase、models/、kws-model/、terms.txt")
if ($Final) {
    # 模型包名不再带软件版本号：模型没变时各版本共用同一份资产，升级软件不必重下模型。
    $modelsLine =
        if ($NoModels) { '（本次未提供模型包）' }
        elseif ($modelsDownloadUrl) { "[模型包 $modelsAsset]($modelsDownloadUrl)（全平台通用，与软件版本无关）" }
        else { "模型包 $modelsAsset（全平台通用，与软件版本无关）" }
    [void]$sb.AppendLine("- 模型：$modelsLine")
    [void]$sb.AppendLine("- 安装：主程序包 $ExeBase-$target-<rid>.zip 与模型包解压到同一目录，得到 $ExeBase 可执行体与 models/、kws-model/。")
    [void]$sb.AppendLine("- Linux / macOS 首次运行：zip 已写入权限位（可执行体 0755）；若解压工具丢失权限，手动执行 chmod +x $ExeBase。")
}
[void]$sb.AppendLine("")
$noteBody = $sb.ToString()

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
# 模型指纹与 tag 已在 §6.1 定下（本段开头即用）。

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

if ($Final) {
    Write-Step '打包正式版产物'
    Write-Info '模型与运行资源体积大且与平台无关，单独成包，避免单附件撞上 GitHub 2 GiB 上限。'

    # 模型包不再放进版本目录：它属于内容寻址的模型 Release，与软件版本无关。
    $ModelsShareDir = Join-Path $ReleasesDir 'models'
    if (-not (Test-Path $ModelsShareDir)) { New-Item -ItemType Directory -Path $ModelsShareDir -Force | Out-Null }

    Push-Location $Root
    try {
        # 每个平台只打主程序 + 运行资源，不含模型。
        foreach ($rid in $publishDirs.Keys) {
            $outDir = $publishDirs[$rid]
            $zipPath = Join-Path $VersionDir "$ExeBase-$target-$rid.zip"
            if (Test-Path $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

            # Compress-Archive 没有排除参数，先把主程序侧硬链接到暂存目录再压（不复制字节，零额外占用），
            # 否则模型目录会被一起压进每个平台包。
            $stage = Join-Path $VersionDir ".stage-$rid"
            if (Test-Path $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
            New-Item -ItemType Directory -Path $stage -Force | Out-Null
            try {
                foreach ($item in Get-ChildItem -LiteralPath $outDir -Force) {
                    if ($item.Name -in @('models', 'kws-model')) { continue }
                    if ($item.PSIsContainer) {
                        if ($IsWindows) { Copy-TreeHardlink $item.FullName (Join-Path $stage $item.Name) }
                        else { Copy-Item -LiteralPath $item.FullName -Destination $stage -Recurse -Force }
                    }
                    else {
                        Copy-Item -LiteralPath $item.FullName -Destination $stage -Force
                    }
                }
                Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zipPath -CompressionLevel Optimal
            }
            finally { if (Test-Path $stage) { Remove-Item -LiteralPath $stage -Recurse -Force } }

            # Windows 靠扩展名识别可执行体，无需权限位；Linux / macOS 必须补上。
            if (-not $rid.StartsWith('win')) {
                $execName = $ExeBase
                # 供应商子进程同样是可执行体，必须一并给 0755，否则解包后无法拉起。
                $executables = @($execName)
                foreach ($id in $providerIds) {
                    $executables += "speechs/$id/$rid/provider"
                }
                $fixedCount = Set-ZipUnixPermissions $zipPath $executables
                Write-Info "$rid 已补 Unix 权限位（$($executables -join ', ') = 0755，其余 0644，$fixedCount 个条目）"
            }

            $zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
            Write-Ok "releases/$target/$ExeBase-$target-$rid.zip（$zipMb MB，不含模型）"
            if ($zipMb -ge 2048) { Fail "$zipPath 达 $zipMb MB，超过 GitHub 单附件 2 GiB 上限" }
        }

        # ---------------------------------------------------------------- 模型包（内容寻址）
        # 指纹、tag、下载直链已在 §6.1 算出；这里只判断远端是否已有同内容资产。
        if ($NoModels) {
            Write-Warn2 '按 -NoModels 跳过模型包'
        }
        else {
            Write-Step '模型包（内容寻址）'

            # 远端已有同指纹资产就彻底跳过：不打包、不上传、不占本地磁盘。
            $remoteNames = @()
            try {
                $remoteNames = @(& gh release view $modelsTag --json assets --jq '.assets[].name' 2>$null)
                if ($LASTEXITCODE -eq 0) {
                    $modelsReleaseExists = $true
                    $modelsRemoteAsset = $remoteNames -contains $modelsAsset
                }
            }
            catch { $modelsReleaseExists = $false }
            if ($modelsRemoteAsset) {
                Write-Ok "远端已存在 $modelsTag/$modelsAsset，跳过打包与上传"
            }

            if (-not $modelsRemoteAsset) {
                if ($modelsReleaseExists) {
                    Write-Warn2 "$modelsTag 已存在但缺少 $modelsAsset，将补传"
                }

                # -Final 已经把模型挂成真实目录（不是 reparse point），可直接压缩。
                $modelSrc = $publishDirs[$rids[0]]
                $modelPaths = @((Join-Path $modelSrc 'models'), (Join-Path $modelSrc 'kws-model'))
                foreach ($mp in $modelPaths) {
                    if (Test-Junction $mp) { Fail "$mp 仍是 junction，打包会跟随链接；请确认 -Final 下已走 Copy-TreeHardlink" }
                }

                # 资产名就是内容指纹，同名即同内容。上一轮（例如 -NoPush 或上传失败）
                # 已压好的包可直接复用，不重压 1.6 GB；权限位修正本身是幂等的。
                if (Test-Path -LiteralPath $modelsZipPath) {
                    $reuseMb = [math]::Round((Get-Item $modelsZipPath).Length / 1MB, 1)
                    Write-Ok "复用已存在的模型包 releases/models/$modelsAsset（$reuseMb MB，跳过压缩）"
                }
                else {
                    $modelSw = [Diagnostics.Stopwatch]::StartNew()
                    Compress-Archive -Path $modelPaths -DestinationPath $modelsZipPath -CompressionLevel Optimal
                    $modelSw.Stop()
                    Write-Info "模型包压缩耗时 $([math]::Round($modelSw.Elapsed.TotalSeconds, 0)) s"
                }

                # 模型目录里没有可执行文件，全部条目写 0644。
                # kws-model 含 test_wavs 空目录，Compress-Archive 会丢掉空目录，
                # 但模型加载只读文件路径，不受影响。
                $fixedCount = Set-ZipUnixPermissions $modelsZipPath @()
                Write-Info "模型包已补 Unix 权限位（全部 0644，$fixedCount 个条目）"

                $modelMb = [math]::Round((Get-Item $modelsZipPath).Length / 1MB, 1)
                Write-Ok "releases/models/$modelsAsset（$modelMb MB，全平台通用）"
                if ($modelMb -ge 2048) {
                    Fail "$modelsAsset 达 $modelMb MB，超过 GitHub 单附件 2 GiB 上限；需拆分模型包或改用其他分发方式。"
                }
            }
        }
    }
    finally { Pop-Location }
}

# 模型 Release 的说明正文。资产是内容寻址的，一个 Release 对应一份确定的模型内容，
# 所以说明里直接写指纹与适用方式，不再绑软件版本号。
#
# 用单引号 here-string：Markdown 代码点需要用反引号，而双引号字符串会把反引号当转义符吃撑。
$modelsNoteBody = ''
if ($Final -and -not $NoModels) {
    $modelsNoteTemplate = @'
# {TAG}

{EXE} 的推理模型包，全平台通用，与软件版本无关。软件升级不需要重新下载本包。

- 内容指纹：{HASH}
- 文件数：{COUNT}
- 资产：{ASSET}

## 安装

把本包解压到与主程序包相同的目录，得到 {MODELDIR} 与 {KWSDIR} 两个目录。

## 说明

- 本 Release 不是可运行版本，最新版程序请到 Releases 页的正式版下载。
- 只要模型文件不变，后续软件版本会直接引用同一本包（同一 URL）。
- 模型文件已写入 Unix 权限位 0644；Windows 不受影响。
'@
    $modelsNoteBody = $modelsNoteTemplate.
        Replace('{TAG}', $modelsTag).
        Replace('{EXE}', $ExeBase).
        Replace('{HASH}', $fingerprint.Hash).
        Replace('{COUNT}', [string]$fingerprint.FileCount).
        Replace('{ASSET}', $modelsAsset).
        Replace('{MODELDIR}', '`models/`').
        Replace('{KWSDIR}', '`kws-model/`')
}

# 本次发布提交的完整 SHA：模型 Release 新建 tag 时要用它作为目标，
# 必须是一个已经推送到远端的提交。
$finalCommit = ''
Push-Location $Root
try { $finalCommit = (git rev-parse HEAD).Trim() } finally { Pop-Location }

Write-Step '推送'

Push-Location $Root
try {
    if ($NoPush) {
        Write-Warn2 '按 -NoPush 跳过推送'
        if ($Final -and -not $NoModels -and -not $modelsRemoteAsset) {
            Write-Warn2 "模型包未上传，需手动上传：$modelsZipPath"
        }
    }
    else {
        Invoke-Checked 'git' @('push', 'origin', 'HEAD') '推送 master'
        Write-Ok '代码已推送到 origin'

        if ($Final) {
            # 1) 模型 Release：内容寻址。已存在同指纹资产就完全跳过，不重传 1.6 GB；
            #    使用 --prerelease --latest=false，避免抢占 Latest 并让用户误以为它是可运行版本。
            if ($NoModels) {
                Write-Warn2 '按 -NoModels 未生成模型包'
            }
            elseif ($modelsRemoteAsset) {
                Write-Ok "模型包已在 $modelsTag 上，跳过上传"
            }
            else {
                $modelsNoteFile = Join-Path $ModelsShareDir "$modelsTag.md"
                Set-Content -LiteralPath $modelsNoteFile -Value $modelsNoteBody -Encoding utf8
                if ($modelsReleaseExists) {
                    Invoke-Checked 'gh' @('release', 'upload', $modelsTag, $modelsZipPath, '--clobber') "补传模型包到 $modelsTag"
                    Write-Ok "模型包已补传到 $modelsTag"
                }
                else {
                    $modelsGhArgs = @('release', 'create', $modelsTag, $modelsZipPath,
                        '--title', "$modelsTag 模型包", '--notes-file', $modelsNoteFile,
                        '--prerelease', '--latest=false', '--target', $finalCommit)
                    Invoke-Checked 'gh' $modelsGhArgs "创建模型 Release $modelsTag"
                    Write-Ok "模型 Release 已创建：$modelsTag"
                }
                # 远端已有副本，本地 1.6 GB 暂存不再保留，避免每次发布都多占一份磁盘。
                if (Test-Path -LiteralPath $modelsZipPath) {
                    Remove-Item -LiteralPath $modelsZipPath -Force
                    Write-Info "已删除本地暂存：releases/models/$modelsAsset"
                }
            }

            # 2) 版本 Release：只带程序包，模型包不在其中。
            if (@(git tag --list "v$target").Count -gt 0) { Fail "标签 v$target 已存在" }
            Invoke-Checked 'git' @('tag', '-a', "v$target", '-m', "发布 $target") "创建标签 v$target"
            Invoke-Checked 'git' @('push', 'origin', "v$target") "推送标签 v$target"

            $noteFile = Join-Path (Join-Path $publishDirs[$rids[0]] 'note') "$target.md"
            # 只收平台程序包：模型包就算残留在版本目录里也不能跟着进版本 Release。
            $assets = @(Get-ChildItem -LiteralPath $VersionDir -Filter '*.zip' -File |
                Where-Object { $_.Name -notlike '*-models.zip' } |
                ForEach-Object { $_.FullName })
            if ($assets.Count -eq 0) { Fail '未找到平台程序包，无法创建 Release' }
            $ghArgs = @('release', 'create', "v$target") + $assets + @('--title', "v$target", '--notes-file', $noteFile)
            Invoke-Checked 'gh' $ghArgs "创建 GitHub Release v$target"
            Write-Ok "GitHub Release 已创建：v$target（$($assets.Count) 个程序包）"
        }
    }
}
finally { Pop-Location }

# ---------------------------------------------------------------- 10. 汇总

Write-Step '完成'

$modelsSummary =
    if (-not $Final) { '（预览版不打包模型）' }
    elseif ($NoModels) { '按 -NoModels 跳过' }
    elseif ($modelsRemoteAsset) { "$modelsTag（远端已存在，未重复上传）" }
    elseif ($modelsReleaseExists) { "$modelsTag（补传资产）" }
    else { "$modelsTag（本版新建）" }

Write-Host @"
    版本    $target（$kindText）
    平台    $platformText
    提交    $sourceShort
    目录    releases/$target/
    记录    docs/发布/记录/版本记录.md
    模型    $modelsSummary
"@ -ForegroundColor Gray

if ($modelsDownloadUrl) {
    Write-Host "    下载    $modelsDownloadUrl" -ForegroundColor Gray
}

exit 0
