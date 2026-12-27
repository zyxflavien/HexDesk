# 构建前准备数据

桌面程序从本地资源包读取统计。数据准备是独立的构建步骤，程序启动、切换窗口和进入游戏都不会触发网络更新。

## 方式一 · 使用已有快照

在仓库根目录创建 `cache`，只放入来源可信、你有权使用的同一版数据。下表中的 `<version>` 是索引指定的版本目录名。所有 JSON 使用 UTF-8。

| 相对路径 | 内容 |
| --- | --- |
| `cache/snapshot.json` | `version` 为 64 位小写十六进制目录名，`patch` 为游戏版本，`date` 为 YYYY-MM-DD |
| `cache/<version>/heroes.json` | 英雄目录，包含数字 ID、名称、称号及汇总指标 |
| `cache/<version>/augments.json` | 强化符文目录，包含 ID、名称、稀有度及描述 |
| `cache/<version>/items.json` | 装备目录，ID 与同版本装备数据对应 |
| `cache/<version>/<heroId>.json` | 每位英雄的分轮统计、双卡、出装、装备关联和流派 |
| `cache/<version>/champion-riot.json`、`item-riot.json` | 同版本中文 Data Dragon 元数据 |
| `cache/<version>/champion*.png`、`item*.png` | 与元数据中 sprite 名称和坐标一致的图集 |

英雄详情中的 `all` 和 `stages` 分别描述汇总及四个常规轮次。`pairs` 对应成对的强化符文，`itemLinks` 对应强化符文和单件装备，`builds.archetypes` 保存核心路线，`combos` 描述流派。概率字段为 0 到 1，样本数字段为正整数。具体字段与交叉引用检查见 [数据编译器](Desktop/Data/prepare.py)、[装备编译器](Desktop/Arsenal/prepare.py) 和 [装备目录生成器](tools/prepare_gear.py)。

## 方式二 · 手动检查和下载

如果你有权使用对应来源，可从仓库根目录运行独立更新工具。首次构建建议选择固定版本。它直接请求 16.24（2026-12-25）的指定快照，不依赖当前版本索引。数据由第三方托管，历史版本可能下线。

```powershell
python -I -B tools/refresh.py --baseline
```

如需了解当前版本，下面的命令只查询远端索引，不下载整套数据。

```powershell
python -I -B tools/refresh.py --check
```

要切换到上游当前版，单独运行以下命令。若出装样本与占比不一致，工具会拒绝切换。首次构建遇到这种情况时，可改用上面的固定版或本机已有的合规快照。

```powershell
python -I -B tools/refresh.py --download
```

该工具向 `lolveyra.cn` 请求公开统计索引及版本化 JSON，向 `ddragon.leagueoflegends.com` 请求相应的中文元数据及图集。请求会向数据提供方暴露正常连接所需的网络信息。无需登录游戏账号。不要把本机画面、凭据或战绩传给数据源。

只比较日期可能遗漏同日修订，核对时也要看版本目录标识。下载后需要重新构建才会影响客户端。遇到来源不可用、格式变动或校验失败时，不要混合不同版本的文件。保留上一份能工作的程序目录和数据。

## 技能图标

首次使用「一键安装.cmd」准备固定版时，会尝试用 [Riot Data Dragon 的技能数据](https://developer.riotgames.com/docs/lol#data-dragon)生成本机识别模板。这个步骤只需要 Python 标准库。已有统计快照时安装脚本保持离线，如需补齐技能模板，在项目根目录执行以下命令。

```powershell
python -I -B tools/prepare_skills.py --fetch
.\Desktop\build.cmd
```

生成工具只使用固定版 16.24.1 英雄元数据和技能图集，核验输入与输出后生成 `cache/skills.bin`。构建时复制到 `Desktop/out/assets/skills.bin`。模板覆盖 173 位英雄的 692 个标准技能槽，不能覆盖所有变身、换武器或临时替换的技能。更新对局统计不会自动改变技能模板版本。技能模板不可用时仍可使用头像和手动选择。

## 可选 · 海克斯图标识别

默认安装能按标题和说明识别候选卡，也能识别底部装备。要增加卡面图标比对和底部已选海克斯识别，请先准备一整套同版、你有权使用的方形 PNG 或 WebP 图标。以 `cache/<version>/` 为起点，按 `augments.json` 中每个 `icon` 的路径放置文件，例如 `icons/文件名.webp`。更新工具不会下载这些图标。

安装 Pillow 9.1 或更新版本后，在仓库根目录运行以下命令，再按下节重新编译。

```powershell
python -B tools/prepare_icons.py
```

生成的 `Desktop/Portrait/LocalIcons.cs` 仅供本机使用。更换快照时重新生成，或将它移出源码树后再构建。相同或极相似的图标会保留为一组。只有图像证据足够强且本局候选能唯一对应时，才会使用组内的具体海克斯。无法区分时请手动补记。

## 编译与更新

1. 在 Windows x64 安装 Python 3.10+、.NET Framework 4.8 及其开发工具、Visual Studio Build Tools 的 MSVC x64、Roslyn、Windows SDK 和 C++/WinRT。
2. 从仓库根目录执行 `.\Desktop\build.cmd`。构建脚本本身不需要联网。
3. 成功后保留整个 `Desktop\out` 目录，运行其中的 `海斗助手.exe`，核对窗口下方的快照版本与日期。
4. 新版数据不适用时，使用保留的旧程序目录。回退不会替你更改本地战绩文件。

源码许可及数据使用边界见 [第三方声明](THIRD_PARTY_NOTICES.md)。
