using Microsoft.UI.Xaml;

namespace GoQK.Client;

public partial class App : Application
{
    public static Window? Shell { get; private set; }

    private static readonly string CrashLog = Path.Combine(AppContext.BaseDirectory, "crash.log");

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception, "AppDomain");
        UnhandledException += (_, e) => Write(e.Exception, "Xaml");

        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            Write(ex, "InitializeComponent");
            throw;
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Shell = new MainWindow();
            Shell.Activate();
        }
        catch (Exception ex)
        {
            Write(ex, "OnLaunched");
            throw;
        }
    }

    private static void Write(Exception? ex, string stage)
    {
        try
        {
            File.AppendAllText(CrashLog, $"[{DateTime.Now:HH:mm:ss}] {stage}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }
}
