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

如果你有权使用对应来源，可从仓库根目录运行独立更新工具。首次构建 1.1.2 建议选择固定版本。它直接请求 16.24（2026-12-25）的指定快照，不依赖当前版本索引。数据由第三方托管，历史版本可能下线。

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

## 可选 · 卡牌图标匹配

默认构建可用标题和说明识别卡牌。额外图标匹配需要自行取得有权使用的方形 PNG 或 WebP 文件，放在版本目录的 `icons` 子目录下，路径与 `augments.json` 的 `icon` 字段一致。上面的更新命令不会下载这些图标。

本机已安装 Pillow 9.1 或更新版本时，运行：

```powershell
python -B tools/prepare_icons.py
```

更换快照时重新生成 `Desktop/Portrait/LocalIcons.cs`，或者将它移出源码树后再构建，避免使用旧版特征。此文件仅供本地使用。

## 编译与更新

1. 在 Windows x64 安装 Python 3.10+、.NET Framework 4.8 及其开发工具、Visual Studio Build Tools 的 MSVC x64、Roslyn、Windows SDK 和 C++/WinRT。
2. 从仓库根目录执行 `.\Desktop\build.cmd`。构建脚本本身不需要联网。
3. 成功后保留整个 `Desktop\out` 目录，运行其中的 `海斗助手.exe`，核对窗口下方的快照版本与日期。
4. 新版数据不适用时，使用保留的旧程序目录。回退不会替你更改本地战绩文件。

源码许可及数据使用边界见 [第三方声明](THIRD_PARTY_NOTICES.md)。
