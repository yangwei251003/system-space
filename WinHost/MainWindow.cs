using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SystemSpace;

internal sealed class MainWindow : Form
{
    private const string Host = "system-space.local";
    private const string AppUrl = "https://" + Host + "/index.html";
    private readonly Diagnostics diagnostics;
    private readonly Workbench workbench;
    private readonly WebView2 view = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(238, 242, 250) };
    private readonly string appData;
    private readonly string? probePath;
    private readonly Stopwatch started = Stopwatch.StartNew();
    private readonly Label status;
    private bool initialized;
    private bool closing;
    private long firstSnapshotMs;
    private object? probeMetrics;
    private CoreWebView2Environment? environment;
    private bool? webViewVisible;

    public MainWindow(string appData, string? probePath)
    {
        this.appData = appData;
        this.probePath = probePath;
        diagnostics = new Diagnostics(appData);
        workbench = new Workbench(diagnostics, appData);
        Text = "余量";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        ClientSize = new Size(1240, 830);
        MinimumSize = new Size(660, 480);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(238, 242, 250);
        status = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Microsoft YaHei UI", 13),
            ForeColor = Color.FromArgb(19, 42, 76),
            Text = "正在读取这台电脑的余量…",
        };
        view.Visible = false;
        if (probePath is not null)
        {
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Opacity = 0;
        }
        Controls.Add(view);
        Controls.Add(status);
        Shown += InitializeView;
        Resize += (_, _) => NotifyVisibility();
    }

    protected override bool ShowWithoutActivation => probePath is not null;

    private async void InitializeView(object? sender, EventArgs args)
    {
        try
        {
            var assets = Path.Combine(AppContext.BaseDirectory, "web");
            if (!File.Exists(Path.Combine(assets, "index.html")))
                throw new InvalidOperationException("缺少界面文件。请完整解压便携包后打开余量。");
            CoreWebView2Environment.GetAvailableBrowserVersionString();
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(appData, "WebView"));
            if (closing) return;
            await view.EnsureCoreWebView2Async(env);
            if (closing) return;
            environment = env;
            environment.ProcessInfosChanged += OnWebViewProcessesChanged;
            OnWebViewProcessesChanged(environment, null);
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.SetVirtualHostNameToFolderMapping(Host, assets, CoreWebView2HostResourceAccessKind.Deny);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (!IsAppResource(e.Request.Uri))
                    e.Response = env.CreateWebResourceResponse(null, 403, "Forbidden", "Content-Length: 0");
            };
            core.NavigationStarting += (_, e) => e.Cancel = !IsAppDocument(e.Uri);
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.WebMessageReceived += Receive;
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess)
                {
                    status.Visible = false;
                    view.Visible = true;
                    if (probePath is not null) _ = ProbeUiAsync();
                }
                else ShowError("界面加载失败。请保留便携包内的文件结构，再重新打开。");
            };

            initialized = true;
            core.Navigate(AppUrl);
            diagnostics.StartScan("quick");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowError("缺少 Microsoft Edge WebView2 Runtime。安装该运行库后重新打开余量。");
        }
        catch (Exception exception)
        {
            ShowError("启动未完成。" + exception.Message);
        }
    }

    private static bool IsAppDocument(string value) => StringComparer.Ordinal.Equals(value, AppUrl);

    private static bool IsAppResource(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        url.Host == Host && url.IsDefaultPort && string.IsNullOrEmpty(url.UserInfo);

    private async void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!IsAppDocument(args.Source) || closing) return;
        string? id = null;
        try
        {
            var payload = args.WebMessageAsJson;
            if (payload.Length > 64_000) return;
            using var document = JsonDocument.Parse(payload);
            var message = document.RootElement;
            if (message.ValueKind != JsonValueKind.Object) return;
            if (!message.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String) return;
            id = idElement.GetString();
            if (string.IsNullOrEmpty(id) || id.Length > 100) return;
            var method = message.GetProperty("method").GetString() ?? "";
            var parameters = message.TryGetProperty("params", out var value) ? value : default;
            var result = await workbench.Dispatch(method, parameters, Handle);
            if (closing) return;
            if (method == "snapshot" && firstSnapshotMs == 0)
                firstSnapshotMs = started.ElapsedMilliseconds;
            if (method == "snapshot" && probePath is not null)
            {
                var snapshot = JsonSerializer.SerializeToElement(result, Workbench.Json);
                var memory = snapshot.GetProperty("memory");
                probeMetrics = new
                {
                    totalBytes = memory.GetProperty("totalBytes").GetInt64(),
                    availableBytes = memory.GetProperty("availableBytes").GetInt64(),
                    standbyAvailable = memory.TryGetProperty("standbyBytes", out _),
                    commitAvailable = memory.TryGetProperty("commitLimitBytes", out _),
                    applications = snapshot.TryGetProperty("applications", out var apps) ? apps.GetArrayLength() : 0,
                    ownProcesses = snapshot.TryGetProperty("appFootprint", out var own) ? own.GetProperty("processCount").GetInt32() : 0,
                    ownPrivateBytes = snapshot.TryGetProperty("appFootprint", out own) ? own.GetProperty("privateResidentBytes").GetInt64() : 0,
                };
            }
            Send(new { id, ok = true, result });
        }
        catch (Exception exception)
        {
            if (id is not null && !closing)
                Send(new { id, ok = false, error = exception is InvalidOperationException or ArgumentException
                    ? exception.Message : "操作未能完成。请重新读取数据后再试。" });
        }
    }

    private void Send(object message)
    {
        if (closing || !initialized || !IsAppDocument(view.CoreWebView2.Source)) return;
        view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, Workbench.Json));
    }

    private void OnWebViewProcessesChanged(object? sender, object? args)
    {
        if (closing || environment is null) return;
        try
        {
            diagnostics.SetOwnWebViewProcessIds(environment.GetProcessInfos().Select(process => process.ProcessId).ToArray());
        }
        catch (Exception exception) when (exception is COMException or NotImplementedException)
        {
            // Older WebView2 builds can still report the host process.
        }
    }

    private void NotifyVisibility()
    {
        if (!initialized || closing) return;
        var visible = WindowState != FormWindowState.Minimized;
        if (webViewVisible == visible) return;
        webViewVisible = visible;
        try
        {
            view.CoreWebView2.MemoryUsageTargetLevel = visible
                ? CoreWebView2MemoryUsageTargetLevel.Normal
                : CoreWebView2MemoryUsageTargetLevel.Low;
        }
        catch (Exception exception) when (exception is COMException or NotImplementedException)
        {
            // Visibility is still sent if this WebView2 version lacks a memory target hint.
        }
        Send(new { eventName = "visibility", visible });
    }

    private async Task ProbeUiAsync()
    {
        try
        {
            while (!closing && started.Elapsed.TotalSeconds < 25)
            {
                await Task.Delay(125);
                if (firstSnapshotMs == 0 || probeMetrics is null) continue;
                var scan = JsonSerializer.SerializeToElement(diagnostics.ScanStatus(), Workbench.Json);
                var scanStatus = scan.GetProperty("status").GetString();
                if (scanStatus is "idle" or "running") continue;
                if (scanStatus != "complete") throw new InvalidOperationException("启动测试中快速扫描未完成。");
                var ui = await view.CoreWebView2.ExecuteScriptAsync("""
                    (() => ({title:document.title,content:document.body.innerText.length,
                            bridge:typeof window.chrome?.webview?.postMessage === 'function',
                            stylesLoaded:[...document.styleSheets].some(s=>s.href?.endsWith('.css')),
                            sampleMode:document.body.innerText.includes('演示数据'),
                            headings:[...document.querySelectorAll('h1,h2')].map(h=>h.textContent)}))()
                    """);
                using var evidence = JsonDocument.Parse(ui);
                File.WriteAllText(probePath!, JsonSerializer.Serialize(new
                {
                    firstSnapshotMs,
                    completedScanMs = started.ElapsedMilliseconds,
                    scan = new
                    {
                        mode = scan.GetProperty("mode").GetString(),
                        files = scan.GetProperty("files").GetInt64(),
                        folders = scan.GetProperty("folders").GetInt64(),
                        tempFiles = scan.GetProperty("temporary").GetArrayLength(),
                        priorities = scan.GetProperty("priorities").GetArrayLength(),
                    },
                    metrics = probeMetrics,
                    evidence = evidence.RootElement,
                }, Workbench.Json));
                Close();
                return;
            }
            ShowError("测试窗口未收到指标。");
        }
        catch (Exception exception)
        {
            ShowError(exception.Message);
        }
    }

    private void ShowError(string message)
    {
        if (closing) return;
        if (probePath is not null)
        {
            File.WriteAllText(probePath, JsonSerializer.Serialize(new { error = message }, Workbench.Json));
            Close();
            return;
        }
        view.Visible = false;
        status.Text = message;
        status.Visible = true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;
        if (workbench.IsExecuting)
        {
            e.Cancel = true;
            return;
        }
        closing = true;
        if (environment is not null) environment.ProcessInfosChanged -= OnWebViewProcessesChanged;
        diagnostics.Dispose();
    }
}
