# 余量

余量是一款 Windows 11 内存与磁盘工作台。打开后自动采集本机数据，并定向检查常用位置。界面展示物理内存组成、应用占用、磁盘目录和清理影响。

[下载 Windows 便携包](https://github.com/yangwei251003/system-space/releases/latest) · [打开网页演示](https://yangwei251003.github.io/system-space/)

![余量总览演示](docs/overview.png)

## 打开应用

1. 下载 Windows x64 便携 ZIP，完整解压。
2. 双击 **余量.exe**。若缺少 WebView2，请安装微软的 [Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/#download-section) 后重试。
3. 启动会显示内存和磁盘快照，定向检查临时目录、常用个人文件夹和本机优先项。磁盘页可对选定磁盘启动深度扫描。本机文件、进程与操作数据由应用在本机读取。网页演示使用固定的虚构数据。
4. 工作台关闭后结束扫描和采集。最近 30 条操作记录保存在当前用户的 `%LOCALAPPDATA%\SystemSpace\history.json`。

## 可以做什么

| 位置 | 功能与影响 |
| --- | --- |
| 内存 | 读取 Windows 可用物理内存、待机缓存和提交量，按应用汇总私有常驻内存，并显示余量自身开销。可以请求合规的前台应用正常退出，具体应用仍可能要求保存或取消退出。 |
| 建议清理 | 预览本账号临时目录中至少 7 天未修改的合规文件。确认后永久删除，部分应用可能重新创建缓存。 |
| 大文件 | 定位单个文件。对可操作的个人文件，可以勾选移入 Windows 回收站，在回收站中恢复。 |
| 回收站 | 查看 Windows 回收站。可按磁盘清空，清空会删除该磁盘回收站中的全部内容。移动文件入回收站后，原盘空间通常要等清空才会释放。 |
| 磁盘地图 | 查看目录下钻和文件排名。磁盘容量来自系统，目录和文件列表展示扫描到的逻辑大小，扫描范围可见。 |

快速扫描设置时间、条目和深度预算，显示当次范围。它根据在应用中查看过的目录和成功的清理操作调整优先顺序，优先记录仅保存在本机，可在磁盘页重置。深扫和快速扫描都跳过受保护、不可访问和链接目录，以及按需下载的文件。大文件默认从 256 MiB 起展示。真实的磁盘和内存差值也会随其他程序活动变化，记录中同时提供操作结果和实测数据。

## 从源码构建

需要 Windows x64、.NET 10 SDK、Node.js 22 或更新版本和 WebView2 Runtime。

```powershell
npm.cmd --prefix web ci
npm.cmd --prefix web run build
dotnet publish WinHost/WinHost.csproj -c Release -r win-x64 --self-contained true -o out/portable
```

运行 `out/portable/余量.exe`。可用 `npm.cmd --prefix web run dev` 运行网页演示。便携版使用本地 WebView2，不开放 HTTP 服务。窗体与网页之间通过限定的消息接口通讯，Windows 操作从已扫描的目标和一次性预览触发。


## 验证

```powershell
dotnet run --project tests/SystemSpace.Tests.csproj -c Release
```

测试只操作自动创建的临时文件和窗口，覆盖实时读数、扫描取消、文件身份复核、一次性预览、操作记录和正常关闭。
## 更新记录

**1.1.0** 强化内存呈现，新增应用私有常驻排行、自身用量、定向快扫、按盘深扫和本机扫描优先项。

参见[扫描方法与内存口径](docs/scan-strategy.md)。

**1.0.0** 初版，包含即时容量、实时内存、固定盘扫描、目录下钻、临时文件清理、个人文件回收、按盘清空回收站和操作记录。

项目采用 MIT 许可证，依赖组件沿用各自许可证。
