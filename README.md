# Everleaf-Core

[下载 Everleaf 青笺 v0.4.0 正式版](https://github.com/L1quorHVH/Everleaf-Core/releases/tag/v0.4.0) · [使用演练与样稿](docs/0.3.0集中手测.md) · [桌面项目迭代计划 · Windows 优先](docs/项目迭代计划.md) · [备份与历史恢复](clients/Everleaf.Avalonia/README.md#备份与历史恢复) · [文稿导入与设置](clients/Everleaf.Avalonia/README.md#导入与设置)

本分支提供 [Everleaf · 青笺 Avalonia 桌面客户端](clients/Everleaf.Avalonia/README.md)。用 `Everleaf.Avalonia.sln` 打开客户端，或在仓库根目录执行 `dotnet run --project clients/Everleaf.Avalonia -- --demo` 试写示例作品。

[创作空间与写作统计](clients/Everleaf.Avalonia/README.md#创作空间与写作统计)支持整理人物、设定和跨章伏笔，点击引用可定位原文。每日净增可切换热力图和柱状图，默认隐藏净减标记。

Everleaf-Core 是青笺的无界面写作核心，负责作品与卷章、结构化正文、编辑规则、持久化、历史、搜索、备份及导出。首个目标客户端是 Avalonia，后续允许 WinUI、Electron 和其他技术栈接入。

当前已完成**独立基线与第一版工作区会话 API**，采用 .NET 10。客户端可通过统一入口创建作品和章节、提交编辑、撤销重做、保存正文与章纲、切章、准备整书导出和安全关闭。状态以不可变快照及异步状态流提供，不依赖 UI 线程。

统一入口现已补齐系列与卷章编辑、搜索、统计、历史版本、回收站、开放归档、自动备份和整库恢复。默认运行时持有目录级租约，损坏库可通过 `EverleafRuntime.RecoverAsync` 显式恢复。以原 WinUI 0.1 的实际功能为范围，核心已具备客户端适配条件，详见 [功能核对与接入验收](docs/核心功能核对.md)。

领域层、应用层、SQLite 存储和 DOCX 导出已拆为独立项目。导出器通过统一接口显式注册，支持导出前校验与内容损失报告。现有 schema 2 和正文格式保持不变；公开 API 处于实验阶段。跨语言 Host 和完整迁移链属于后续阶段。

## 阅读顺序

1. [核心架构规划](docs/核心架构规划.md)：边界、依赖方向、客户端接入、会话和扩展设计。
2. [现状与抽离清单](docs/现状与抽离清单.md)：已有实现、仍在 WinUI 中的业务流程及跨平台风险。
3. [接口与数据兼容约定](docs/接口与数据兼容约定.md)：接口演进、编辑坐标、修订号、能力协商和未知数据处理。
4. [实施路线与验收](docs/实施路线与验收.md)：每阶段交付、验证和后续客户端接入。
5. [会话 API 使用说明](docs/会话API使用说明.md)：当前可调用接口、线程、取消和失败处理。
6. [工作区会话实现记录](docs/工作区会话实现记录.md)：本轮实现、验证和剩余边界。
7. [基线验证记录](docs/基线验证记录.md)：最初提取基线的验证结果。
8. [适配器拆分与 Linux 验证](docs/适配器拆分与Linux验证.md)：最新模块边界、Linux 修复及两平台验证。
9. [导出扩展接入](docs/导出扩展接入.md)：注册内置或自定义导出器、处理选项和损失报告。

这些文档描述新核心的设计方向；`docs/legacy-winui/` 保留原项目文档和界面参考，仅作来源与历史依据。其中 WinUI、Win2D、Windows 路径和自绘编辑器等平台决策不约束新核心。目标设计与现有代码之间的差异以抽离清单为准，不将规划能力当作已实现能力。

## 当前目录

```text
Everleaf.Core.sln
src/Everleaf.Core/             领域、正文、编辑规则与不可变模型
src/Everleaf.Application/      工作区、会话、持久化端口、导出契约与 TXT
src/Everleaf.Storage.Sqlite/   SQLite、历史、备份及默认存储适配器
src/Everleaf.Export.Docx/      可选 DOCX 导出器与样式预设
src/Everleaf.Hosting/          默认 SQLite 运行时组合入口，不引入 DOCX
examples/Everleaf.Headless/    无界面接入示例
tests/Everleaf.CoreChecks/     领域、正文和编辑行为检查
tests/Everleaf.StorageChecks/  事务、历史、导出、自动保存和备份检查
tests/Everleaf.ApplicationChecks/ 会话生命周期、交错保存及失败路径
tests/Everleaf.ExportChecks/   导出扩展、损失报告及快照兼容检查
tests/Everleaf.WorkspaceChecks/ 完整业务、恢复、目录租约及启动兼容检查
third_party/                  排序算法来源、许可和对照夹具
docs/                         新规划、验证记录和旧文档归档
```

无需安装 WinUI、Windows App SDK 或 Avalonia 即可构建核心。已在 Windows x64 和 Ubuntu 22.04 x64 从源码构建并通过检查。从 0.1.2 起，桌面客户端只维护 Windows x64 与 Ubuntu x64。

## 构建和验证

使用 .NET 10 SDK，在本目录运行，首次还原需要访问 NuGet：

```powershell
dotnet restore Everleaf.Core.sln
dotnet build Everleaf.Core.sln --configuration Release --no-restore
dotnet run --project tests/Everleaf.CoreChecks --configuration Release --no-build
dotnet run --project tests/Everleaf.StorageChecks --configuration Release --no-build
dotnet run --project tests/Everleaf.ApplicationChecks --configuration Release --no-build
dotnet run --project tests/Everleaf.ExportChecks --configuration Release --no-build
dotnet run --project tests/Everleaf.WorkspaceChecks --configuration Release --no-build
dotnet run --project examples/Everleaf.Headless --configuration Release --no-build
```

检查程序自行在本目录 `artifacts/` 下创建独立数据库，不读取用户的正式稿件。存储检查会启动辅助进程，验证中断写入和恢复场景。

## 当前调用方式

客户端优先引用 `Everleaf.Hosting`，通过 `EverleafRuntime.OpenAsync` 显式传入数据库路径。也可实现 `IWorkspaceStore` 并直接创建 `Workspace`，替换持久化适配器。

```csharp
using Everleaf.Application;
using Everleaf.Hosting;

static T Require<T>(WorkspaceResult<T> result) => result.IsSuccess ? result.Value! :
    throw new InvalidOperationException($"{result.Error!.Code}: {result.Error.Diagnostic}");

await using var workspace = Require(await EverleafRuntime.OpenAsync(new(databasePath)));
var opened = Require(await workspace.CreateBookAsync("我的作品")).Editor!;
Require(workspace.Edit(opened.Token, new ReplaceText(0, 0, "第一段正文。")));
Require(await workspace.FlushAsync());
```

界面负责输入法预览、渲染和系统交互，确认输入后才提交命令。宿主定时调用 `SaveIfDueAsync`；核心不会自行创建后台计时器。生产客户端需根据结构化错误处理重试、冲突和关闭失败，不应直接照搬示例中的抛异常策略。旧 `ManuscriptService` 保留为过渡底层 API。

`SqliteWorkspaceStore` 现位于 `Everleaf.Storage.Sqlite` 命名空间。旧 `ManuscriptService`、`AutomaticBackups`、`ChapterAutosave`、`DocxExport` 和 `StylePack` 保留原命名空间，但所在程序集已改变；旧客户端迁移时需要增加相应项目/包引用并重新构建。

## 代码来源和仓库关系

来源为相邻的 `Everleaf` 工作区，提取日期为 2026-12-04。来源 HEAD 为 `6459af7ee08a79ce8ce570e8f60a56ccb6814f5c`，提取的是含未提交改动的当前文件，不是该提交的纯检出。逐文件来源摘要见 [提取来源](docs/提取来源.json)。

代码仓库为 [L1quorHVH/Everleaf-Core](https://github.com/L1quorHVH/Everleaf-Core)。后续核心代码与规划以本目录为工作位置，提取来源清单记录的是初始快照，后续修改以版本记录为准。旧 WinUI 适配及旧仓库维护调整属于后续阶段。

本项目采用 [MIT License](LICENSE)，版权署名沿用远程仓库的 `2026 L1quorHVH`。第三方排序算法许可保留于 `third_party/fractional-indexing/LICENSE`。

历史界面原型中的 Noto Serif SC 字体适用字体目录内的 OFL 许可证，不属于项目 MIT 授权的原创代码。
