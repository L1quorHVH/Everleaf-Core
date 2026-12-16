# Everleaf 青笺 · Avalonia 首个公开预览版

这是面向 Windows 和 Linux 的桌面写作客户端。程序自带 .NET 运行时，支持中文写作、分卷章节、批注、章纲、全书搜索、自动保存和历史版本查看。

## 下载与启动

| 平台 | 下载文件 | 启动方式 |
| --- | --- | --- |
| Windows x64 | `Everleaf-v0.1.0-preview.1-win-x64.zip` | 完整解压，双击 `Everleaf.Avalonia.exe`。想先试写可双击 `打开雾港示例.cmd`。 |
| Linux x64（glibc） | `Everleaf-v0.1.0-preview.1-linux-x64.tar.gz` | 解压后进入 Everleaf 目录，执行 `./Everleaf.Avalonia --demo`。 |
| Arch Linux x86_64 | `everleaf-bin-0.1.0preview1-1-x86_64.pkg.tar.zst` | 在下载目录执行 `sudo pacman -U ./everleaf-bin-0.1.0preview1-1-x86_64.pkg.tar.zst`，然后运行 `everleaf --demo`。 |

去掉 `--demo` 即可打开个人书架。两套书架分别保存，示例中的修改也会保留。下载区的 **Source code** 是源码。应用包未签名，`SHA256SUMS` 提供三个应用包的 SHA-256 校验值。

## 本次改进

- 按住鼠标左键可以正向、反向和跨段拖选，松开后保留选区。选中同段文字可点底栏的「批注」或按 Ctrl + M。
- 批注和情节点旁新增删除按钮。提示可见时点击「撤销」或按 Ctrl + Z 即可恢复刚删除的条目，删除批注不影响正文。
- 修复 Linux 首次启动时数据目录尚未创建可能导致稿库存放位置错误的问题。Arch 包声明 OpenSSL 3 兼容依赖。

## 试用提醒

请先用示例书架体验，重要文稿请另行备份。暂不自动迁移旧版 WinUI 稿库。Linux 使用 X11 后端，Wayland 桌面需提供 XWayland。若中文界面出现缺字，请安装中文字体。真实中文输入法和不同桌面环境下的缩放仍需更多验证。本次不提供 macOS 版本。

[查看使用说明](https://github.com/L1quorHVH/Everleaf-Core/blob/v0.1.0-preview.1/clients/Everleaf.Avalonia/README.md) · [反馈问题](https://github.com/L1quorHVH/Everleaf-Core/issues)

![Everleaf 写作界面](https://raw.githubusercontent.com/L1quorHVH/Everleaf-Core/v0.1.0-preview.1/clients/Everleaf.Avalonia/Preview/writing.png)
