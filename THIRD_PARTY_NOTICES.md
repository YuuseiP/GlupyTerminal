# 第三方声明 / Third-Party Notices

适用版本 / Applies to GlupyTerminal 0.4.0

本项目自己的源代码按 [MIT 许可证](LICENSE) 发布。下面列出的第三方组件、数据和内容**不属于**本项目作者，也**不受** MIT 许可覆盖，各自遵循其权利人的条款。

The project's own source code is released under the [MIT License](LICENSE). The third-party components, data and content listed below are **not** owned by the project author and are **not** covered by the MIT License; each remains under its owner's terms.

## 1. 随仓库 / 发布包提供的组件 · Bundled components

| 组件 Component | 位置 Location | 许可 License |
|---|---|---|
| Microsoft Edge WebView2 SDK 1.0.3856.49（`Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll`、`WebView2Loader.dll`） | `tools/app/runtime/` | Microsoft 的 BSD 式许可，全文见 [`tools/app/runtime/LICENSE-WebView2.txt`](tools/app/runtime/LICENSE-WebView2.txt)。Copyright (C) Microsoft Corporation. |
| [Node.js](https://nodejs.org/)（官方 LTS win-x64 原版 `node.exe`，未修改，版本见 `runtime/node/node.exe --version`） | 发布包的 `runtime/node/`（不在 git 仓库里，由 `tools/package-release.ps1` 从 nodejs.org 下载并核对 SHA-256） | MIT 及其内含组件各自的许可，全文见同目录 [`LICENSE`](https://github.com/nodejs/node/blob/main/LICENSE)。Copyright Node.js contributors. |
| [BepInEx 5](https://github.com/BepInEx/BepInEx) 5.4.22 x64 官方原版 zip `BepInEx_x64_5.4.22.0.zip`（未修改；终端启动时发现游戏里没装 BepInEx，就把它解压到游戏目录） | 发布包的 `runtime/bepinex/`（不在 git 仓库里，由 `tools/package-release.ps1` 从 BepInEx 官方 GitHub Release 下载并核对 SHA-256 `4C149960…EDA3F`） | MIT，全文见同目录 `LICENSE.BepInEx.txt`（[源](https://github.com/BepInEx/BepInEx/blob/v5.4.22/LICENSE)）。Copyright (c) 2018 Bepis. |
| zip 内的 [Unity Doorstop](https://github.com/NeighTools/UnityDoorstop) 3.4（`winhttp.dll`、`doorstop_config.ini`） | 同上 / same zip | CC0 1.0（公有领域），全文见同目录 `LICENSE.UnityDoorstop.txt`（[源](https://github.com/NeighTools/UnityDoorstop/blob/v3.4.0.0/LICENSE)） |
| zip 内的 [HarmonyX](https://github.com/BepInEx/HarmonyX)（`0Harmony.dll`、`0Harmony20.dll`、`HarmonyXInterop.dll`）、[MonoMod](https://github.com/MonoMod/MonoMod)（`MonoMod.*.dll`）、[Mono.Cecil](https://github.com/jbevain/cecil)（`Mono.Cecil*.dll`） | 同上 / same zip | 均为 MIT / all MIT |
| [.NET 运行时](https://github.com/dotnet/runtime)（官方运行时，未修改；编进了自包含的 `soul-decide.exe`，玩家不用另装 .NET） / .NET runtime, unmodified, embedded in the self-contained `soul-decide.exe` | 发布包的 `runtime/soul/soul-decide.exe`（不在 git 仓库里，由 `tools/package-release.ps1` 从 `tools/soul/` 的源码编译；程序本身的代码属于本项目） | MIT，全文见同目录 `LICENSE.dotnet.txt`，运行时内含组件的声明见 `THIRD-PARTY-NOTICES.dotnet.txt`。Copyright (c) .NET Foundation and Contributors. |
| Montserrat 字体（本项目改名为 “EF Latin” 使用：`EFLatin-Book.woff2`、`EFLatin-Medium.woff2`） | `ui/fonts/` | SIL Open Font License 1.1，全文见 [`ui/fonts/EFLatin_OFL.txt`](ui/fonts/EFLatin_OFL.txt)。Copyright 2024 The Montserrat.Git Project Authors (https://github.com/JulietaUla/Montserrat.git). |

## 2. 需要用户自行安装的组件（不随本项目分发）· Required, not redistributed

| 组件 Component | 用途 Purpose | 许可 License |
|---|---|---|
| [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) | 终端窗口的网页引擎 / web engine of the terminal window | Microsoft 软件许可条款 |

BepInEx 是游戏 MOD 加载器，游戏内助手插件运行在它之上。0.1.1 起发布包原样附带官方 zip（见第 1 节），终端只把它解压到用户自己的游戏目录，不修改其中任何文件；从源码运行时 `tools/install-plugin.ps1 -InstallBepInEx` 从 BepInEx 官方 GitHub Release 下载同一份 zip。
BepInEx is the mod loader the in-game plugin runs on. Since 0.1.1 the release package ships the official zip unchanged (see section 1); the terminal only extracts it into the user's own game folder and does not modify any of its files. When running from source, `tools/install-plugin.ps1 -InstallBepInEx` downloads the same zip from BepInEx's official GitHub Release.

编译插件时引用的游戏程序集（`Assembly-CSharp.dll`、Unity 引擎程序集等）只在用户本机的游戏目录里使用，本项目不包含、不分发它们。
Game assemblies referenced at build time (`Assembly-CSharp.dll`, Unity assemblies, etc.) are only used from the user's local game installation and are neither included nor distributed.

## 3. 社区数据 · Community data

| 内容 Content | 来源 Source | 说明 Notes |
|---|---|---|
| `data/part1.js`、`data/part2.js`、`data/part3.js`（服装梯度、抽取标签、投入建议、SP / CD 等） | [GameKee BD2 wiki](https://www.gamekee.com/zsca2/)（`bd2roles/data.json`、`evaluation/*/eq.json`） | 整理自社区 wiki，版权归 GameKee 及各词条作者 / compiled from the community wiki; rights belong to GameKee and the entry authors |
| `data/panels.js`（毕业 / 顶配面板） | GameKee BD2 wiki「面板模拟器 / 毕业面板」，由 `tools/panel-crawl.mjs` 生成 | 同上 / same as above |
| `data/recipes.js`（食谱获取方式） | GameKee BD2 wiki「角色/物品图鉴 / 食谱」，由 `tools/recipe-crawl.mjs` 生成 | 同上 / same as above |
| `bd2-wikicalc.js` | GameKee「面板模拟器 / 副词条配比器」的计算规则 | 本项目按该页面的计算规则独立实现的计算逻辑，不含该站点的数据 / an independent implementation of the calculation rules used by that page; contains no data from the site |

终端运行时还会从下列站点读取公开内容，缓存在本机的 `captures/` 和 `assets/gear/` 里，这些缓存**不在本仓库中**：
At runtime the terminal also reads public content from the sites below and caches it locally in `captures/` and `assets/gear/`; these caches are **not** part of this repository:

- [GameKee BD2 wiki](https://www.gamekee.com/zsca2/)：攻略文章、选轴、毕业面板 / guides, team setups, panels
- [BD2 DB](https://browndust2-db.souseha.com/)：角色、服装、装备立绘 / character, costume and equipment art

如果你是上述内容的权利人，认为本项目的使用方式不妥，请通过 [Issues](https://github.com/YuuseiP/GlupyTerminal/issues) 联系，会尽快删除或调整。
If you own any of the content above and object to how it is used here, please open an [issue](https://github.com/YuuseiP/GlupyTerminal/issues); it will be removed or changed promptly.

## 4. 游戏内容与商标 · Game content and trademarks

BD2 / Brown Dust 2、游戏内的角色名、服装名、道具名、图片与文本归 NEOWIZ、GAMFS N 及其他相关权利人所有。本项目是非官方的玩家作品，与上述公司没有关联，也未获其认可或授权。
BD2 / Brown Dust 2 and all in-game names, images and text are the property of NEOWIZ, GAMFS N and other respective rights holders. This is an unofficial fan-made project, not affiliated with, endorsed or authorized by them.

程序图标（`tools/app/app.ico` 和由它导出的 `ui/logo.png`，也编译进 `格鲁菲终端.exe`）使用的插画是本项目的原创作品，版权归作者所有，不在 MIT 许可范围内；除用于识别本项目外，未经许可不得另作他用。
The illustration used as the program icon (`tools/app/app.ico` and `ui/logo.png` exported from it, also embedded in `格鲁菲终端.exe`) is original artwork made for this project. Its copyright belongs to its author and it is not covered by the MIT License; it may not be used for anything other than identifying this project without permission.

界面中的「终末地」两套主题只借鉴了《明日方舟：终末地》的界面配色与形状风格，由本项目自行用 CSS 实现，不包含该游戏的任何素材；“Arknights: Endfield” 归 Hypergryph / GRYPHLINE 所有。
The two "Endfield" UI themes only borrow the color and shape style of Arknights: Endfield's interface and are implemented in this project's own CSS, without any assets from that game. Arknights: Endfield belongs to Hypergryph / GRYPHLINE.
