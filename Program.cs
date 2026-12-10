using Avalonia;
using NulKastDeck.Visuals;

namespace NulKastDeck;

internal sealed class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            if (args.Contains("--generate-icon"))
            {
                string icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "nulkast-deck.ico");
                AppIconGenerator.WriteMultiSizeIcoFile(icoPath);
                string pngPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "nulkast-deck.png");
                File.WriteAllBytes(pngPath, AppIconGenerator.RenderPngFrame(256));
                return;
            }

            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            try
            {
                string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "startup_error.log");
                File.WriteAllText(logPath, ex.ToString());
            }
            catch { }
            Console.Error.WriteLine(ex.ToString());
            Environment.Exit(1);
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions
            {
                RenderingMode = new[] { Win32RenderingMode.Software }
            })
            .LogToTrace();
}
