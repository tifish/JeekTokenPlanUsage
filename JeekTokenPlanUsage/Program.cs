using System.Globalization;
using Avalonia;
using JeekTools;
using JeekTools.Update;

namespace JeekTokenPlanUsage;

internal static class Program
{
    public static CultureInfo SystemUiCulture { get; private set; } = CultureInfo.CurrentUICulture;

    [STAThread]
    private static int Main(string[] args)
    {
        if (SelfUpdateApplier.TryHandleApplyUpdate(
                args,
                out var applyExitCode,
                isPayloadFile: AutoUpdate.IsUpdatePayloadFile,
                targetExeName: "JeekTokenPlanUsage.exe"))
        {
            return applyExitCode;
        }

        using var mutex = new Mutex(initiallyOwned: true, AppInstance.MutexName, out var createdNew);
        if (!createdNew)
            return 0;

        AutoUpdate.CleanUp();

        ConfigureLogging();
        McpAdapterInstaller.Start();
        ConfigureProxy();

        SystemUiCulture = CultureInfo.CurrentUICulture;
        ApplyLanguageOverride();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

        GC.KeepAlive(mutex);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void ConfigureLogging()
    {
        LogManager.LogsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JeekTokenPlanUsage",
            "Logs");
        LogManager.ToFile = true;
        LogManager.RollingSizeKB = 1024;
        LogManager.RetainFileLimit = TimeSpan.FromDays(7);
        LogManager.EnableLogging();
    }

    private static void ConfigureProxy()
    {
        AppProxy.ConfigureSystemProxy(HttpClient.DefaultProxy);
        HttpClient.DefaultProxy = AppProxy.Instance;
    }

    private static void ApplyLanguageOverride()
    {
        try
        {
            string lang = AppSettings.PeekLanguage();
            var culture = string.IsNullOrEmpty(lang)
                ? SystemUiCulture
                : CultureInfo.GetCultureInfo(lang);
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
        }
        catch (CultureNotFoundException) { }
    }
}
