# 磁盘扫描与内存呈现

## 提速目标

常用场景是发现哪里值得清理。打开时读取 Windows 盘符余量并优先检查临时文件、常用个人目录和近期在余量里关注过的位置。快速扫描有工作量预算，范围和部分结果可见。需要核对某个盘的目录分布时，在磁盘页选择该盘并启动深度扫描。

目录统计使用逻辑文件大小。清理预览会重新核对文件身份、属性和分配大小，操作后重新读盘符余量。个人项目可还原的回收操作会与永久删除区分。已执行的操作从当前结果中更新，再次扫描全卷由用户选择。

本地优先顺序来自应用中主动查看目录和处理可清理项的记录。它影响读取顺序，删除规则仍由 Windows 文件身份和操作预览决定。优先记录在磁盘页可以重置。

## 三条扫描路径

| 路径 | 适用场景 | 工程取舍 |
| --- | --- | --- |
| 目录元数据枚举 | 便携版的定向检查、按盘深扫 | 普通用户权限即可运行。读取成本随条目和目录数量增长，快速扫描通过限深、预算和优先级控制范围。 [Windows 文件枚举](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-findfirstfileexw) |
| Windows Search | 为已有索引的目录提供候选 | 目录与文件取决于服务索引范围，候选适合后续用文件系统复核。Windows 会在高 CPU、高 I/O 或内存不足时降低索引负载。 [Windows Search 架构](https://learn.microsoft.com/en-us/windows/win32/search/-search-3x-wds-overview) |
| NTFS 元数据和变更日志 | 管理员明确选择的全盘索引或维护功能 | 批量文件记录适合大量条目，普通用户方案需考虑维护服务、卷兼容、日志重置和硬链接去重。需要目录归属和准确估算时还要跟踪适当的大小信息。 [NTFS 批量枚举](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ni-winioctl-fsctl_enum_usn_data) · [日志标识与权限](https://learn.microsoft.com/windows/win32/fileio/using-the-change-journal-identifier) |

Everything 将索引范围与按需获取的属性分别管理，更丰富的内存索引会占用更多内存。WizTree 的扫描过滤可大幅减少大磁盘的扫描量。余量优先采用限定范围的检查和逐步显示，保留按盘深扫入口。 [Everything 索引权衡](https://www.voidtools.com/en-us/support/everything/indexes/) · [WizTree 扫描过滤](https://diskanalyzer.com/guide)

如果扩展到跨启动增量索引，需要在索引过期、权限变动、日志被重建或事件缓冲溢出时重新核对受影响范围。 [Windows 目录事件缓冲](https://learn.microsoft.com/en-us/dotnet/api/system.io.filesystemwatcher.internalbuffersize)

## 内存口径

首屏同时解释正在使用与可用物理内存。待机缓存包含在可用量中，提交量与提交上限单独显示。应用排行使用可相加的私有常驻内存，展开后可查看组成。余量自身的私有内存包含宿主和属于这一实例的 WebView2 进程，内核和共享页仍由 Windows 整机读数覆盖。 [Windows 可用内存](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/ns-sysinfoapi-memorystatusex) · [进程私有工作集](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-process_memory_counters_ex2) · [WebView2 开销与性能](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/performance)

对比优化时，应分别记录首次真实读数、快速扫描结束、当前统计范围、清理结果准确性和应用自身内存。背景进程和文件系统缓存会改变整机读数。要定位突增来源，应对照相同机器上的进程组和连续采样。
