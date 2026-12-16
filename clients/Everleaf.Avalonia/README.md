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

## 写作

- 在书架新建作品，目录旁的加号在当前卷中建章。右上角更多菜单可以新建卷、改章名、保存作品版本或导出当前章 TXT。
- 在正文中按 Enter 分段、Shift + Enter 换行。Ctrl + Z 撤销，Ctrl + Y 重做。空闲时自动保存，Ctrl + S 立即保存。切章和关闭前也会请求保存。
- Ctrl + K 搜索标题、摘要和正文。按住鼠标左键拖选同段文字后，点击底栏的「批注」或按 Ctrl + M 添加批注。点击右栏批注可回到原文。核心保存批注锚点，客户端用引文长度和 SHA-256 校验范围。原文改变或偏好文件缺失时只显示锚点。
- 点击批注或情节点右侧的垃圾桶可以单独删除，正文保持不变。底部提示显示时，点击「撤销」或按 Ctrl + Z 可以恢复刚删除的条目。情节点仅支持在下一次编辑、切章或关闭提示之前撤销本次删除。
- 右栏可以修改摘要、情节点和每日目标，版本页支持创建快照并只读查看当前章。写作统计来自实际稿件，示例数值与原型有差异。
- Aa 可以切换暖纸、清白、夜航、字体和行距。Ctrl + Shift + F 进入或退出专注，Esc 退出专注或收起浮层。窗口宽度低于 1180 时右栏改为浮层，低于 860 时目录也改为浮层。

## 验证与边界

```powershell
dotnet run --project tests/Everleaf.AvaloniaChecks -c Release
dotnet run --project clients/Everleaf.Avalonia -c Release -- --check=artifacts/desktop-check
```

第一条命令在 Avalonia Headless 中模拟按住左键拖选、松开、替换选区和删除操作，检查撤销和重开后的结果。第二条需要图形桌面。程序会在指定目录中新建随机子目录作为测试库，并在指定目录写入五张客户区截图和 `pass.txt` 或 `failure.txt`。以本次退出码为准。覆盖示例顺序、中文文本输入事件、撤销重做、分段、滚动、自动保存、章纲、切章、检索、版本、空白作品、批注和数据库重开。

本轮在 Windows x64 和 Ubuntu 22.04.5 x64 虚拟机上通过桌面检查。Ubuntu 使用 Wayland 会话中的 XWayland，已验证空数据目录首次启动、从系统窗口关闭、再次打开示例章节、个人书架隔离和 SQLite 完整性。[查看 Ubuntu 写作页](Preview/ubuntu-writing.png)。页首截图来自 Windows。截图取自应用客户区，不含系统标题栏。

原生 TextBox 使用统一行高，无法独立复现网页段间距。不同平台的字体回退、缩放和换行也会影响像素位置。真实输入法候选窗、原生 Wayland 和 macOS 界面仍需验证。当前编辑器以纯文本和批注为主，尚未接入完整富文本、版本还原、整书导出及旧库迁移界面。

[字体来源](Assets/NOTICE.txt) · [字体许可](Assets/OFL.txt) · [插画来源](../../docs/avalonia/artwork.txt)
