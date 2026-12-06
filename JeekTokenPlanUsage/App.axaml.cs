using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using JeekTools;

namespace JeekTokenPlanUsage;

public sealed partial class App : Application
{
    public static TrayApplicationContext? TrayContext { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SystemTheme.Apply(AppSettings.PeekTheme());

            TrayContext = new TrayApplicationContext(desktop);
            desktop.Exit += (_, _) =>
            {
                TrayContext?.Dispose();
                TrayContext = null;
                LogManager.Shutdown();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
