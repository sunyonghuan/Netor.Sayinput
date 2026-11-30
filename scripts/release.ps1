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
    [string]$Platform = 'win-x64',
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

  -Platform win-x64,linux-x64   发布平台，逗号分隔，all 表示全部（默认 win-x64）
  -Note "文字"                   本版做了什么，写进版本记录
  -Final                        正式发布：去掉预览号、打 tag、建 GitHub Release
  -Version 0.2.0-preview.1      强制指定版本号
  -NoPush                       只出产物和记录，不推送
  -NoModels                     不挂接模型（产物不可直接运行）
  -AllowDirty                   允许工作区有未提交改动时打正式 tag

不带 -Final 时递增预览号；带 -Final 时把预览期功能收成正式版。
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

$hostOs = if ($IsWindows) { 'windows' } elseif ($IsMacOS) { 'macos' } else { 'linux' }
foreach ($rid in $rids) {
    $ridOs = $rid.Split('-')[0]
    $ridOs = if ($ridOs -eq 'osx') { 'macos' } elseif ($ridOs -eq 'win') { 'windows' } else { 'linux' }
    if ($ridOs -ne $hostOs) {
        Fail "当前系统是 $hostOs，无法构建 $rid 的 Native AOT 产物（跨系统原生编译不受支持）。请在对应系统上执行同一条命令。"
    }
}
Write-Ok "平台：$($rids -join ', ')"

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
    Invoke-Checked 'dotnet' $publishArgs "dotnet publish ($rid)"

    Assert-OwnWarnings $rid


    # AOT 断言
    $exeName = if ($rid.StartsWith('win')) { 'Netor.Sayinput.Desktop.exe' } else { 'Netor.Sayinput.Desktop' }
    $exePath = Join-Path $outDir $exeName
    if (-not (Test-Path $exePath)) { Fail "$rid 未产出可执行体 $exeName" }

    $aotMarkers = @(Get-ChildItem -LiteralPath $outDir -File -Filter 'hostfxr.dll' -ErrorAction SilentlyContinue) +
                  @(Get-ChildItem -LiteralPath $outDir -File -Filter 'coreclr.dll' -ErrorAction SilentlyContinue) +
                  @(Get-ChildItem -LiteralPath $outDir -File -Filter 'Netor.Sayinput.Desktop.dll' -ErrorAction SilentlyContinue)
    if ($aotMarkers.Count -gt 0) {
        Fail "$rid 产物含托管运行时/程序集（$($aotMarkers.Name -join ', ')），不是真正的 Native AOT 输出"
    }

    Write-Ok "$rid 已产出 AOT 可执行体（$([math]::Round((Get-Item $exePath).Length / 1MB, 1)) MB）"
    Trim-PublishDir $outDir $rid
    return $outDir
}

$publishDirs = [ordered]@{}
foreach ($rid in $rids) {
    $publishDirs[$rid] = Publish-Rid $rid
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

function Connect-Models([string]$outDir, [string]$name, [string]$source, [bool]$realCopy) {
    if (-not (Test-Path $source)) { Fail "模型目录不存在：$source" }
    $dest = Join-Path $outDir $name
    if (Test-Junction $dest) { & cmd /c rmdir "`"$dest`"" | Out-Null }
    elseif (Test-Path $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }

    if ($realCopy) {
        Copy-Tree $source $dest
        Write-Ok "$name 已真实拷贝"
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
[void]$sb.AppendLine("- 产物：Netor.Sayinput.Desktop$(if ($isPreview -or $Final) { '' })、models/、kws-model/、terms.txt")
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


# ---------------------------------------------------------------- 9. 打包与推送

if ($Final) {
    Write-Step '打包正式版产物'
    Push-Location $Root
    try {
        foreach ($rid in $publishDirs.Keys) {
            $zipPath = Join-Path $VersionDir "Netor.Sayinput-$target-$rid.zip"
            if (Test-Path $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
            Compress-Archive -Path (Join-Path $publishDirs[$rid] '*') -DestinationPath $zipPath -CompressionLevel Optimal
            $mb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
            Write-Ok "releases/$target/Netor.Sayinput-$target-$rid.zip（$mb MB）"
        }
    }
    finally { Pop-Location }
}

Write-Step '推送'

Push-Location $Root
try {
    if ($NoPush) {
        Write-Warn2 '按 -NoPush 跳过推送'
    }
    else {
        Invoke-Checked 'git' @('push', 'origin', 'HEAD') '推送 master'
        Write-Ok '代码已推送到 origin'

        if ($Final) {
            if (@(git tag --list "v$target").Count -gt 0) { Fail "标签 v$target 已存在" }
            Invoke-Checked 'git' @('tag', '-a', "v$target", '-m', "发布 $target") "创建标签 v$target"
            Invoke-Checked 'git' @('push', 'origin', "v$target") "推送标签 v$target"

            $noteFile = Join-Path (Join-Path $publishDirs[$rids[0]] 'note') "$target.md"
            $assets = @(Get-ChildItem -LiteralPath $VersionDir -Filter '*.zip' -File | ForEach-Object { $_.FullName })
            $ghArgs = @('release', 'create', "v$target") + $assets + @('--title', "v$target", '--notes-file', $noteFile)
            Invoke-Checked 'gh' $ghArgs "创建 GitHub Release v$target"
            Write-Ok "GitHub Release 已创建：v$target"
        }
    }
}
finally { Pop-Location }

# ---------------------------------------------------------------- 10. 汇总

Write-Step '完成'

Write-Host @"
    版本    $target（$kindText）
    平台    $platformText
    提交    $sourceShort
    目录    releases/$target/
    记录    docs/发布/记录/版本记录.md
"@ -ForegroundColor Gray

if ($isPreview) {
    Write-Host "    下一步  验收无误后执行 release.cmd -Final 收成正式版并打 tag" -ForegroundColor DarkCyan
}

exit 0
