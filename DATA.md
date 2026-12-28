# 数据准备与更新

日常使用只需双击「一键安装.cmd」。安装后在助手右下角点 **ARAMKit 版本号 → 更新数据**。下次启动载入通过校验的双分段数据。没有可用的上个版本时，面板只显示更新按钮。有上个版本时点对应的版本号即可切回。默认每 24 小时检查一次，可在设置中关闭。

## 数据从哪里来

- 统计、分段、中文海克斯和物品目录来自 [ARAMKit](https://aramkit.cn/zh-CN)。[公开索引](https://data.aramkit.cn/data/versions.json) 提供版本、数据日期和分段场次。具体高分段门槛未核实。引用数据请注明来源，并遵守[使用条款](https://aramkit.cn/zh-CN/terms)。
- 选人胜率、分轮海克斯、双卡与出装取同一版本、同一分段。基础出装按 filtered 路线整理。卡片与装备的搭配建议按机制和真实路线推导，缺少相应联合统计时不显示联合胜率。
- 英雄胜率旁的字母评级和 `#名次` 来自当前分段的 ARAMKit 英雄榜，直接使用 `champion.tier` 和 `champion.rank`。名次可能与按胜率排序的结果不同。切换分段时，三项数据一起切换。
- 英雄、装备和技能的静态资料与图集来自 [Riot Data Dragon](https://developer.riotgames.com/docs/lol#data-dragon)。本仓库只提供生成工具，数据与图片不随源码发布。详见[第三方声明](THIRD_PARTY_NOTICES.md)。

## 首次构建

在完整解压的源码根目录执行下列命令。准备首装数据需要网络、Python 3.10+ 和相应的使用权限，首次可能需要几分钟。已有完整的双分段缓存可直接运行最后一条命令。

```powershell
python -I -B tools/refresh.py --baseline
if ($LASTEXITCODE -ne 0) { throw '数据准备失败' }
.\Desktop\build.cmd
```

最初的基线为 ARAMKit 16.24 与 Riot 16.24.1。安装缓存为 `cache/database/` 和 `cache/updater/`，与旧版单分段缓存不通用。请复用完整缓存，勿高频刷新。新版本变化超出当前程序支持的英雄、海克斯或装备范围时，先保留现有版本，等待适配。

首次下载中断后，重新运行首装命令会复用已下载的文件。需要排查时，`python -I -B tools/refresh.py --check` 只查上游版本，`python -I -B tools/refresh.py --download` 准备可兼容的新版构建缓存，随后需重新构建。日常更新可直接用助手里的按钮。

首次生成数据库和更新到新数据版本时，工具会把两档英雄榜写入 `meta.json` 的 `heroRanks` 字段。复用未含该字段的旧库时，助手仍显示胜率，省略评级和名次。同版本检查不会重写旧库。

运行时的本地更新保存在 `%LOCALAPPDATA%\HexDesk\ARAMKit`。更新器用本机 Python 请求公开索引和必要数据，校验两档文件并试读后才切换。没有 Python 时可继续使用本地库。自动更新只处理数据，程序和识别模板需单独升级。

## 技能图标

首次使用「一键安装.cmd」准备固定版时，会尝试用 [Riot Data Dragon 的技能数据](https://developer.riotgames.com/docs/lol#data-dragon)生成本机识别模板。这个步骤只需要 Python 标准库。已有统计快照时安装脚本保持离线，如需补齐技能模板，在项目根目录执行以下命令。

```powershell
python -I -B tools/prepare_skills.py --fetch
.\Desktop\build.cmd
```

生成工具只使用固定版 16.24.1 英雄元数据和技能图集，核验输入与输出后生成 `cache/skills.bin`。构建时复制到 `Desktop/out/assets/skills.bin`。模板覆盖 173 位英雄的 692 个标准技能槽，不能覆盖所有变身、换武器或临时替换的技能。更新对局统计不会自动改变技能模板版本。技能模板不可用时仍可使用头像和手动选择。

## 可选 · 海克斯图标识别

如需卡片和底部海克斯图标比对，在安装了 Pillow 9.1 或更新版本的 Python 环境中执行下列命令。请先准备好首装缓存。下载工具只读取 ARAMKit 的公开图标。已有对应图标时可省去 `--fetch`，脚本从 `cache/icons/` 读取以原始文件名保存的图标。

```powershell
python -B tools/prepare_icons.py --fetch
if ($LASTEXITCODE -ne 0) { throw '图标未就绪' }
.\Desktop\build.cmd
```

生成的 `Desktop/Portrait/LocalIcons.cs` 仅供本机使用。相同图案可能对应多张海克斯，遇到无法区分的卡片可按轮补记。未生成图标模板也能使用文字识别。
