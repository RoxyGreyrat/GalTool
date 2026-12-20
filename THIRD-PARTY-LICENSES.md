# GalTool 第三方组件与许可

[MIT 许可](LICENSE)适用于 GalTool 自有代码。下表列出主要直接依赖和构建工具，版权归各自作者所有。表中 MIT 组件的许可条款和免责声明见随附的 [MIT 全文](LICENSE)，各组件的版权声明以本表及上游原文为准。

**便携包包含非商业许可组件。** Ulysses Wu 的 [FreeMote](https://github.com/UlyssesWu/FreeMote)（含 PsbDecompile）采用 [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/)。本包选取上游工具及依赖，未修改其二进制文件。分享时请保留署名和许可说明，遵守非商业性使用、相同方式共享等条件。有关输出文件的说明见[作者的许可说明](https://github.com/UlyssesWu/FreeMote/wiki/License)及便携包内的 `tools/freemote/FreeMote.LICENSE.txt`。

| 组件 | 用途 | 许可与署名 |
| --- | --- | --- |
| [GARbro](https://github.com/morkt/GARbro) 与 [crskycode/GARbro-Mod](https://github.com/crskycode/GARbro) | 资源格式、归档读取及规则库 | [MIT](https://github.com/crskycode/GARbro/blob/master/LICENSE)，Copyright (c) 2014-2020 morkt，修改版由 crskycode 等维护 |
| [xp3-brute 0.3.7](https://crates.io/crates/xp3-brute/0.3.7) | Rust XP3 引擎依赖 | MIT，xp3-brute contributors |
| [Unicorn Engine 2.1.5](https://github.com/unicorn-engine/unicorn) 及 Rust 绑定 | xp3-brute 的间接依赖 | [GPL v2](https://github.com/unicorn-engine/unicorn/blob/master/COPYING)，Unicorn contributors，见包内 `licenses/Unicorn-COPYING` 和 `licenses/Unicorn-AUTHORS.TXT` |
| [AssetsTools.NET 与 AssetsTools.NET.Texture](https://github.com/nesrak1/AssetsTools.NET) | Unity 资源与纹理 | MIT，Copyright (c) 2020 nesrak1 |
| [Fmod5Sharp](https://github.com/SamboyCoding/Fmod5Sharp) | Unity 音频 | MIT，Copyright (c) 2021 Sam Byass |
| [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40) | 桌面嵌入式浏览器 SDK 和加载器 | Microsoft Corporation，Microsoft 软件许可条款，见包内 `licenses/Microsoft.Web.WebView2-LICENSE.txt`。系统 WebView2 Runtime 单独安装 |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | 本地数据库 | MIT，.NET Foundation and Contributors。SQLite 核心为[公有领域](https://www.sqlite.org/copyright.html) |
| [.NET Runtime](https://github.com/dotnet/runtime) | 自包含运行时 | MIT，.NET Foundation and Contributors。另见包内运行时许可及第三方声明 |
| [React 与 React DOM](https://github.com/facebook/react) | 用户界面 | MIT，Copyright (c) Facebook, Inc. and its affiliates |
| [Vite](https://github.com/vitejs/vite) | 前端构建 | MIT，Copyright (c) 2019-present, VoidZero Inc. and Vite contributors |
| [Tailwind CSS](https://github.com/tailwindlabs/tailwindcss) | 样式生成 | MIT，Copyright (c) Tailwind Labs, Inc. |
| [Lucide React](https://github.com/lucide-icons/lucide) | 图标 | ISC，Lucide Contributors 2022。源自 Feather 的部分遵循 MIT，Cole Bemis 2013–2022 |

**Rust 组件的源码分发**　包含 Unicorn 的 `galtool_xp3.dll` 按 GPL v2 分发，不提供任何担保。提供便携包下载时，请在同一位置提供配套的 `GalTool-v0.2.0-win-x64-rust-source.zip`。该包包含引擎源码、构建脚本、锁文件和对应版本的依赖源码。每个 `.crate` 都是可用 tar 解开的源码归档，内含该依赖的元数据及上游提供的许可文件。在 `GalTool.Xp3Engine` 下执行 `cargo build --release --locked` 可用锁定版本构建。

便携包的 `licenses/` 目录收录前端依赖、WebView2 SDK 与 .NET 运行时提供的许可及声明。GARbro 和 FreeMote 所带的编解码库等依赖仍受各自条款约束。游戏资源、元数据服务及其返回的图片和文本不在 GalTool 的 MIT 授权范围内。
