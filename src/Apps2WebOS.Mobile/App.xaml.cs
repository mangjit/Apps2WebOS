namespace Apps2WebOS.Mobile;

public partial class App : Application
{
    private readonly AppShell _shell;

    public App(AppShell shell)
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Dark;
        _shell = shell;

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            TryWriteCrashLog(e.ExceptionObject?.ToString() ?? "Unknown unhandled exception");
        TaskScheduler.UnobservedTaskException += (_, e) =>
            TryWriteCrashLog(e.Exception.ToString());
    }

    protected override Window CreateWindow(IActivationState? activationState) => new(_shell);

    private static void TryWriteCrashLog(string text)
    {
        try
        {
            var path = Path.Combine(FileSystem.AppDataDirectory, "last-crash.txt");
            File.WriteAllText(path, $"{DateTimeOffset.UtcNow:O}\n{text}\n");
        }
        catch { }
    }
}
