# 海斗助手

海斗助手是 Windows x64 离线客户端。可按英雄和轮次对比海克斯，查看双卡样本、装备路线和本机复盘记录。使用窗口识别前，请先确认所在平台和模式允许使用此类辅助工具。本项目未经游戏运营方审核或授权背书。

## 开始使用

1. 从源码构建后，将 `Desktop/out` 整个目录保存在一起，运行 `海斗助手.exe`。无需管理员权限。可以先手选英雄、按 `/` 搜索卡名，或在未绑定时进入捕获设置，点击「打开模拟卡面」练习。
2. 需要实时提示时，在捕获设置中刷新列表，选定对局窗口，点击「绑定并开启自动」，再切回目标。也可以只绑定，按需识别。刷新列表只更新可选窗口。切出目标时识别暂停，停止并解绑可释放绑定。
3. 确认本人英雄。首位英雄只用于离线查询。启用本人识别后，仅在受支持的前台对局窗口连续识别一致才会确认。手选优先。识别偏差请用纠正入口保留本局记录。自动轮次从首轮开始，中途加入时可指定起始轮，推测有误可手动调整。
4. 点击「按轮补记」核对实际持有的卡，点错可撤销。完整可靠的候选按轮在内存保留，包括重随前的选项。卡面消失不会自动记为已选。随机模式请用「额外卡」单独补记，合计最多六张，轮次统计仍为四轮。暂停和解绑保留候选，清空、换英雄或退出程序会重置。开始另一局前请清空。
5. 已选、已购和情境会改变出装建议。未确认卡时商店只给基础路线。双卡数据只说明对应两张卡的样本，留意样本量和其他英雄参考标记。推导路线没有独立的组合胜率。

| 绑定后的快捷键 | 作用 |
| --- | --- |
| Ctrl + Shift + F8 | 单次识别，短暂显示 |
| Ctrl + Shift + F9 | 开启持续识别或暂停 |
| Ctrl + Shift + 1 至 4 | 默认关闭。在捕获设置开启后，按从左到右的位置确认已选。需保持完整清晰的卡面直到复核通过 |

快捷键只影响助手，不会代选、购买或向游戏发送操作。窗口识别通过 Windows Graphics Capture 和 Direct3D 11 读取明确绑定的单个前台窗口，不注入、不读取游戏内存。识别可能受遮挡、缩放、字体、窗口保护和版本变化影响。请以实际画面为准，必要时改用手选。

主窗底部提供 90%、自动和 110% 三种界面缩放选项。复盘记录、已保存的笔记和本机偏好位于 `%LOCALAPPDATA%\HexDesk`。手动导出的记录由使用者保管。请勿将记录、图片、缓存、生成源码或编译产物提交到代码库。

## 从源码构建

需要 Windows 10 或 11 x64、.NET Framework 4.8、可从命令行调用的 Python 3（建议 3.11 或以上），以及 Visual Studio 或 Build Tools 的 MSBuild、Roslyn、MSVC x64 C++17 和带 C++/WinRT 头文件的 Windows SDK。窗口识别还需要支持窗口捕获的系统版本、可用的 D3D11 显卡和简体中文 OCR 语言组件。

仓库仅提供自有代码和说明，MIT 许可不涵盖第三方数据、商标或图片。请自行准备有权使用的完整本地快照。构建脚本不会下载这些文件。把快照放在仓库根目录的 `cache/`，随后在仓库根运行 PowerShell 命令。

```powershell
.\Desktop\build.cmd
```

脚本通过 `vswhere` 寻找工具。也可以把当前终端的 `VSINSTALLDIR` 设置为含 `Common7\Tools\VsDevCmd.bat` 的 Visual Studio 安装根目录，再运行同一命令。使用可写的源码目录，重新构建前应退出该输出目录中的客户端。

脚本先执行 `python -I -B tools/prepare_gear.py`，生成 `Desktop/Data/GearCatalog.cs`。随后构建本地数据包、原生捕获 DLL 和客户端，并自动检查安装。临时编译文件位于 `Desktop/obj`。更新快照后请整体重建并使用新的 `Desktop/out`，不要混用其他版本的 `book.bin`、装备用数据和程序。

**可选的卡片图标匹配**。默认构建无需 Pillow，仍可使用文字识别。若已备齐所有卡的授权图标，在安装 Pillow 9.1 或更新版本的 Python 环境中先运行 `python -B tools/prepare_icons.py`，再运行构建命令。图标需为正方形 PNG 或 WebP，路径由每张卡的 `icon` 字段指定，相对于版本目录，位于 `icons/` 内。若文件主名是 64 位十六进制值，需与内容 SHA-256 一致。快照变化后重新生成 `Desktop/Portrait/LocalIcons.cs`，或删除该生成文件并重建以关闭此功能。

## 快照格式

JSON 使用 UTF-8。`cache/snapshot.json` 包含 `version`（64 个小写十六进制字符），`patch`（数字主版本和次版本，以点分隔）和 `date`（YYYY-MM-DD）。以下文件全部放在 `cache/<version>/`，使用同一版本的中文数据。

| 文件 | 数据要求 |
| --- | --- |
| `heroes.json` | 英雄数组，含 `id`、`name`、`title` 和统计字段 |
| `augments.json` | 卡片数组，含 `id`、`name`、`description` 和 `rarity`。稀有度取 `kSilver`、`kGold` 或 `kPrismatic`。启用图标时还需 `icon` |
| `items.json` | 装备数组，含 `id`、`name` |
| `champion-riot.json` 和 `championN.png` | 英雄资料的 `data` 各项含 `key`、`id`、`image`，英雄编号须与英雄表一致。图集尺寸为 480 × 144，`image` 的 `sprite` 指向图集，`x/y/w/h` 对应网格上的 48 × 48 头像 |
| `item-riot.json` 和可选的 `itemN.png` | 装备资料的 `version` 需与 `patch` 对应并含第三段版本号。保留完整 `data`、`groups`、地图、价格、配方、说明和图集索引。缺装备图集时可使用文字 |
| `<英雄编号>.json` | 每位英雄一份详情，`id` 和 `hero` 与英雄表对应，含下述各项 |

统计字段为正整数 `sampleCount` 及 0 到 1 之间的 `winRate`、`pickRate`，比率最多四位小数。所有编号均为正整数，关联编号应能在对应表中找到。

- `all` 与 `stages` 的 `1` 到 `4` 各为卡片排行数组。每项含 `id`、从 1 连续排列的 `rank`、`tier`（S/A/B/C/D）及统计字段。各轮卡片应包含在全轮表内。
- `pairs` 使用两张不同卡的 `augmentIds`，`itemLinks` 使用 `augmentId` 和 `itemId`，两类均带统计字段。
- `builds` 包含 `sampleCount`、`items` 和 `archetypes`。流派含 `name`、统计字段及 `cores`。每条核心路线含三件 `itemIds`、`order`（可为空）、统计字段、`starters`、`boots` 和 `later`。起始套装使用 `itemIds`，单件使用 `itemId`，各自附统计字段。
- `combos` 各项含 `name`、`badge`、`summary`、`tips`、`anvils`、卡片编号数组 `cores` 和 `synergies`，以及装备数组 `items`。每件装备含 `id` 和布尔值 `core`。

字段与规则检查见 `tools/prepare_gear.py`、`Desktop/Data/prepare.py` 和 `Desktop/Arsenal/prepare.py`。装备规则依赖对应版本的中文名称、互斥组和配方。版本变更导致检查失败时，请核对本地资料和规则后再构建。

## 检查安装

可单独运行 `海斗助手.exe --check-install`。该命令只检查文件、数据及原生入口，不打开主窗、不采集画面，也不验证显卡、系统 OCR 或热键是否可用。从仓库根读取退出码可使用以下命令。

```powershell
$p = Start-Process -FilePath '.\Desktop\out\海斗助手.exe' -ArgumentList '--check-install' -Wait -PassThru -WindowStyle Hidden
$p.ExitCode
```

退出码 0 表示通过，1 表示读取或初始化异常，2 表示英雄或卡片表为空，3 表示缺少配置或说明文件，4 表示捕获 DLL 或入口不可用，5 表示装备包与目录不匹配。
