using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using SystemSpace;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--window", var evidencePath])
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TestWindow(evidencePath));
            return 0;
        }

        var localTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");
        var folder = Path.Combine(localTemp, "SystemSpace_Test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            TestDelete(folder, localTemp);
            TestDiagnostics(folder);
            TestHabits(folder);
            TestWorkbench(folder);
            TestCloseWindow(folder);
            Console.WriteLine("PASS: all native integration assertions");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            foreach (var path in Directory.EnumerateFiles(folder))
                File.Delete(path);
            Directory.Delete(folder);
        }
    }

    private static void TestDelete(string folder, string root)
    {
        var unique = new byte[128 * 1024];
        Random.Shared.NextBytes(unique);
        var path = Path.Combine(folder, "old.tmp");
        var aged = DateTime.UtcNow.AddDays(-9);
        File.WriteAllBytes(path, unique);
        Check(NativeActions.InspectFile(Target(path, root), true) is null, "recent file remains ineligible");
        File.SetLastWriteTimeUtc(path, aged);
        var target = Target(path, root);
        var stamp = NativeActions.InspectFile(target, true);
        Check(stamp is not null && stamp.AllocationBytes > 0, "old temporary file previewed with measured allocation");

        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Check(NativeActions.InspectFile(target, true) is null, "locked file stays out of preview");
            Check(NativeActions.DeleteTemp(target, stamp!).Status != "success" && File.Exists(path), "file locked after preview remains intact");
        }

        var original = Path.Combine(folder, "original.tmp");
        File.Move(path, original);
        File.WriteAllBytes(path, unique);
        File.SetLastWriteTimeUtc(path, aged);
        Check(NativeActions.DeleteTemp(target, stamp!).Status != "success" && File.Exists(path), "same-size, same-time replacement is rejected");
        File.Delete(path);
        File.Move(original, path);
        target = Target(path, root);
        stamp = NativeActions.InspectFile(target, true);
        Check(stamp is not null, "original file can be previewed again");

        var sibling = Path.Combine(folder, "another-link.tmp");
        Check(CreateHardLink(sibling, path, 0), "fixture NTFS hard link created");
        Check(NativeActions.InspectFile(target, true) is null, "hard-linked candidate rejected");
        Check(NativeActions.DeleteTemp(target, stamp!).Status != "success" && File.Exists(path) && File.Exists(sibling), "hard-link race preserves both entries");
        File.Delete(sibling);

        stamp = NativeActions.InspectFile(target, true);
        Check(stamp is not null, "single-link candidate previewed");
        var result = NativeActions.DeleteTemp(target, stamp!);
        Check(result.Status == "success" && !File.Exists(path), "only previewed fixture deleted using validated handle");
        Check(NativeActions.DeleteTemp(target, stamp!).Status != "success", "stale action cannot succeed twice");
    }

    private static void TestDiagnostics(string folder)
    {
        using var diagnostics = new Diagnostics();
        var snapshot = Serialize(diagnostics.Snapshot());
        var memory = snapshot.GetProperty("memory");
        var available = memory.GetProperty("availableBytes").GetInt64();
        var total = memory.GetProperty("totalBytes").GetInt64();
        Check(total > 0 && available > 0 && available <= total, "real physical memory sample");
        Check(memory.GetProperty("standbyBytes").GetInt64() <= available && memory.GetProperty("freeBytes").GetInt64() <= available,
            "standby and completely free bytes are included in availability");
        Check(memory.GetProperty("commitBytes").GetInt64() > 0 &&
              memory.GetProperty("commitLimitBytes").GetInt64() >= memory.GetProperty("commitBytes").GetInt64(),
            "system commit meter has an independent Windows limit");
        var applications = snapshot.GetProperty("applications").EnumerateArray().ToArray();
        Check(applications.Length > 0 && applications.All(app => app.GetProperty("processCount").GetInt32() > 0),
            "processes are aggregated into real application groups");
        Check(snapshot.GetProperty("appFootprint").GetProperty("processCount").GetInt32() == 1,
            "host-only fixture footprint excludes unrelated WebView2 groups");
        var drive = new DriveInfo(Path.GetPathRoot(folder)!);
        var volume = snapshot.GetProperty("volumes").EnumerateArray().Single(x => x.GetProperty("id").GetString() == drive.Name[..2]);
        Check(volume.GetProperty("totalBytes").GetInt64() == drive.TotalSize, "authoritative Windows volume size");

        diagnostics.StartScan();
        Check(Serialize(diagnostics.ScanStatus()).GetProperty("mode").GetString() == "quick", "ordinary startup starts a scoped quick scan");
        Check(SpinWait.SpinUntil(() => Serialize(diagnostics.ScanStatus()).GetProperty("files").GetInt64() > 0, 5000), "scan progresses asynchronously");
        diagnostics.CancelScan();
        var after = Serialize(diagnostics.ScanStatus()).GetProperty("status").GetString();
        Check(after is "cancelled" or "complete" ||
            SpinWait.SpinUntil(() => Serialize(diagnostics.ScanStatus()).GetProperty("status").GetString() == "cancelled", 4000),
            "scan cancellation stops traversal");

        var api = new Workbench(diagnostics, folder);
        Reject(() => api.Dispatch("executeAction", Parameters(new { token = "fabricated-token" }), 0).GetAwaiter().GetResult(), "unknown action token rejected");
        Reject(() => api.Dispatch("prepareAction", Parameters(new { kind = "emptyRecycle", ids = Array.Empty<string>(), volumeId = drive.Name[..2] }), 0).GetAwaiter().GetResult(),
            "empty recycle action requires prior user-facing bin inspection");
        Reject(() => api.Dispatch("startScan", Parameters(new { mode = "deep" }), 0).GetAwaiter().GetResult(),
            "deep scan requires an explicit ready local volume");
        Reject(() => api.Dispatch("arbitraryCommand", Parameters(new { }), 0).GetAwaiter().GetResult(), "unregistered app message rejected");
    }

    private static void TestHabits(string folder)
    {
        var viewed = Path.Combine(folder, "viewed");
        var cleaned = Path.Combine(folder, "cleaned");
        var habits = new ScanHabits(folder);
        habits.Record(viewed, cleaned: false);
        habits.Record(cleaned, cleaned: true);
        var reread = new ScanHabits(folder);
        Check(reread.Priorities().SequenceEqual(new[] { cleaned, viewed }),
            "local scan priorities persist and confirmed cleanup outranks one view");
        reread.Clear();
        Check(new ScanHabits(folder).Priorities().Length == 0, "scan priorities can be reset");
    }

    private static void TestWorkbench(string folder)
    {
        var item = Path.Combine(folder, "workbench-old.tmp");
        using (var stream = File.Create(item))
            stream.SetLength(16 * 1024 * 1024);
        File.SetLastWriteTimeUtc(item, DateTime.UtcNow.AddDays(-9));
        using var diagnostics = new Diagnostics();
        diagnostics.StartScan();
        string? id = null;
        Check(SpinWait.SpinUntil(() =>
        {
            var entries = Serialize(diagnostics.ScanStatus()).GetProperty("temporary");
            foreach (var entry in entries.EnumerateArray())
                if (string.Equals(entry.GetProperty("path").GetString(), item, StringComparison.OrdinalIgnoreCase))
                    id = entry.GetProperty("id").GetString();
            return id is not null;
        }, 8000), "scan publishes the exact test candidate");

        var workbench = new Workbench(diagnostics, folder);
        var preview = Serialize(workbench.Dispatch("prepareAction",
            Parameters(new { kind = "deleteTemp", ids = new[] { id } }), 0).GetAwaiter().GetResult());
        Check(File.Exists(item) && preview.GetProperty("items").GetArrayLength() == 1, "prepareAction changed no file");
        var token = preview.GetProperty("token").GetString();
        var execute = Parameters(new { token });
        var receipt = Serialize(workbench.Dispatch("executeAction", execute, 0).GetAwaiter().GetResult());
        Check(receipt.GetProperty("items")[0].GetProperty("status").GetString() == "success" && !File.Exists(item),
            "preview token executes only the selected temporary fixture");
        Check(diagnostics.GetFile(id!) is null, "successful action removes its candidate without triggering a fresh volume walk");
        Check(receipt.TryGetProperty("beforeBytes", out _) && receipt.TryGetProperty("afterBytes", out _),
            "receipt includes before and after observations");
        var history = Serialize(workbench.Dispatch("history", Parameters(new { }), 0).GetAwaiter().GetResult());
        Check(history.GetArrayLength() == 1 && File.Exists(Path.Combine(folder, "history.json")), "operation history persists locally");
        Reject(() => workbench.Dispatch("executeAction", execute, 0).GetAwaiter().GetResult(), "single-use preview token cannot repeat");
    }

    private static void TestCloseWindow(string folder)
    {
        var marker = Path.Combine(folder, "window.txt");
        var startup = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        startup.ArgumentList.Add("--window");
        startup.ArgumentList.Add(marker);
        using var child = Process.Start(startup) ?? throw new InvalidOperationException("Test window did not start");
        try
        {
            Check(SpinWait.SpinUntil(() => File.Exists(marker) && new FileInfo(marker).Length > 0, 7000), "isolated app window initialized");
            var window = (nint)long.Parse(File.ReadAllText(marker));
            var target = new AppTarget("fixture-window", "Fixture Window", child.Id, child.StartTime.ToUniversalTime().Ticks, window);
            Check(!NativeActions.CanCloseApp(target with { StartTicks = target.StartTicks - 100_000_000 }), "stale process identity rejected");
            Check(NativeActions.CanCloseApp(target), "same-user fixture window is eligible");
            var outcome = NativeActions.CloseApp(target);
            Check(outcome.Status == "success" && child.WaitForExit(7000) && child.ExitCode == 0, "fixture accepts graceful close without force");
        }
        finally
        {
            if (!child.HasExited)
            {
                child.CloseMainWindow();
                if (!child.WaitForExit(2500)) child.Kill();
                child.WaitForExit();
            }
        }
    }

    private static FileTarget Target(string path, string root)
    {
        var item = new FileInfo(path);
        return new FileTarget("fixture", path, root, Path.GetPathRoot(path)![..2], item.Length, item.LastWriteTimeUtc.Ticks, true, false);
    }

    private static void Reject(Action act, string description)
    {
        try { act(); }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            Check(true, description);
            return;
        }
        Check(false, description);
    }

    private static JsonElement Parameters(object value) => JsonSerializer.SerializeToElement(value, Workbench.Json);
    private static JsonElement Serialize(object value) => JsonSerializer.SerializeToElement(value, Workbench.Json);

    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException("FAIL: " + scenario);
        Console.WriteLine("PASS: " + scenario);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newFile, string existingFile, nint security);

    private sealed class TestWindow : Form
    {
        protected override bool ShowWithoutActivation => true;
        public TestWindow(string marker)
        {
            Text = "SystemSpace fixture window";
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Size = new Size(150, 120);
            Opacity = 0;
            Shown += (_, _) => File.WriteAllText(marker, Handle.ToInt64().ToString());
        }
    }
}
