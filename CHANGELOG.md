# 更新记录 / Changelog

## 0.0.1 · 2026-12-09

首个公开版。First public release.

**适配的游戏客户端 / Supported game client**：2026-12-03 的 PC 版客户端（`BrownDust II_Data\Managed\Assembly-CSharp.dll` SHA-256 `1F4C8DDE23CDB1F2492A47C16BF81D58E65DC8D485AA8123E579545D659BE361`）。其它客户端版本上插件会自动停用自身功能。The plugin disables itself on any other client build.

**组件版本 / Components**：终端 `格鲁菲终端.exe` 0.0.1 · 游戏内助手插件 `AccountSnapshot.dll` 0.0.1（快照格式 schema 3，generator 1.3.5）· 需要 BepInEx 5.4.22 x64。

### 包含 / Includes

- 桌面终端：总览、日常、配队、养成、末日之书、装备分析、服装预设、珍藏集、抽卡记录、MOD 设置、设置；三套界面主题。
- 游戏内助手：F10 面板、F7 一键日常、F11 自动钓鱼、账号快照、执行终端同步来的配装 / 养成 / 末日之书计划、分解拦截、版本守卫。

### 公开前的整理 / Changes for the public release

- 新增 `install-plugin.cmd` / `tools/install-plugin.ps1`：自动找游戏目录（运行中的游戏、官方启动器注册表、默认安装位置）、检查或安装 BepInEx 5.4.22、打开必需的 `HideManagerGameObject`、复制插件（旧版先备份）、把快照目录指向终端；`-Check` 只检查不改动。Windows PowerShell 5.1 和 PowerShell 7 都能运行。
- 终端加载 WebView2 DLL 前先解除「来自互联网」标记，修复从网上下载的发布包解压后终端打不开（`0x80131515`）的问题。
- 终端在插件还没运行过时，也能从官方启动器注册表找到游戏目录（MOD 设置页可直接用）。
- 插件「游戏连接走本机代理」和「强制关闭垂直同步」两项默认改为关闭（已有配置文件里的值不变）。
- 换了新的程序图标（原创插画，不在 MIT 许可范围内，见 THIRD_PARTY_NOTICES）；文案中的游戏名统一写作 BD2；开发脚本去掉写死的本机路径。
- 新增中英文 README、给 AI agent 的安装手册 `AGENT_INSTALL.md`、`LICENSE`（MIT）、`THIRD_PARTY_NOTICES.md`、`DISCLAIMER.md`。

内部开发阶段（未公开）的版本号到终端 0.6.2、助手 0.6.12 为止，公开版从 0.0.1 重新计数。
Internal pre-release builds went up to terminal 0.6.2 / assistant 0.6.12; public versioning restarts at 0.0.1.
