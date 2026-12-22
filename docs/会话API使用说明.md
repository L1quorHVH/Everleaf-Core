# Everleaf-Core 会话 API 使用说明

当前 API 处于实验阶段，适合无界面集成和后续 Avalonia 接入。入口是 `Everleaf.Hosting.EverleafRuntime`，应用流程位于 `Everleaf.Application.Workspace`。可运行示例见 `examples/Everleaf.Headless`。

SQLite 适配器已拆入 `Everleaf.Storage.Sqlite`，自定义存储仍通过 `IWorkspaceStore` 接入。DOCX 是独立可选项目，导出接入见 [导出扩展接入](导出扩展接入.md)。

## 打开工作区

`EverleafRuntime.OpenAsync(new EverleafOptions(databasePath))` 返回 `WorkspaceResult<Workspace>`。路径由客户端显式选择；核心不选择平台目录，不打开窗口。`EverleafOptions` 可注入 `TimeProvider` 与 `AutosaveOptions`。

`WorkspaceResult<T>.IsSuccess` 表示操作成功，成功时读取 `Value`，失败时读取 `Error.Code`。`Error.Diagnostic` 供日志诊断，界面根据错误码本地化。遇到编程错误或未预期故障仍可能抛出异常，不把所有异常伪装成业务失败。

`Snapshot.StoreInfo` 提供启动时的只读状态和警告。`Snapshot.Editor` 在打开章节后提供正文、章纲、修订号、编辑代次、建议选区、保存状态及保存错误。失败结果本身不携带成功值，失败后可直接读取 `workspace.Snapshot` 获取仍保留的稿件。

需要替换持久化实现时，注入 `IWorkspaceStore` 并构造 `Workspace`。适配器需要保证单个写入方法的事务一致性，将预期失败映射为 `WorkspaceStoreException`；其 `Info` 是不执行 IO 的不可变启动信息。工作区不拥有外部注入适配器的资源释放职责；当前 SQLite 适配器采用短连接，无常驻连接。

运行时创建的 Workspace 额外拥有目录租约，安全关闭才释放。直接构造 Workspace 的高级调用方可通过 `lifetime` 传入由工作区拥有的资源。可选业务端口按系列卷章、检索、历史、备份、开放归档拆分，通过 `Capabilities` 判断是否实现；不支持时返回 UnsupportedCapability，不隐式保存。

## 当前支持的操作

| 操作 | 行为 |
|---|---|
| `CreateBookAsync` | 先保存当前章，再创建作品及首章，成功后切换会话 |
| `CreateChapterAsync` | 先保存当前章，在指定作品及可选卷中创建章节并打开 |
| `OpenChapterAsync` | 先保存当前稿，再读取目标；同一章直接保留会话与撤销栈 |
| `Edit` | 校验会话令牌后执行文字、段落、格式、批注、撤销或重做命令 |
| `UpdateMetadata` | 更新内存中的标题、摘要和情节点，纳入自动保存与 Flush |
| `FlushAsync` | 等待并确认所有当前正文捕获及章纲，保存期间允许继续编辑 |
| `SaveIfDueAsync` | 宿主定时驱动，按空闲/最长窗口保存一个捕获或一份章纲 |
| `ReadShelfAsync`、`ReadOutlineAsync` | 查询已持久化书架/目录，不隐式提交内存草稿 |
| `PrepareBookExportAsync` | 保存当前稿后读取整书导出快照，并沿用已有导出前版本点逻辑 |
| `ReloadChapterAsync` | 无未保存稿时重载；显式 `discardUnsavedChanges=true` 才允许丢弃本地稿 |
| `TryCloseAsync` | 保存成功才关闭；失败仍保留原会话 |
| `WatchAsync` | 订阅不可变工作区状态，订阅取消或工作区关闭后结束 |

`PrepareBookExportAsync` 的可选 `checkpointChapterId` 只用于检查点命名，不筛选导出范围；返回值是整书快照。客户端需要当前章导出时，不应把它误当作章节过滤器。

## 提交编辑命令

每个命令都使用当前 `EditorSnapshot.Token`。令牌包含会话 ID 和编辑代次；保存完成只改变持久化修订号，不使内容令牌失效。正文或章纲改变后应使用返回快照里的新令牌。

过期代次返回 `StaleGeneration`；切章后的延迟命令返回 `StaleSession`。切章、重载、导出和关闭过程中返回 `Busy`。调用者应依据最新快照刷新或重试，不能无条件把旧坐标套到新内容上。

编辑位置采用 UTF-16 code unit，不能越界或切开代理对。客户端负责光标移动及用户删除时的文本元素边界；此入口目前不实现键盘移动或屏幕命中测试。输入法组合态留在客户端预览，确认后提交一次命令；切章与关闭前客户端应先确认或取消组合。

撤销栈仅管理正文编辑。章纲是独立草稿，不纳入正文撤销栈。保存与打开同一章保留正文撤销栈，切换其他章节或显式重载会创建新会话。

## 并发和保存

所有状态变更和快照读取通过短锁串行化，持久化及生命周期操作通过独立异步队列串行化。IO 等待期间不持有状态锁，因此普通保存时可以继续输入；会话替换操作暂停输入，成功后才切换会话。

保存只确认已提交捕获，不覆盖后续输入。跨午夜的捕获先按旧日保存，再确认新日捕获。默认空闲窗口为 2 秒，最长窗口为 15 秒，自动失败重试间隔为 5 秒；手动 Flush 不受退避限制。核心没有后台计时器，宿主可按适当周期调用 `SaveIfDueAsync`，也应在显式保存、切章及退出时调用相应入口。

正文和章纲分两个事务顺序保存。正文成功而章纲失败时，正文已经提交，工作区仍标记为待保存/失败并保留章纲；重试只提交未确认部分，不回滚已成功的正文。

冲突返回 `Conflict`，不会覆盖外部数据。客户端可先从快照保全本地稿，再选择显式重载。`ReloadChapterAsync` 即使允许丢弃，目标读取失败也保留旧会话。

`CancellationToken` 允许取消等待及提交前操作。SQL 开始后，SQLite 适配器不再以取消隐藏提交结果；提交后的代次仍被确认。多步骤流程可能部分成功后取消，客户端应查看快照，不把取消当作事务回滚。

## 状态通知与关闭

`WatchAsync` 为每个订阅维护一个最新状态槽，慢订阅者会跳过中间状态。它提供界面刷新依据，不是操作日志，也不保证观察到每一个 `Saving` 状态。消费方自行切回 Avalonia 或其他 UI 线程；库内部不向调用方同步上下文派发工作。

收到持久化修订号变化后，才可确认相应保存完成。`IsDirty` 与 `SaveState` 已由核心计算，客户端不需重新猜测保存代次。

交互式客户端应优先调用 `TryCloseAsync`，成功才真正关闭窗口。`DisposeAsync` 同样会尝试保存，失败抛出 `WorkspaceCloseException` 并保持工作区打开，不静默丢稿。示例中的 `await using` 适合演示；生产界面应处理关闭失败后的留窗与重试。

## 当前限制

每个 Workspace 同时管理一个可写章节。默认运行时通过 session.lock 独占整个数据目录，与旧 WinUI 的锁约定兼容；直接构造 Workspace 的调用方须自行管理目录所有权。原生外部 SQLite 程序不参与目录约定，写入仍由修订号及恢复维护检查保护，不视为协作支持。

领域层与应用层已不再传递引用 SQLite、压缩和 OpenXML。通用导入、动态插件发现、完整格式迁移链和跨语言 Host 尚未实现。从 0.1.2 起，桌面客户端仅维护 Windows x64 和 Ubuntu x64。

## 完整业务和恢复

除上表的基本会话操作外，Workspace 还提供 CreateSeries、EditBook、CreateVolume、EditOutline、Search、ReadProgress、CreateNamedVersion、ReadVersions、ReadVersion、CompareVersion、CopyVersionChapter、CreateMilestone、MarkChapterDone、ReadTrash、RestoreBlock、CreateBackup、RestoreBackup、SetBackupMirror、ReadBackupMirror、RunAutomaticBackups 和 ExportOpenArchive 的异步入口。

检索、建立版本、比较当前稿、读取回收站、备份和恢复前会提交当前正文与章纲；统计和版本列表等纯读取不强制保存。目录直接编辑当前章时同步会话修订号和标题；标记完成保留正文撤销栈。取回活动章段落后重建会话，旧令牌作废。

作品资料和卷章整理由 `ICompositionStore` 提供，能力标志为 `WorkspaceCapabilities.Composition`。`SetBookDetailsAsync` 在同一事务保存书名、系列及扩展资料。`ArrangeAsync` 接受当前令牌与 `MoveChapters`、`DuplicateChapter`、`SplitChapter`、`MergeNextChapter` 或 `ChangeChapterStatus`。先提交活动稿，再校验修订号，成功后用新会话接管并返回批注 ID 映射。此时旧令牌失效。移动顺序由调用方给出，插入点由目标卷和可选的下一章 ID 确定。拆并事务含操作前版本。

`ManuscriptImport.Parse` 将 TXT、Markdown、DOCX 转换为可预览的导入计划。`ImportedChapter.Volume` 与 `StartsVolume` 可以区分同名的不同卷。整书快照通过 `BookSelection.SelectChapters` 投影为选章快照再交给 `ExportCatalog`。模板仅修改输出投影。旧 WinUI 格式 2 可用 `WinUiMigration.Inspect` 创建临时预览，确认后 `SaveCopy` 写入全新目录，调用方需要释放预览对象。

单章恢复由可选的 `IChapterRecoveryStore` 提供。先检查 `workspace.Capabilities.HasFlag(WorkspaceCapabilities.ChapterRecovery)`。调用 `CopyVersionChapterAsync(token, versionId, title)` 时，核心验证当前会话令牌并保存当前稿。SQLite 适配器在同一事务中把所选版本的本章复制到当前卷末尾，返回新章 ID 和批注新旧 ID 映射。原章和会话保持可用，客户端可显式打开副本。仅实现历史读取的适配器可以不实现该接口。

`RunAutomaticBackupsAsync` 先提交待保存内容，再执行备份。压缩时允许继续编辑，后续输入需在下一次保存和备份时写入。调用方管理定时器，默认日快照保留 30 天，可用具名参数 `dailyRetentionDays` 在 1 至 365 天内调整。默认调用检查当天备份和镜像，传入 `atExit: true` 强制生成新快照。退出时应先停止接收输入，检查返回的本机、镜像和设置错误，再调用 `TryCloseAsync`。

RestoreBackup 成功后清空当前会话，界面应重新显示书架或打开备份中的章节。输入包损坏时保留原会话；已提交恢复但无法接管，或存在未回滚的恢复记录时返回 ReopenRequired，快照 RequiresReopen=true，停止读写旧会话，仅允许安全关闭。

启动时数据库本身无法打开，使用 `EverleafRuntime.RecoverAsync(options, archive)`。它先获取目录租约，显式恢复并保留原文件，然后返回已经持有租约的新 Workspace。该入口不会绕过未来版本库的禁止降级规则。

`ManuscriptFormats` 公布当前数据库、正文、属性与备份格式版本，StoreInfo.DatabaseSchemaVersion 表示实际打开的数据库版本。最低读取声明不被满足、或未来数据库缺少必要结构时，在启动阶段拒绝解码并释放目录租约。
