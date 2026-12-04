# 青笺 · Everleaf

青笺（Everleaf）是一款用 WinUI 3 构建的 Windows 本地写作应用，面向小说和其他长篇作品。首个可用版本已覆盖从创建作品、分章写作到导出和备份的流程，可以开始试写。

中文名取常青之「青」、纸笺之「笺」，寓意文字持续生长。标志将叶片、纸页与笔锋合为一个轮廓，以墨绿 `#285649` 和纸白 `#FAF7F0` 配色。界面使用 24 px 圆角底标志，推荐最小尺寸 20 px。矢量资源位于 `src/Everleaf/Assets/Brand/`：`everleaf-icon.svg` 为完整图标，`everleaf-mark.svg` 为透明底单色标志。

## 当前功能

- **书架与卷章**。按系列整理作品，从书架继续写作。在卷章目录调整章节，在章纲记录摘要和情节点。
- **稿纸编辑**。支持中文输入法、自动保存、撤销与重做、沉浸写作。选中文字可设置加粗、斜体、下划线和着重号，也可添加批注。段落支持小标题、信件、诗歌、作者备注和场景分隔。
- **检索和版本**。查找本章或全书的正文与摘要，保存命名版本，打开只读旧稿并对比。作品或段落可以从各自的回收站取回。
- **导出和备份**。支持当前章或整书 TXT、三种排版预设的整书 DOCX，以及包含开放数据和附件的 ZIP。备份菜单支持立即备份和恢复，可在设置中指定镜像目录。
- **外观和写作偏好**。整页设置提供墨夜、纸白、黑夜、白昼与跟随系统五种主题，可以调整正文字号和章内字数口径。书架在窄窗下可通过下拉菜单选择系列。

启动后，从书架新建作品，再到卷章目录新建一章。常用快捷键有 `Ctrl+S` 立即保存、`Ctrl+F` 查找、`Ctrl+Shift+F` 切换沉浸模式。稿纸支持显示已有注音，目前还没有新增或修改注音的入口。

## 安装当前版本

当前版本为 **0.1.0**，安装包为 `artifacts/installer/Everleaf-0.1.0-win-x64-Setup.exe`，面向 Windows 11 x64。双击后按向导安装，默认安装到 `%LOCALAPPDATA%\Programs\Everleaf`，无需管理员权限；开始菜单中可找到「青笺」，也可选择创建桌面快捷方式。可在 Windows「设置 → 应用 → 已安装的应用」中卸载。

安装包携带 .NET、Windows App SDK 和 VC++ 原生运行库，目标电脑无需安装 Visual Studio 或另行下载这些运行库。安装、升级和卸载均保留 `%LOCALAPPDATA%\Everleaf` 中的稿件与备份。使用同一安装包重新安装或安装后续版本即可覆盖更新；安装、更新或卸载前请关闭青笺，避免运行中的程序占用文件。

当前产物未进行代码签名，安装时发布者显示为未知；正式对外发行时应为应用与安装程序配置代码签名。

## 从源码编译与运行

以下命令均在 **Everleaf 仓库根目录**执行，也就是包含 `Everleaf.sln` 的目录；父目录中早期的 `WinUIApp.sln` 不是当前应用。

### 构建环境

本次构建环境为 Windows 11 x64、Visual Studio 2026 Community、.NET SDK 10.0.403 和 Windows SDK 10.0.26100。项目目标框架仍为 `.NET 8 / net8.0-windows10.0.26100.0`。

在 Visual Studio Installer 中安装 WinUI 应用开发的 C# 组件、Windows SDK 10.0.26100，以及「使用 C++ 的桌面开发」中的 MSVC x64/x86 工具（安装包需要其中可再分发的 VC++ CRT DLL）。首次还原需要联网访问 NuGet。

使用 Visual Studio 自带的 **MSBuild.exe** 构建 WinUI 项目，避免直接用 `dotnet build` 或 `dotnet publish` 遇到 WinUI XAML 编译任务不兼容的问题。可以打开 Visual Studio Developer PowerShell，或在普通 PowerShell 中自动定位 MSBuild：

```powershell
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
```

### 调试编译与运行

```powershell
& $msbuild .\Everleaf.sln -restore -p:Configuration=Debug -p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw '构建失败' }
& .\src\Everleaf\bin\x64\Debug\net8.0-windows10.0.26100.0\Everleaf.exe
```

也可以在 Visual Studio 中打开 `Everleaf.sln`，选择 `Debug | x64`，将 Everleaf 设为启动项目后按 F5。开发构建使用框架依赖模式，运行时需要 x64 .NET 8 和 Windows App SDK 2.7 运行时；后面的自包含发布会将运行库一起输出。开发构建还支持 `Platform=x86`，当前安装包脚本仅提供 x64。

### 发布可直接运行的目录

自包含发布配置位于 `src/Everleaf/Properties/PublishProfiles/win-x64.pubxml`。该配置同时启用 .NET 和 Windows App SDK 自包含，关闭单文件和裁剪。项目还显式将编译后的 XBF 和应用自身的 PRI 索引纳入发布目录，补齐非 MSIX 发布默认遗漏的界面资源。

```powershell
$publishDir = Join-Path $PWD 'artifacts\publish\manual-win-x64'
& $msbuild .\src\Everleaf\Everleaf.csproj -restore -t:Publish `
    -p:Configuration=Release -p:Platform=x64 -p:PublishProfile=win-x64 `
    -p:RuntimeIdentifier=win-x64 -p:SelfContained=true -p:WindowsAppSDKSelfContained=true `
    "-p:PublishDir=$publishDir/"
if ($LASTEXITCODE -ne 0) { throw '发布失败' }
```

该命令生成自包含应用目录。分发时还需带上 VC++ CRT：下一节的一键打包脚本会自动从 Visual Studio 的 `VC/Redist/MSVC/<版本>/x64/Microsoft.VC*.CRT` 复制 DLL。不要只复制 `Everleaf.exe`，必须分发整个发布目录。

### 一键生成 EXE 安装包

安装 [Inno Setup 7](https://jrsoftware.org/inno-setup/downloads)（包含简体中文语言文件），然后运行：

```powershell
& .\tools\Build-Installer.ps1
```

脚本会自动定位 Visual Studio 与 Inno Setup、从 SVG 生成 Windows 图标、发布 Release x64、自带 VC++ CRT，并用 `installer/Everleaf.iss` 编译安装程序。每次使用新的发布子目录，避免上次构建的残留文件混入安装包。成功后会输出安装包路径、发布目录和 SHA-256。

工具安装在自定义目录时，可显式传入路径：

```powershell
& .\tools\Build-Installer.ps1 `
    -MSBuildPath 'D:\VS2026\comunity\MSBuild\Current\Bin\MSBuild.exe' `
    -InnoCompilerPath 'C:\Program Files\Inno Setup 7\ISCC.exe'
```

输出文件：

- `artifacts/installer/Everleaf-<版本>-win-x64-Setup.exe`：可分发的安装包。
- `artifacts/installer/Everleaf-<版本>-win-x64-Setup.exe.sha256`：校验值。
- `artifacts/publish/<版本>-<构建时间>-<随机标识>/`：完整的应用文件，可用于排查打包问题。

版本号统一读取 `src/Everleaf/Everleaf.csproj` 的 `<Version>`，下次发版先修改这里再打包。`artifacts/` 不提交到 Git。发布方式遵循 [Windows App SDK 自包含部署说明](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)。

## 本地数据

稿件数据库默认位于 `%LOCALAPPDATA%\Everleaf\data.db`，本机自动备份位于同一数据目录的 `backups\` 子目录。需要试写或调试时，可在启动应用的 PowerShell 中指定独立数据目录：

```powershell
$env:EVERLEAF_DATA_DIRECTORY = Join-Path $PWD 'artifacts\interactive'
& .\src\Everleaf\bin\x64\Debug\net8.0-windows10.0.26100.0\Everleaf.exe
```

## 开发与验证

`src/Everleaf` 是 WinUI 应用，`src/Everleaf.Core` 包含领域模型、存储和应用服务。实现过程和历次验证结果见 [开发记录](docs/开发记录/)。

在仓库根目录运行以下检查程序。Win2D 原生排版检查需在 Windows x64 上运行：

```powershell
dotnet run --project tests/Everleaf.EditorChecks/Everleaf.EditorChecks.csproj
dotnet run --project tests/Everleaf.NativeLayoutChecks/Everleaf.NativeLayoutChecks.csproj
dotnet run --project tests/Everleaf.CoreChecks/Everleaf.CoreChecks.csproj
dotnet run --project tests/Everleaf.StorageChecks/Everleaf.StorageChecks.csproj
```
