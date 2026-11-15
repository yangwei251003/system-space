using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SystemSpace;

internal sealed class Workbench
{
    private const int MaxBatch = 100;
    private static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(5);
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Diagnostics diagnostics;
    private readonly string historyPath;
    private readonly List<Receipt> receipts;
    private readonly Dictionary<string, Preview> previews = new(StringComparer.Ordinal);
    private bool openedRecycle;
    public bool IsExecuting { get; private set; }

    public Workbench(Diagnostics diagnostics, string appData)
    {
        this.diagnostics = diagnostics;
        historyPath = Path.Combine(appData, "history.json");
        receipts = LoadHistory();
    }

    public async Task<object> Dispatch(string method, JsonElement parameters, nint owner)
    {
        switch (method)
        {
            case "snapshot":
                return await Task.Run(diagnostics.Snapshot);
            case "startScan":
            {
                RequireIdle();
                var mode = ReadString(parameters, "mode", optional: true) ?? "quick";
                var volumeId = ReadString(parameters, "volumeId", optional: true);
                if (mode != "quick" && mode != "deep") throw new ArgumentException("请选择快速扫描或指定磁盘的深度扫描。");
                if (mode == "deep" && (volumeId is null || diagnostics.GetVolumeRoot(volumeId) is null))
                    throw new ArgumentException("请选择一块当前可访问的本地磁盘。");
                diagnostics.StartScan(mode, volumeId);
                return new { };
            }
            case "forgetScanHabits":
                RequireIdle();
                diagnostics.ForgetScanHabits();
                return new { };
            case "cancelScan":
                diagnostics.CancelScan();
                return new { };
            case "scanStatus":
                return diagnostics.ScanStatus();
            case "directory":
                return diagnostics.Directory(ReadString(parameters, "id"));
            case "history":
                return receipts.ToArray();
            case "recycleStatus":
            {
                var root = ResolveVolume(ReadString(parameters, "volumeId"));
                return await Task.Run(() => NativeActions.QueryRecycle(root));
            }
            case "openRecycle":
                Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true })?.Dispose();
                openedRecycle = true;
                return new { };
            case "openStorageSettings":
                Process.Start(new ProcessStartInfo("ms-settings:storagesense") { UseShellExecute = true })?.Dispose();
                return new { };
            case "openLocation":
                OpenLocation(ReadString(parameters, "id"));
                return new { };
            case "prepareAction":
                return await Prepare(parameters);
            case "executeAction":
                return await Execute(ReadString(parameters, "token"), owner);
            default:
                throw new ArgumentException("此版本不支持该操作。");
        }
    }

    private async Task<object> Prepare(JsonElement parameters)
    {
        RequireIdle();
        var kind = ReadString(parameters, "kind");
        var ids = ReadIds(parameters);
        var volumeId = ReadString(parameters, "volumeId", optional: true);

        List<Selection> targets = [];
        string detail;
        string? volumeRoot = null;
        RecycleInfo? recycleInfo = null;
        switch (kind)
        {
            case "deleteTemp":
            case "recycle":
            {
                if (ids.Length == 0) throw new ArgumentException("请先选择至少一个文件。");
                var temporary = kind == "deleteTemp";
                foreach (var id in ids)
                {
                    var file = diagnostics.GetFile(id);
                    if (file is null || temporary != file.IsTemporary || (!temporary && !file.CanRecycle))
                        throw new InvalidOperationException("部分文件已变化或不在可操作范围内。请重新扫描。");
                    volumeId ??= file.VolumeId;
                    if (!string.Equals(volumeId, file.VolumeId, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("请按磁盘分别操作，以便核对释放结果。");
                    targets.Add(new Selection(id, Path.GetFileName(file.Path), file.Path, null, file));
                }
                targets = await Task.Run(() => targets.Select(target =>
                {
                    var stamp = NativeActions.InspectFile(target.File!, temporary);
                    return target with { Stamp = stamp, Bytes = stamp?.AllocationBytes };
                }).ToList());
                RequireIdle();
                if (targets.All(target => target.Stamp is null))
                    throw new InvalidOperationException("所选文件当前锁定或已变化。请关闭相关应用或重新扫描。");
                detail = temporary
                    ? "确认后永久删除仍符合条件的旧临时文件。缓存可能会重新生成。日志和转储删除后无法用于故障排查。已锁定或发生变化的文件会跳过。"
                    : "所选文件移入 Windows 回收站，可从回收站恢复。只有清空回收站后才会释放磁盘空间。已锁定或发生变化的文件会跳过。";
                break;
            }
            case "emptyRecycle":
            {
                if (!openedRecycle) throw new InvalidOperationException("请先打开回收站查看现有项目。");
                if (volumeId is null) throw new ArgumentException("请选择要清空回收站的磁盘。");
                volumeRoot = ResolveVolume(volumeId);
                recycleInfo = NativeActions.QueryRecycle(volumeRoot);
                if (!recycleInfo.Available || recycleInfo.ItemCount == 0)
                    throw new InvalidOperationException("此磁盘的回收站为空或暂不可用。");
                targets.Add(new Selection(volumeId, $"{volumeId} 回收站内全部 {recycleInfo.ItemCount:N0} 项", null, recycleInfo.Bytes));
                detail = "将永久清除这个磁盘回收站中的全部项目，包括之前移入的文件。Windows 会再次显示所选操作的确认。";
                break;
            }
            case "closeApp":
            {
                if (ids.Length != 1) throw new ArgumentException("每次请选择一个前台应用。");
                var app = diagnostics.GetApp(ids[0]);
                if (app is null || !NativeActions.CanCloseApp(app))
                    throw new InvalidOperationException("此窗口已退出、受保护或当前无法关闭。");
                targets.Add(new Selection(app.Id, app.Name, null, null, App: app));
                volumeId = null;
                detail = "向此应用发送正常的关闭请求。若有未保存的内容，请在应用自己的窗口中处理提示。实际增加的可用内存会在操作后重新测量。";
                break;
            }
            default:
                throw new ArgumentException("此版本不支持该清理操作。");
        }

        var token = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        foreach (var expired in previews.Where(item => item.Value.Expires <= now).Select(item => item.Key).ToArray())
            previews.Remove(expired);
        if (previews.Count >= 32) previews.Remove(previews.Keys.First());
        previews[token] = new Preview(kind, volumeId, volumeRoot, recycleInfo, targets, now + PreviewLifetime);
        return new
        {
            token,
            kind,
            items = targets.Select(target => new { target.Id, target.Label, target.Path, target.Bytes }).ToArray(),
            estimatedBytes = kind == "recycle" ? 0L : targets.Sum(target => target.Bytes ?? 0L),
            detail,
        };
    }

    private async Task<Receipt> Execute(string token, nint owner)
    {
        RequireIdle();
        if (!previews.Remove(token, out var preview) || preview.Expires <= DateTimeOffset.UtcNow)
            throw new InvalidOperationException("操作预览已过期或已使用，请重新预览。");
        IsExecuting = true;
        try
        {
            var beforeBytes = CurrentBytes(preview);
            var items = await RunOnSta(() => DoActions(preview, owner));
            if (preview.Kind == "closeApp" && items.Any(item => item.Status == "success"))
                await Task.Delay(900);
            var afterBytes = CurrentBytes(preview);
            var receipt = new Receipt(preview.Kind, DateTimeOffset.Now, items, beforeBytes, afterBytes, preview.VolumeId);
            Record(receipt);
            if (preview.Kind is "deleteTemp" or "recycle" && items.Any(item => item.Status == "success"))
            {
                var successfulIds = items.Where(item => item.Status == "success").Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
                diagnostics.NoteCleanedPaths(preview.Targets.Where(target => successfulIds.Contains(target.Id))
                    .Select(target => target.File!.Path));
                diagnostics.RefreshAfterAction(successfulIds);
            }
            return receipt;
        }
        finally
        {
            IsExecuting = false;
        }
    }

    private static ItemReceipt[] DoActions(Preview preview, nint owner)
    {
        var results = new List<ItemReceipt>(preview.Targets.Count);
        foreach (var target in preview.Targets)
        {
            OperationResult result;
            try
            {
                result = preview.Kind switch
                {
                    "closeApp" => NativeActions.CloseApp(target.App!),
                    "emptyRecycle" => NativeActions.EmptyRecycle(preview.VolumeRoot!, owner, preview.RecycleInfo!),
                    _ when target.Stamp is null => new("skipped", "预览时无法安全打开，已跳过。"),
                    "deleteTemp" => NativeActions.DeleteTemp(target.File!, target.Stamp),
                    "recycle" => NativeActions.Recycle(target.File!, target.Stamp, owner),
                    _ => new("failed", "未知操作。"),
                };
            }
            catch
            {
                result = new("failed", "Windows 未能完成这项操作。");
            }
            results.Add(new ItemReceipt(target.Id, target.Label, result.Status, result.Detail));
        }
        return results.ToArray();
    }

    private static Task<T> RunOnSta<T>(Func<T> operation)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { result.SetResult(operation()); }
            catch (Exception exception) { result.SetException(exception); }
        })
        {
            IsBackground = true,
            Name = "SystemSpace Windows Shell",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    private long? CurrentBytes(Preview preview) => preview.VolumeId is not null
        ? diagnostics.GetFreeBytes(preview.VolumeId)
        : MemoryStatus.Available();

    private string ResolveVolume(string id) => diagnostics.GetVolumeRoot(id)
        ?? throw new ArgumentException("磁盘已离线或不在此应用的本机分析范围。");

    private void OpenLocation(string id)
    {
        var path = diagnostics.GetLocation(id) ?? throw new InvalidOperationException("这个位置已变化。请重新扫描。");
        var startInfo = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        if (Directory.Exists(path))
            startInfo.ArgumentList.Add(path);
        else if (File.Exists(path))
            startInfo.ArgumentList.Add("/select," + path);
        else
            throw new InvalidOperationException("这个文件或文件夹已移走。");
        Process.Start(startInfo)?.Dispose();
    }

    private List<Receipt> LoadHistory()
    {
        try
        {
            if (File.Exists(historyPath) && new FileInfo(historyPath).Length < 4_000_000)
                return JsonSerializer.Deserialize<List<Receipt>>(File.ReadAllText(historyPath), Json)?.Take(30).ToList() ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return [];
    }

    private void Record(Receipt receipt)
    {
        receipts.Insert(0, receipt);
        if (receipts.Count > 30) receipts.RemoveAt(receipts.Count - 1);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);
            var temporary = historyPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(receipts, Json));
            File.Move(temporary, historyPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The active session still has the receipt if the history file is unavailable.
        }
    }

    private void RequireIdle()
    {
        if (IsExecuting) throw new InvalidOperationException("上一项操作还在进行，请等待操作结果。");
    }

    private static string? ReadString(JsonElement parameters, string key, bool optional)
    {
        if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty(key, out var member) &&
            member.ValueKind == JsonValueKind.String && member.GetString() is { Length: > 0 and <= 256 } value)
            return value;
        return optional ? null : throw new ArgumentException("操作缺少有效的选择。");
    }

    private static string ReadString(JsonElement parameters, string key) => ReadString(parameters, key, optional: false)!;

    private static string[] ReadIds(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("ids", out var list))
            return [];
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxBatch)
            throw new ArgumentException($"每批最多操作 {MaxBatch} 个项目。");
        return list.EnumerateArray().Select(item =>
            item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 and <= 256 } id
                ? id : throw new ArgumentException("操作包含无效项目。")).Distinct(StringComparer.Ordinal).ToArray();
    }

    private sealed record Selection(string Id, string Label, string? Path, long? Bytes,
        FileTarget? File = null, FileStamp? Stamp = null, AppTarget? App = null);
    private sealed record Preview(string Kind, string? VolumeId, string? VolumeRoot,
        RecycleInfo? RecycleInfo, IReadOnlyList<Selection> Targets, DateTimeOffset Expires);
    internal sealed record ItemReceipt(string Id, string Label, string Status, string Detail);
    internal sealed record Receipt(string Kind, DateTimeOffset At, ItemReceipt[] Items,
        long? BeforeBytes, long? AfterBytes, string? VolumeId);
}
