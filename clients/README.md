# WinUI 客户端

`clients/winui` 分支保存 Windows UI；`main` 保存跨平台核心。两者共用 `src/` 中的五个项目，客户端不再复制领域模型、持久化、历史、自动保存或备份实现。后续 Avalonia 客户端可直接接入同一套 `Everleaf.Hosting` / `Workspace` API。

```text
Everleaf.Core.sln                  纯核心，Windows / Linux 可构建
Everleaf.WinUI.sln                 Windows 客户端与客户端检查
clients/Everleaf.WinUI/            窗口、Win2D 绘制、输入法和系统交互
clients/Everleaf.WinUI/Client/     窗口事件到 Workspace 的兼容桥
clients/tools/                    品牌生成、Windows 安装包脚本
clients/installer/                Inno Setup 定义
tests/Everleaf.ClientChecks/       命令桥与恢复接入检查
tests/Everleaf.EditorChecks/       输入缓冲、IME 桥和显示偏好检查
tests/Everleaf.NativeLayoutChecks/ Win2D / DirectWrite 实际绘制检查
```

## 构建

需要 Windows、.NET 10 SDK、Visual Studio 2026 的 WinUI C# 构建工具和 Windows SDK 10.0.26100。客户端继续使用 Windows App SDK 2.7、Win2D 1.4；首次还原需访问 NuGet。使用 Visual Studio Developer PowerShell，在仓库根目录运行：

```powershell
MSBuild.exe Everleaf.WinUI.sln -restore -p:Configuration=Debug -p:Platform=x64 -verbosity:minimal
dotnet tests/Everleaf.ClientChecks/bin/Debug/net10.0/Everleaf.ClientChecks.dll
dotnet tests/Everleaf.EditorChecks/bin/Debug/net10.0/Everleaf.EditorChecks.dll
dotnet tests/Everleaf.NativeLayoutChecks/bin/x64/Debug/net10.0-windows10.0.26100.0/Everleaf.NativeLayoutChecks.dll
```

程序位于 `clients/Everleaf.WinUI/bin/x64/Debug/net10.0-windows10.0.26100.0/Everleaf.exe`。可通过环境变量选择独立数据目录：

```powershell
$env:EVERLEAF_DATA_DIRECTORY = Join-Path (Get-Location) 'artifacts/my-winui-test'
& './clients/Everleaf.WinUI/bin/x64/Debug/net10.0-windows10.0.26100.0/Everleaf.exe'
```

未设置变量时，沿用 `%LOCALAPPDATA%/Everleaf`，数据库仍为 schema 2；目录租约由核心持有，可防止新旧客户端同时写入同一目录。外观偏好仍由 UI 按原格式保存。

安装包入口为 `clients/tools/Build-Installer.ps1`，要求 Inno Setup 与 C++ x64 redistributable；输出位于 `clients/artifacts/`。本轮验证了源码构建，未生成或发布新版安装包。`原Windows构建说明.md` 是原仓库文档快照，其中旧目录说明仅供历史参考。

## 验证状态

2026-12-04：Windows x64 Debug 构建通过；客户端桥 16 项、输入缓冲与 IME 桥 25 项、显示偏好 8 项、Win2D 原生排版 41 项检查通过。桥接检查包含撤销重做、预览不入库、失效画布命令拒绝、历史比较、TXT / DOCX、正常恢复和损坏库启动救援。

新客户端已在独立空目录启动，进程响应正常，并创建 `data.db`。本次窗口自动化工具初始化失败（`failed to write kernel assets` / 找不到路径），因此尚未完成窗口交互与中文输入法人工验收；原生和命令检查不能替代该项。验收步骤：新建书卷章、输入并撤销重做、切章返回、保存退出重开、章纲与历史、备份恢复后续写，以及中文候选确认与取消。

详见 [迁移记录](../docs/WinUI客户端迁移.md)。
