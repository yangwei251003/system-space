using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace SystemSpace;

internal static partial class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var args = Environment.GetCommandLineArgs();
        var probePath = args.Length == 3 && args[1] == "--verify-ui" ? args[2] : null;
        using var identity = WindowsIdentity.GetCurrent();
        var instanceKey = probePath is null ? identity.User?.Value : $"probe.{Environment.ProcessId}";
        using var singleInstance = new Mutex(true, @"Local\SystemSpace.余量." + instanceKey, out var first);
        if (!first)
        {
            if (!FocusExisting())
                MessageBox.Show("余量已在此 Windows 会话中运行。", "余量", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var appData = probePath is null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemSpace")
            : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(probePath))!, "SystemSpace-Probe");
        try
        {
            Application.Run(new MainWindow(appData, probePath));
        }
        catch (Exception exception)
        {
            if (probePath is not null)
                File.WriteAllText(probePath, System.Text.Json.JsonSerializer.Serialize(new { error = exception.Message }), Encoding.UTF8);
            else
                MessageBox.Show("余量无法启动。\n\n" + exception.Message, "余量", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static bool FocusExisting()
    {
        using var current = Process.GetCurrentProcess();
        foreach (var process in Process.GetProcessesByName(current.ProcessName))
        {
            using (process)
            {
                if (process.Id == current.Id || process.SessionId != current.SessionId || process.MainWindowHandle == 0)
                    continue;
                if (IsIconic(process.MainWindowHandle)) ShowWindow(process.MainWindowHandle, 9);
                return SetForegroundWindow(process.MainWindowHandle);
            }
        }
        return false;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint window, int command);
}
