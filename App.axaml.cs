using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using NulKastDeck.Visuals;

namespace NulKastDeck;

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
            var win = new MainWindow();
            try
            {
                win.Icon = AppIconGenerator.CreateWindowIcon();
            }
            catch { }
            desktop.MainWindow = win;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
