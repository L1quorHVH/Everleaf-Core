# Everleaf · 雾港桌面预览

这是 [雾港设计稿](../../docs/avalonia/README.md) 的第一版原生实现。界面由 Avalonia 控件组成，正文可以直接输入和选择。所有作品数据通过 Everleaf.Hosting 打开的 Workspace 读写。核心解决方案不引用客户端。

[书架](Preview/shelf.png) · [批注](Preview/notes.png) · [夜间专注](Preview/focus.png) · [窄窗口](Preview/compact.png)

![Windows 客户区实测](Preview/writing.png)

## 运行

在仓库根目录使用 .NET 10 SDK。第一条命令打开独立示例书架，初次定位到《雾港来信》第七章。第二条打开个人书架。

```powershell
dotnet run --project clients/Everleaf.Avalonia -- --demo
dotnet run --project clients/Everleaf.Avalonia
```

在 Windows x64 上发布自带运行时的版本。

```powershell
dotnet publish clients/Everleaf.Avalonia -c Release -r win-x64 --self-contained true -o artifacts/Avalonia-win-x64
```

保留整个发布目录，双击 `打开雾港示例.cmd` 或 `Everleaf.Avalonia.exe`。两个书架都会保存修改，可以在书架底部互相切换。Windows 下分别使用 `%LOCALAPPDATA%\Everleaf.Studio\Preview` 和 `%LOCALAPPDATA%\Everleaf.Studio\Library`，其他系统从 LocalApplicationData 定位。目录内的 `data.db` 存稿件，`studio.json` 存外观、最近章节、目标、封面选择和批注引文提示。不会扫描或自动迁移旧版数据库。

### Ubuntu x64

在有 .NET 10 SDK 的机器上发布自带运行时的 Linux 版本。将整个输出目录复制到 Ubuntu，在图形桌面的终端中运行。跨系统拷贝后如缺少执行权限，先执行 `chmod +x Everleaf.Avalonia`。

```bash
dotnet publish clients/Everleaf.Avalonia -c Release -r linux-x64 --self-contained true -o artifacts/Avalonia-linux-x64
cd artifacts/Avalonia-linux-x64
./Everleaf.Avalonia --demo
```

去掉 `--demo` 会打开个人书架。Linux 上的数据根目录为 `$XDG_DATA_HOME/Everleaf.Studio`，未指定时默认为 `~/.local/share/Everleaf.Studio`。首次运行可自动创建尚不存在的数据目录。示例书架和个人书架分别使用 `Preview` 与 `Library` 子目录。

## 导入与设置

本节适用于 0.1.1-preview.1。此前发布的 0.1.0-preview.1 不含以下入口。

- 在书架点击「导入 TXT」，选择一个文件，检查编码、书名、预览和章节数，再点「导入为新作品」。同名会新建另一部作品。导入的文字计入作品总字数，今日净增从后续编辑开始计算。
- 自动识别优先读取 BOM，随后尝试严格 UTF-8 和 GB18030。也可手选 GB18030 / GBK、UTF-8、UTF-16 LE 或 BE。预览只展示开头，自动识别可能误判，务必检查中文是否正常。单次限制为 16 MiB、10 万行。
- 默认识别独立标题行，例如「第一章」「第 12 章 离岸」「第二回：来信」。标题和副标题之间应有空格或分隔符。首个标题之前的行会归入「前言」。关闭分章可原样保留所有标题行。较长的单章可能影响编辑速度，建议按章导入。
- 书架和写作页顶部都有独立的「设置」按钮，窄窗口显示滑杆图标，也可按 Ctrl + 逗号。外观页能预览主题、字体、字号和行距，写作页管理每日目标，数据页可复制当前书架路径，关于页提供应用信息。个人和示例书架分别保存设置。
- 选择「恢复默认设置」后仍需点击「保存设置」。恢复仅涉及外观和目标，取消或关闭会放弃此次调整。写作页 Aa 和每日目标仍可直接使用。

[后续迭代与性能目标](../../docs/项目迭代计划.md)

## 卷章右键菜单

![章节右键菜单](Preview/chapter-menu.png) ![卷右键菜单](Preview/volume-menu.png)

右键左侧的章节或卷名。操作作用于右键点击的条目。重命名、编辑其他章的摘要或添加情节点时，正文仍停在当前章节。

- **章节**可新建同卷章节、新建卷、重命名、添加或编辑摘要、添加情节点、在资源管理器中显示稿库、删除章节。未分卷章节的新章追加在未分卷区域。
- **卷**可在卷内新建章节、新建空卷、重命名卷、显示稿库、删除整卷。新建卷后右键卷名即可添加首章。
- **稿库位置**指当前书架的 SQLite 文件。Windows 定位到 `data.db`，其他平台打开所在目录。卷和章节共享这份数据库，若需要独立文本文件可打开该章后选择「更多 → 导出本章 TXT」。
- **情节点**可在「章纲」中添加，点击内容编辑，点击右侧垃圾桶删除。删除后可撤销。

## 删除和恢复

- 在书架点击作品卡片右下角的垃圾桶，或在目录右键选择「删除章节」「删除卷」。确认后先保存，再移入回收站。卷章删除提示可见时可点击「撤销」或按 Ctrl + Z。
- 删除当前章后优先打开下一章，末章则打开上一章。删除唯一一章会补一章「未命名章节」，恢复原章时也会保留这份空白稿或后续续写。
- 书架右上角的「回收站」可以恢复作品、卷和章节。整卷恢复只会带回随卷删除的章节。此前单独删除的章仍留在回收站。恢复会保留原卷、正文、章纲、批注和历史。当前没有永久清空操作。
- 章节名按原文显示。删除、恢复或新建卷章均不会给其他章节改号，也不会自动添加序号。
- 每章分别记住光标和滚动位置，切章、返回书架或正常退出后可继续写作。恢复的是光标位置，不会重新选中一整段文字。

## 写作

- 在书架新建作品，右键目录中的章或卷进行管理。右上角更多菜单可以保存作品版本、添加批注或导出当前章 TXT。
- 在正文中按 Enter 分段、Shift + Enter 换行。Ctrl + Z 撤销，Ctrl + Y 重做。空闲时自动保存，Ctrl + S 立即保存。切章和关闭前也会请求保存。
- 连续打字时可用 Ctrl + Z 整组撤销。停顿超过一秒、移动光标、句末标点或累计 32 个 UTF-16 单元会分组。粘贴、替换选区和换段独立撤销。每次确认输入都会立即交给核心，分组不延迟自动保存。
- [正文右键菜单](Preview/writing-menu.png)提供剪切、复制、粘贴、全选和添加批注。选中文字时底栏显示选区字数，单段选区还可直接添加批注。按住鼠标左键拖到正文上下边缘可持续滚动选择，松开停止。
- Ctrl + K 搜索标题、摘要和正文。按住鼠标左键拖选同段文字后，点击底栏的「批注」或按 Ctrl + M 添加批注。点击右栏批注可回到原文。核心保存批注锚点，客户端用引文长度和 SHA-256 校验范围。原文改变或偏好文件缺失时只显示锚点。
- 点击批注或情节点右侧的垃圾桶可以单独删除，正文保持不变。底部提示显示时，点击「撤销」或按 Ctrl + Z 可以恢复刚删除的条目。情节点仅支持在下一次编辑、切章或关闭提示之前撤销本次删除。
- 右栏可以修改摘要、情节点和每日目标，版本页支持创建快照并只读查看当前章。写作统计来自实际稿件，示例数值与原型有差异。
- Aa 可以切换暖纸、清白、夜航、字体和行距。Ctrl + Shift + F 进入或退出专注，Esc 退出专注或收起浮层。窗口宽度低于 1180 时右栏改为浮层，低于 860 时目录也改为浮层。

## 验证与边界

```powershell
dotnet run --project tests/Everleaf.AvaloniaChecks -c Release
dotnet run --project clients/Everleaf.Avalonia -c Release -- --check=artifacts/desktop-check
```

第一条命令在 Avalonia Headless 中模拟中文预编辑、整组撤销、右键剪贴板、上下边缘拖选、选区字数、替换选区和删除操作，检查撤销和重开后的结果，也覆盖设置校验、保存、TXT 预览与导入、删除确认与取消、作品和卷章恢复、原始标题、右键菜单、情节点删除与撤销、重启后的光标。第二条需要图形桌面。程序会在指定目录中新建随机子目录作为测试库，并在指定目录写入十张截图（含正文和卷章菜单、设置和导入预览）和 `pass.txt` 或 `failure.txt`。以本次退出码为准。覆盖示例顺序、中文文本输入事件、撤销重做、分段、滚动、自动保存、章纲、切章、检索、版本、空白作品、批注和数据库重开。

长章性能测试可运行 `dotnet run --project tests/Everleaf.AvaloniaChecks -c Release -- --perf 10000`。字符数支持 1000 到 50000 之间的整百数。末尾追加 `--reverse` 可按章末、章中、章首的顺序复测，排查预热对首组样本的影响。测试在临时书架按普通、批注侧栏、专注三种模式测量章首、章中、章末输入和同步布局，同时报告原生文本排版耗时与调用次数，并单独统计批注或遮罩绘制指令的记录开销。

本轮在 Windows x64 验证。此前曾在 Ubuntu 22.04.5 x64 虚拟机上通过桌面检查。Ubuntu 使用 Wayland 会话中的 XWayland，已验证空数据目录首次启动、从系统窗口关闭、再次打开示例章节、个人书架隔离和 SQLite 完整性。[查看 Ubuntu 写作页](Preview/ubuntu-writing.png)。页首截图来自 Windows。截图取自应用客户区，不含系统标题栏。

原生 TextBox 使用统一行高，无法独立复现网页段间距。不同平台的字体回退、缩放和换行也会影响像素位置。真实输入法候选窗、原生 Wayland 和 macOS 界面仍需验证。当前编辑器以纯文本和批注为主，尚未接入完整富文本、版本还原、整书导出及旧库迁移界面。

[字体来源](Assets/NOTICE.txt) · [字体许可](Assets/OFL.txt) · [插画来源](../../docs/avalonia/artwork.txt)
