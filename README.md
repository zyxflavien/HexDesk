# 海斗助手 · HexDesk

玩海克斯大乱斗时，帮你认英雄、比较候选卡、看组合和出装。适用 Windows 10 / 11 64 位。

**[下载海斗助手 ZIP](https://github.com/zyxflavien/HexDesk/archive/refs/heads/main.zip)**　·　已经有 `海斗助手.exe`？直接跳到[进游戏怎么用](#进游戏怎么用)。

## 第一次安装

1. **解压。** 右键下载好的 ZIP，点「全部解压」，打开解压后的 `HexDesk-main` 文件夹。
2. **双击「一键安装.cmd」。** 第一次会联网准备数据并在电脑上生成程序。等它提示成功再关窗口。如果提示缺少工具，展开下面的说明。
3. **打开助手。** 依次打开 `Desktop` → `out`，双击 **海斗助手.exe**。以后直接打开它就行，别把它单独移出文件夹。

<details>
<summary><strong>提示缺少 Python 或 Visual Studio 怎么办？</strong></summary>

只装提示缺少的工具，装好后重新双击「一键安装.cmd」。

- **Python**　打开 [Python 官网](https://www.python.org/downloads/windows/)，在 Python 3.14 下点「Windows installer (64-bit)」。安装时勾选「Add python.exe to PATH」。
- **Visual Studio**　打开 [微软官网](https://visualstudio.microsoft.com/visual-cpp-build-tools/)，点「Download Build Tools」。安装时勾选「使用 C++ 的桌面开发」，保留推荐组件。

有本地 AI 助手也可以把解压后的文件夹交给它，告诉它「请读 AGENTS.md，帮我装好海斗助手并检查能否启动」。

</details>

## 进游戏怎么用

1. **进到对局地图后**，切到助手，点「捕获设置」→「刷新列表」，选正在打的那局游戏窗口。
2. 点 **「绑定并开启自动」**，切回游戏。出现选卡时就能看推荐。每局绑定一次，换轮、刷新卡牌都不用再点。
3. 想按已选卡看出装，点 **「按轮补记」** 确认自己拿了哪张，再看「出装与组合」。助手能认出候选卡，最终选了哪张仍需你确认。

**没看到推荐？** 确认选的是对局窗口，别选大厅。切回游戏后再看，切到其他窗口会暂停识别。下一局开始前点「清空本局」。

助手只识别你绑定的前台窗口，不注入、不读取游戏内存、不上传画面。统计数据在安装时准备，对局时离线使用。请先确认游戏规则允许使用。

[本地 AI 助手说明](AGENTS.md) · [数据说明](DATA.md) · [第三方声明](THIRD_PARTY_NOTICES.md) · [MIT 许可](LICENSE)
