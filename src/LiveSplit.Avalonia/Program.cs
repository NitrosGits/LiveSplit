using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace LiveSplit.Avalonia;

internal static class Program
{
    [System.STAThread]
    public static int Main(string[] args)
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class App : Application
{
    public override void Initialize()
    {
        Name = "LiveSplit";
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;

        // The macOS application menu otherwise offers "About Avalonia".
        var about = new NativeMenuItem("About LiveSplit");
        about.Click += (s, e) =>
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow window })
            {
                window.ShowAbout();
            }
        };
        NativeMenu.SetMenu(this, new NativeMenu { about });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(desktop.Args is { Length: > 0 } args ? args[0] : null);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
