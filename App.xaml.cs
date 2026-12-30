using System.Reflection;
using System.Windows;

namespace SparkDesk;

public partial class App : Application
{
    public static string DisplayVersion { get; } =
        "v" + typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length >= 2 && e.Args[0] == "--render-ui")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RenderUiForQaAsync(e.Args[1]);
            return;
        }
        var window = new MainWindow(e.Args);
        MainWindow = window;
        window.Show();
    }

    private async Task RenderUiForQaAsync(string outputPath)
    {
        MainWindow? window = null;
        try
        {
            var dataDir = Environment.GetEnvironmentVariable("SPARKDESK_QA_DATA_DIR");
            var args = new List<string>();
            if (!string.IsNullOrWhiteSpace(dataDir)) { args.Add("--data-dir"); args.Add(dataDir); }
            window = new MainWindow(args.ToArray())
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -30000,
                Top = -30000,
                Width = 1440,
                Height = 920
            };
            window.Show();
            var qaPage = Environment.GetEnvironmentVariable("SPARKDESK_QA_PAGE");
            if (!string.IsNullOrWhiteSpace(qaPage)) window.SelectPage(qaPage);
            await Task.Delay(1400);
            window.UpdateLayout();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);
            var content = (FrameworkElement)window.Content;
            var width = Math.Max(1, (int)Math.Ceiling(content.ActualWidth));
            var height = Math.Max(1, (int)Math.Ceiling(content.ActualHeight));
            var foreground = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            foreground.Render(content);
            var visual = new System.Windows.Media.DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var backdrop = new System.Windows.Media.LinearGradientBrush(
                    System.Windows.Media.Color.FromRgb(241, 235, 229),
                    System.Windows.Media.Color.FromRgb(230, 222, 214), new Point(0, 0), new Point(1, 1));
                dc.DrawRectangle(backdrop, null, new Rect(0, 0, width, height));
                dc.DrawImage(foreground, new Rect(0, 0, width, height));
            }
            var final = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            final.Render(visual);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(final));
            using (var stream = System.IO.File.Create(outputPath)) encoder.Save(stream);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            try { window?.Close(); } catch { }
            Shutdown(1);
        }
    }
}
