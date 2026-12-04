# Everleaf-Core 适配器拆分与 Linux 验证

日期：2026-12-04。先在 Linux 虚拟机验证原会话基线，修复恢复占用检测后完整通过，再完成适配器拆分与导出扩展，并在 Windows 和 Linux 复测。macOS 测试按当前安排暂缓。

## 模块边界

| 项目 | 负责内容 | 主要外部依赖 |
|---|---|---|
| Everleaf.Core | 领域模型、正文、编辑变换、排序及差异比较 | Ulid、DiffPlex |
| Everleaf.Application | 工作区、会话、持久化端口、导出契约、TXT | Core，无 SQLite/压缩/OpenXML |
| Everleaf.Storage.Sqlite | SQLite、历史、检索、备份、迁移版本检查、存储适配器 | Application、SQLite、ZstdSharp |
| Everleaf.Export.Docx | DOCX 编码、样式预设、标准导出适配器 | Application、OpenXML |
| Everleaf.Hosting | 默认 SQLite 运行时组合 | Application、Storage.Sqlite，不引用 DOCX |

```mermaid
flowchart TD
    UI[Avalonia 等未来客户端] --> Host[Hosting 默认运行时]
    UI --> Docx[Export.Docx 可选]
    Host --> Sqlite[Storage.Sqlite]
    Host --> App[Application]
    Sqlite --> App
    Docx --> App
    App --> Core[Core]
```

原存储、旧 `ManuscriptService` 和 `AutomaticBackups` 移入 SQLite 项目；旧 `ChapterAutosave` 移入 Application 的 Legacy 目录；原 DOCX 编码和预设移入 DOCX 项目。保留这些旧类型的命名空间，旧客户端仍需要增加相应引用并重新构建。新的 `SqliteWorkspaceStore` 命名空间是 `Everleaf.Storage.Sqlite`。

schema.sql 与样式预设保留原资源逻辑名，数据库 schema 仍为 2，正文规范化及内容哈希规则不变。这次没有执行用户数据迁移。

## Linux 首轮发现与修复

首轮领域、正文、搜索、历史及导出检查通过，备份恢复检查在“原生 SQLite 连接仍打开”场景失败。原 `FileShare.None` 检查在 Linux 上没有识别该连接，导致恢复错误地继续执行。

修复后，可读取的现有数据库在恢复前还会通过 SQLite 的 EXCLUSIVE locking mode 和独占事务检查访问状态，检测到忙碌或锁定时转换为 IO 失败。检查事务回滚，不提交正文修改；Everleaf 维护租约同时阻止遵循该协议的连接重新进入。[SQLite 锁模式说明](https://www.sqlite.org/pragma.html#pragma_locking_mode)、[WAL 独占访问说明](https://www.sqlite.org/wal.html)

检查覆盖本进程原生连接和跨进程原生连接：拒绝恢复后，外部进程及其提交内容保持不变。维护租约不是任意外部软件的全局锁，不支持其他程序在恢复过程中重新打开同一数据库。

随后修正物理目录的大小写比较：Windows 使用大小写不敏感比较，Linux 使用大小写敏感比较。Linux 专项检查确认 `attachments` 与 `ATTACHMENTS`、`data` 与 `DATA` 可作为不同目录处理。归档内部文件名的跨平台冲突约束保持不变，不将两个文件静默合并。

## 导出扩展与兼容保护

新增 `IManuscriptExporter`、`ExportCatalog`、`PreparedExport` 和结构化损失报告。内置 `everleaf.txt`、`everleaf.docx` 通过相同接口注册；测试中还注册了一个外部 JSON 导出器，不需要修改编辑或存储代码。

导出前校验选项、属性版本和未知字段、块类型、正文哈希及投影、重复 ID 和父子循环。TXT 和 DOCX 准确报告注音、格式、私有备注/批注、章纲及 XML 字符转换带来的损失。DOCX 支持不可定位输出流，编码缓冲完成后再复制，调用者的流不被关闭。

`BlockAttributes.FromJson` 现在拒绝重复键、无效值、缺失版本、未来版本和未知字段。schema 2 中出现未知属性时，正文与原始属性仍可只读打开；新会话和低层通用写接口均拒绝覆盖未知语义。该保护是当前能力的一部分，不等同于已经实现所有未来格式的协商协议。

## 实际验证结果

| 检查 | Windows x64 | Ubuntu 22.04.5 x64 |
|---|---|---|
| SDK | 10.0.403 | 10.0.404，运行时 10.0.15 |
| Release 构建 | 10 项目，0 警告、0 错误 | 10 项目，0 警告、0 错误 |
| 核心领域 | 2631 项通过 | 2631 项通过 |
| 存储各组计数合计 | 254 项通过 | 256 项通过 |
| 应用层 | 16 场景、188 断言通过 | 16 场景、188 断言通过 |
| 导出扩展 | 60 项通过 | 60 项通过 |
| 强制终止辅助进程后的恢复 | 通过 | 通过 |
| 试写、切章、重新打开 | 通过 | 通过 |
| 无界面示例与 TXT 导出 | 通过 | 通过 |

Linux 存储比 Windows 多两项目录大小写检查，属于该文件系统语义的专项用例，没有通过跳过失败项来完成检查。

Linux 未预装 .NET，测试使用独立临时目录中的 SDK、NuGet 缓存、源码和数据库，没有改动系统安装或现有项目。离线依赖源来自 Windows 已还原的同版本 12 个 NuGet 包；Linux 自行重新编译，未使用 Windows 编译产物。仅本次离线还原命令关闭网络审计，未在仓库配置中关闭 NuGet 审计。

本地正常联网还原已成功。最终 68 个源码、项目、配置及第三方夹具文件通过 SHA-256 对照，确保虚拟机测试版本与本地版本一致。测试日志保存在本地忽略目录 `artifacts/linux-baseline.log`、`artifacts/linux-fix.log`、`artifacts/linux-adapters-final.log`，文件摘要在 `artifacts/linux-source.sha256`。

## 独立依赖验证

检查实际 NuGet 资产图确认：Core 和 Application 仅带 Ulid、DiffPlex；Hosting 带 SQLite 与 ZstdSharp，但无 OpenXML。还发布到新的独立输出目录验证：

- `artifacts/core-only-validation` 仅含核心、领域检查程序及其纯托管依赖，2631 项领域检查可独立执行。
- `artifacts/default-host-validation` 不包含 OpenXML、System.IO.Packaging 或 DOCX 适配器。
- 导出扩展检查项目只引用 DOCX 适配器，不引用 SQLite，能够独立验证第三方导出器和 DOCX。

CI 当前配置 Windows 与 Ubuntu，增加了导出扩展检查和无界面示例。没有触发远程 GitHub CI、提交或推送。

## 尚未完成的工作

完整的最低读取/写入能力协商、旧版数据库迁移链、通用导入、动态插件发现、全局工作区所有权以及 Workspace 级备份恢复入口仍未实现。当前保留旧版本拒绝写入及未来版本只读/拒绝解码的保守行为。

Avalonia 的输入法、选区、命中测试与视觉样式尚未适配；本次 Linux 验证针对核心和无界面用例，不代表完整桌面客户端已通过。macOS、其他 Linux 发行版和更多文件系统仍不属于已验证范围。
