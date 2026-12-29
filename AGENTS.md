# HexDesk 本地 Agent 安装指南

适用于用户请你在自己的 Windows 电脑上安装或排查海斗助手。目标是交付能打开的程序目录。只要用户已有可用版本，就先检查它，无需重新下载。普通用户看 [README](README.md)。

## 先确认现状

- 用 PowerShell，在包含 `Desktop` 和 `tools` 的项目根目录执行。需要 Windows 10 或 11 x64。不要在 ZIP 预览里运行，也不要使用管理员权限启动客户端。
- 如果用户有完整程序目录，直接对其中的 `海斗助手.exe` 做下面的安装检查。不要单独移动 EXE。更新或重装时保留原目录，在新解压的副本里操作，避免覆盖可用版本或本地修改。
- 如果下载的是旧版源码，可能没有「一键安装.cmd」。有 `tools/refresh.py` 和 `Desktop/build.cmd` 即可按下文安装。用户双击用的脚本会等待按键，Agent 请直接运行下列命令。

## 检查依赖

```powershell
[Environment]::Is64BitOperatingSystem
python -I -B -c "import sys; print(sys.version); sys.exit(sys.version_info < (3,10))"
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (Test-Path $vswhere) {
    & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 Microsoft.Component.MSBuild -property installationPath
}
(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full').Release
```

需要 Python 3.10+、.NET Framework 4.8 或更高（Release 至少 528040）、MSVC x64、MSBuild、Roslyn、Windows SDK 和 C++/WinRT。没有 VS 安装路径时检查是否已安装「使用 C++ 的桌面开发」。[Python](https://www.python.org/downloads/windows/) 和 [微软生成工具](https://visualstudio.microsoft.com/visual-cpp-build-tools/) 均有官方安装入口。缺少系统组件时说明影响和安装范围，按用户授权处理。不要关闭安全软件或添加排除项。

## 在新副本中安装

仅在用户允许联网且有权使用相应数据时准备固定版。已有可信快照就离线构建。首次联网安装也会尝试在本机生成标准技能模板。数据来自 [ARAMKit](https://aramkit.cn/zh-CN) 的全分段、高分段公开汇总和 Riot Data Dragon，详见 [数据说明](DATA.md) 和 [第三方声明](THIRD_PARTY_NOTICES.md)。不要下载或运行第三方游戏助手。

```powershell
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath '.\cache\database\meta.json' -PathType Leaf) -or
    -not (Test-Path -LiteralPath '.\cache\updater\catalog.json' -PathType Leaf)) {
    python -I -B tools/refresh.py --baseline
    if ($LASTEXITCODE -ne 0) { throw '数据准备失败，停止安装' }
    python -I -B tools/prepare_skills.py --fetch
    if ($LASTEXITCODE -ne 0) { Write-Warning '技能模板未生成，仍可使用头像识别。' }
}
& '.\Desktop\build.cmd'
if ($LASTEXITCODE -ne 0) { throw '构建失败，保留原程序' }
```

构建工具自动执行安装检查。若安装使用已有快照且没有 `cache/skills.bin`，可按[技能模板说明](DATA.md#技能图标)补齐后重建。内置库可离线使用。程序默认每天检查一次 ARAMKit 数据，按用户偏好在「设置 → 自动更新数据」管理。手动更新点右下角的版本号。更新和回退均在下次启动时生效。下载失败或数据不一致时保留旧版，不要跳过校验、拼接数据或改写占比。

## 验证并交付

在项目根目录执行。检查已安装的程序时，把第一行换成实际 EXE 的完整路径。

```powershell
$exe = (Resolve-Path -LiteralPath '.\Desktop\out\海斗助手.exe' -ErrorAction Stop).Path
$result = Start-Process -FilePath $exe -ArgumentList '--check-install' -WindowStyle Hidden -Wait -PassThru
if ($result.ExitCode -ne 0) { throw "安装检查失败，退出码 $($result.ExitCode)" }
"安装检查通过 $exe"
```

- **失败时**　核对 `out/database` 下的 `meta.json`、`all`、`high` 和 `out/updater` 是否齐备，再检查程序同目录配置、说明与 x64 的 `HexCapture.dll`。不要用旧版单分段文件补缺。只报告必要且脱敏的信息。
- **通过后**　给用户实际 EXE 路径和一句操作说明「每次打开海斗助手，在本局右上角点开始识别，再切回英雄联盟」。默认启动暂停，不要代点开始、确认授权或改变设置。安装检查不验证显卡捕获、简体中文 OCR 或实际对局。不要声称实战已验证。
- **隐私**　安装无需启动游戏、绑定窗口、抓图或读取战绩。不要上传画面、日志、用户目录、凭据、缓存、生成文件或编译产物。不得注入、读取游戏内存或模拟游戏输入。
- **点击辅助记卡**　默认关闭，独立偏好为 %LOCALAPPDATA%\HexDesk\ClickPick.public.on。由用户在「设置」主动开启或关闭。不要代写标记、读取输入或用实际点击验证安装。

## 在用户本机排查识别问题

实时日志默认关闭。不要为安装或自检开启日志。由用户在「设置」手动开关，跨局和重启后保持设置。仅在获准时读取指定时段，留在本机分析。`%LOCALAPPDATA%\HexDesk\Logs\live.jsonl` 是当前文件，`live.1.jsonl` 到 `live.4.jsonl` 由新到旧。逐行按 UTF-8 解析 JSON，先把用户报告的本地时间换成 UTC，再核对 `utc`。

排查浮窗消失时，对照 `event`、`result`、`reason`、`visible`、`overlayOn` 和识别耗时 `ms`。完整候选为 `Full`，部分为 `Partial`，读不全为 `Unreadable`。普通战斗中的 `NoOffer` 不代表报错。`changedMask` 是同轮候选变化的线索，无法证明用户点了重随。出现 `dropped` 表示有记录丢失。停写、轮换或强制退出也可能留下时间缺口。

- **自动接入**　先核对「设置 → 全自动」、暂停状态和目标是否在前台。曾关闭时会留下 `%LOCALAPPDATA%\HexDesk\Automatic.off`。通过界面恢复，勿删除用户偏好或修改安全设置。
- **选人标签**　分别核对备战席 `benchLabels`、左侧已选 `sidebarLabels`、中央候选 `choiceLabels` 和布局更新 `draftUpdate`，并检查是否切窗、移动或缩放。浮窗可见不代表每一行标签都能显示。
- **本人英雄**　「选人待核」是皮肤页英雄名与同帧左侧队伍核对后的临时结果，仅在内存中接续一次，不作为已确认身份写入日志。核对 `selfSource`、`skillSlots`、`selfConflict`。技能缺失时检查 `Desktop/out/assets/skills.bin`，缺少模板仍可用头像。遇到冲突让用户在本局手选，勿降低阈值或猜测结果。
- **点击复核**　开启后仅在已核验的前台对局、身份轮次明确且卡面完整时短暂检查左键。实时日志的 `pickCheck` 为固定状态。`LayoutBlocked` 表示布局未通过核验，`StaleOffer` 表示画面已过期。`OfferReady` 或 `OfferUnclear` 附带的 `pickReady` 是可确认的栏数，不能用来推断用户选了哪张卡。`PlayConfirmed` 表示返回战斗后确认，`InventoryConfirmed` 表示由持有标记或底部识别确认。其他状态不能证明用户点过哪张卡。不要收集点击、位置或轨迹。
- **底部记卡**　查看 `hudReason`、`hudScanned` 和 `hudChecked`。调用比对不代表已有图标模板，默认安装可以核对已选文字。图标需另按 [DATA.md](DATA.md) 准备。`hudRawHits` 是初步命中数，`hudAmbiguous` 是未能区分的数量，`hudOffered` 是本局候选参考数量。`hudCandidates` 与 `hudVotes` 按顺序对应，`hudAdded` 表示当次实际新增数。撤销的卡本局不会再次自动记入。
- **捕获黄框**　隐藏偏好默认开。用户主动开始识别或识别中开启该选项时，系统可能要求授权。关闭偏好保存在 `%LOCALAPPDATA%\HexDesk\Border.off`。不要代点、删文件或修改系统策略。
- **自动复盘**　默认开，独立于实时日志，只保存在 `%LOCALAPPDATA%\HexDesk\Matches`。关闭标记为 `%LOCALAPPDATA%\HexDesk\AutoArchive.off`。安装和检查无需读取这两个位置。用户可在复盘页手动更正、补记和删除。
- **胜负未确认**　提示用户让结算页留在前台片刻。局内有标题补读，赛后只对当前已核实且胜负未定的对局限时核对客户端总结页，最长 120 秒。仅在获准检查的日志时段内核对 `Settlement` 事件的 `step`。例如 `GameAccepted` 或 `ClientAccepted` 表示画面判定通过，`Saved` 表示保存成功，`Protected` 表示保留已有结果，`WriteFailed` 表示保存失败。`ClientTransition` 表示等待页面切换，`ClientLeft` 表示已离开结算，`ClientExpired` 表示等待超时。窗口消失、退出游戏或缺少事件都不能判定胜负。
