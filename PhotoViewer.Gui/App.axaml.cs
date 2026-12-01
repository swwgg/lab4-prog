using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace PhotoViewer.Gui;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string statePath = desktop.Args is { Length: > 0 } && !string.IsNullOrWhiteSpace(desktop.Args[0])
                ? desktop.Args[0]
                : "state.json";
            desktop.MainWindow = new MainWindow(statePath);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
