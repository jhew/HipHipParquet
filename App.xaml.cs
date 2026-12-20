using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using HipHipParquet.Services;
using HipHipParquet.Views;

namespace HipHipParquet;

public partial class App : Application
{
    private IHost _host;
    public IServiceProvider Services => _host.Services;
    public new static App Current => (App)Application.Current;

    public App()
    {
        // Add global exception handling
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        Startup += OnStartup;

        try
        {
            // Setup DI
            _host = Host.CreateDefaultBuilder()
                .ConfigureServices((context, services) =>
                {
                    // Note: ParquetService is created per-load in MainWindow and is not a singleton.
                    services.AddSingleton<QualityScoreService>();
                    services.AddSingleton<NarrativeService>();
                    services.AddSingleton<ReportService>();
                    services.AddSingleton<MarkdownService>();
                    services.AddSingleton<ThemeService>();
                    services.AddSingleton<ZoomService>();
                })
                .Build();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"App setup error: {ex}");
            _host = Host.CreateDefaultBuilder().Build();
        }
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        ShowErrorDialog($"{UserFacingError.Describe(e.Exception)}\n\nClick OK to continue.",
            "Application Error", MessageBoxImage.Warning);
        e.Handled = true; // Prevent app crash
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception;
        ShowErrorDialog($"A fatal error occurred.\n\n{UserFacingError.Describe(ex)}",
            "Fatal Error", MessageBoxImage.Error);
    }


    /// <summary>
    /// Shows an error owned by the main window where possible, so it centres on the app
    /// instead of appearing behind it. Falls back to an unowned dialog during startup and
    /// on background threads, where no window can safely be reached.
    /// </summary>
    private static void ShowErrorDialog(string message, string caption, MessageBoxImage icon)
    {
        Window? owner = null;
        try
        {
            var app = Application.Current;
            if (app != null && app.Dispatcher.CheckAccess())
                owner = app.MainWindow;
        }
        catch
        {
            // No reachable window yet; fall through to an unowned dialog.
        }

        if (owner is { IsLoaded: true })
            MessageBox.Show(owner, message, caption, MessageBoxButton.OK, icon);
        else
            MessageBox.Show(message, caption, MessageBoxButton.OK, icon);
    }
    private void OnStartup(object sender, StartupEventArgs e)
    {
        try
        {
            // Apply the persisted theme before any window exists so every
            // control picks up the right brushes on first render.
            (Services.GetService(typeof(ThemeService)) as ThemeService)?.Initialize();

            // A markdown file launched from the shell opens in the Markdown Helper on its own.
            // Spinning up the full workspace just to read a document is wasted work; the helper
            // has a button to open the main window when it is wanted.
            if (e.Args.Length > 0 && TryGetStartupMarkdownPath(e.Args[0]) is { } markdownPath)
            {
                ShowStandaloneMarkdownHelper(markdownPath);
                return;
            }

            // Create the main window
            var mainWindow = new MainWindow();
            
            // Check if a file path was passed as a command-line argument
            if (e.Args.Length > 0)
            {
                var arg0 = e.Args[0];
                if (string.Equals(arg0, "--compare-with-last", StringComparison.OrdinalIgnoreCase))
                {
                    _ = mainWindow.QueueStartupCommandAsync("compare-with-last");
                }
                else if (string.Equals(arg0, "--open-latest-report", StringComparison.OrdinalIgnoreCase))
                {
                    TryOpenLatestReport();
                }
                else if (!string.Equals(arg0, "--restore-workspace", StringComparison.OrdinalIgnoreCase))
                {
                    var filePath = System.IO.Path.GetFullPath(arg0);
                    if (System.IO.File.Exists(filePath))
                        _ = mainWindow.LoadFileFromCommandLineAsync(filePath);
                }
            }
            
            // Show the window
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            ShowErrorDialog($"Hip Hip Parquet could not start.\n\n{UserFacingError.Describe(ex)}", "Startup Error", MessageBoxImage.Error);
        }
    }

    private static string? TryGetStartupMarkdownPath(string arg)
    {
        if (arg.StartsWith("--", StringComparison.Ordinal))
            return null;

        try
        {
            var path = System.IO.Path.GetFullPath(arg);
            return Views.MainWindow.IsMarkdownPath(path) && System.IO.File.Exists(path) ? path : null;
        }
        catch
        {
            return null;
        }
    }

    private void ShowStandaloneMarkdownHelper(string filePath)
    {
        var markdownService = Services.GetService(typeof(MarkdownService)) as MarkdownService ?? new MarkdownService();
        var markdownWindow = new MarkdownEditorWindow(markdownService, new WorkspaceService());
        markdownWindow.ConfigureAsStandalone();
        markdownWindow.OpenMainWindowRequested += (_, _) => OpenMainWindowFrom(markdownWindow);

        // Queued until the window loads, so it lands after the persisted draft is restored.
        _ = markdownWindow.OpenFileAsync(filePath);
        markdownWindow.Show();
    }

    private void OpenMainWindowFrom(MarkdownEditorWindow markdownWindow)
    {
        var mainWindow = new MainWindow();
        mainWindow.AdoptMarkdownWindow(markdownWindow);
        MainWindow = mainWindow;
        mainWindow.Show();
        mainWindow.Activate();
    }

    private static void TryOpenLatestReport()
    {
        try
        {
            var pointerPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HipHipParquet",
                "latest-report.txt");

            if (!System.IO.File.Exists(pointerPath))
                return;

            var reportPath = System.IO.File.ReadAllText(pointerPath).Trim();

            // The pointer is only ever written with an exported HTML report. Shell-executing
            // anything else it might name (an .exe, a .lnk) is not this command's job.
            var extension = System.IO.Path.GetExtension(reportPath);
            var isHtmlReport = extension.Equals(".html", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase);

            if (isHtmlReport && System.IO.File.Exists(reportPath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = reportPath,
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            // Ignore quick-action launch failures.
        }
    }
}
