# GalTool v0.2.0

GalTool 是面向 Windows 的 Galgame 管理器和专用启动器。你可以在同一个窗口整理游戏库、补全作品与角色资料、记录游玩时间，也可以直接打开本地资源包，预览素材并合成立绘差分。

## 便携版快速开始

1. 在 [Releases](https://github.com/RoxyGreyrat/GalTool/releases) 下载 `GalTool-v0.2.0-win-x64.zip`，将整个文件夹解压到有写入权限的位置。
2. 双击 **`Start-GalTool.bat`** 或 **`GalTool.Desktop.exe`**。请保留同目录的 DLL、`wwwroot` 和 `tools` 文件夹。
3. 在设置中添加游戏库目录并扫描，核对主程序后即可启动。已有 MoeShelf 记录时，可在设置中选择原来的 `data` 目录导入历史。

首次启动会在程序旁创建 `data/`，用于保存游戏库、设置和浏览器缓存。升级前请先退出程序并备份该目录。分享软件请使用原始 ZIP，避免把自己的游戏路径、历史和令牌一并发出。

### 系统要求

- Windows 10 或 11 x64。便携包已包含 .NET 9 运行时，**无需另装 .NET 9**。
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) 用于显示界面。Windows 11 预装，多数已更新的 Windows 10 也已安装。
- 解包进程需要 [.NET Framework 4.8 或更高版本](https://learn.microsoft.com/dotnet/framework/install/on-windows-and-server)，Windows 10 1903 起和 Windows 11 已内置。

## 功能说明

### 管理与启动

通过文件和目录特征识别 25 种以上引擎，自动挑选主 EXE，减少误选卸载器或配置程序的情况。启动后按进程树统计时长，启动器退出、游戏子进程仍在运行时也能继续计时。

可为游戏配置 Locale Remulator 或 Locale Emulator 转区启动，并联动 Magpie 与翻译工具。上述外部工具需自行安装，在设置中指定路径。

### 多源元数据

- **匹配作品**　从 VNDB v2、Bangumi、YMGal 和 CnGal 查询资料，结合标题、别名和相似度降低错配风险。同名作品可直接输入 `v40520` 或 `https://bgm.tv/subject/108555` 等编号或链接。
- **修订资料**　手动锁定字段，使用封面选择器更换图片。角色头像取自 VNDB，声优信息可由 Bangumi、CnGal 和 YMGal 交叉补全，也可手动覆盖 CV。
- **网络与授权**　默认直连，可配置代理。代理失败时会尝试直连。Bangumi 个人令牌可选。使用 YMGal 前，请将获授权的客户端 ID 与密钥分别设为本机环境变量 `GALTOOL_YMGAL_CLIENT_ID` 和 `GALTOOL_YMGAL_CLIENT_SECRET`，重启 GalTool 后生效。未配置时自动查询会跳过该来源。

### 解包与差分合成

便携版已集成以下组件。实际可读的资源取决于游戏版本、文件完整性及适用规则。

| 类型 | 能力 |
| --- | --- |
| 通用归档 | crskycode 维护的 GARbro-Mod，支持 685+ 种归档格式，可浏览、预览和导出资源 |
| 分层立绘 | FreeMote 解析 `.pimg` 和 `.psb`，可选择图层并合成 |
| KirikiriZ | 内置 Rust XP3 引擎，支持 HxV4 解密和一键哈希文件名还原 |
| Unity | 通过 AssetsTools.NET 和 Fmod5Sharp 读取 `.bundle`、`.assets` 中的纹理和音频 |
| ExHIBIT | 内置 AiFS 读取器，支持多卷 `.grp` |
| 多图差分 | 叠加底图与差分图，根据 Escu:de `.lsf` 或 PNG `oFFs` 偏移自动对齐 |

## 从源码构建

在 Windows x64 上安装 .NET 9 SDK、Node.js 20+（含 npm）、Rust 1.92+ 和 Cargo。使用 Rust MSVC 工具链时还需要 Visual Studio C++ 生成工具、Windows SDK、CMake 和 LLVM（含 libclang）。首次构建需要联网还原依赖。

仓库不含 `vendor/`。请从可信上游取得并解压以下文件，保留目录结构，避免额外嵌套一层版本目录。

| 位置 | 上游与关键文件 |
| --- | --- |
| `vendor/GARbro/` | [GARbro-Mod](https://github.com/crskycode/GARbro/releases) 的完整运行目录，含 `GameRes.dll`、`ArcFormats.dll`、`GameData/Formats.dat`、`x64/`、`x86/` 及语言资源 |
| `vendor/FreeMote/` | [FreeMote](https://github.com/UlyssesWu/FreeMote/releases) 的 `PsbDecompile.exe`、配置、依赖和 `FreeMote.LICENSE.txt` |
| `vendor/Unity/classdata.tpk` | [AssetsTools.NET](https://github.com/nesrak1/AssetsTools.NET) 使用的完整 Unity 类型数据库 |

在仓库根目录打开 PowerShell，执行以下命令。

```powershell
npm.cmd --prefix src/frontend ci
.\pack-release.bat
```

脚本会关闭正在运行的 GalTool，依次构建 Rust DLL、前端和 .NET Framework 4.8 工作进程，并自包含发布桌面程序。打包前会在发布目录启动程序，检查版本、空游戏库及解包引擎，退出并清理测试数据。成品位于 `release/GalTool-v0.2.0-win-x64.zip`。建议使用全新解压的第三方目录打包，避免夹带本地规则或其他文件。

## 许可与使用范围

GalTool 自有源码采用 [MIT 许可](LICENSE)。**FreeMote 采用 CC BY-NC-SA 4.0，含非商业性使用限制**。Rust 引擎依赖 GPL v2 的 Unicorn，发布下载时请在同一位置提供脚本生成的 `GalTool-v0.2.0-win-x64-rust-source.zip`。普通用户只需下载便携包。详见[第三方许可与署名](THIRD-PARTY-LICENSES.md)。

仅处理自己合法拥有且有权使用的本地游戏文件。请遵守当地法律、游戏许可和元数据服务条款。项目不提供盗版资源、破解补丁或游戏下载，请勿传播未经授权的游戏素材。
