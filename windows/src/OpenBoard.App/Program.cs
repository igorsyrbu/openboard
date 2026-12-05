using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenBoard.Core;

namespace OpenBoard.App;

public static class Program
{
    public static Launch Launch { get; private set; } = null!;

    [STAThread]
    public static int Main(string[] args)
    {
        Launch = Launch.FromEnvironment();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log($"fatal: {e.ExceptionObject}");
        Log("starting");
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(start =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                _ = new App();
            });
        }
        catch (Exception error)
        {
            Log($"fatal: {error}");
            throw;
        }
        return 0;
    }

    public static void Log(string line)
    {
        if (Launch is not { IsTest: true } launch) return;
        try
        {
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(launch.StorePath)!, "app.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch (IOException)
        {
        }
    }
}

public sealed record Launch(string StorePath, string SettingsPath, bool IsTest, bool Seed, string? Assignments)
{
    public static Launch FromEnvironment()
    {
        var testStore = Environment.GetEnvironmentVariable("APP_STORE");
        if (!string.IsNullOrEmpty(testStore))
        {
            var full = Path.GetFullPath(testStore);
            var temp = Path.GetFullPath(Path.GetTempPath());
            if (!full.StartsWith(temp, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"APP_STORE must be in the temp folder ({temp}); test runs never use real data.");
            }
            return new Launch(full, Path.Combine(Path.GetDirectoryName(full)!, "settings.json"), true,
                Environment.GetEnvironmentVariable("APP_SEED") == "1", Environment.GetEnvironmentVariable("APP_SET"));
        }
        var store = ProjectStore.DefaultPath();
        return new Launch(store, Path.Combine(Path.GetDirectoryName(store)!, "settings.json"), false, false, null);
    }

    public AppSettings LoadSettings() => IsTest ? AppSettings.ForTest(SettingsPath, Assignments) : AppSettings.Load(SettingsPath);
}
