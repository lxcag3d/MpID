using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;

namespace MpID;

public partial class App : Application
{
    private Window? _window;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _window = new MainWindow();
            _window.Activate();
        }
        catch (Exception ex)
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MpID");
            Directory.CreateDirectory(directory);
            var logPath = Path.Combine(directory, "startup-error.txt");
            var details = new System.Text.StringBuilder();
            details.AppendLine("MpID startup failure");
            details.AppendLine($"Time: {DateTimeOffset.Now:O}");
            details.AppendLine($"OS: {Environment.OSVersion}");
            details.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}");
            details.AppendLine($"App: {typeof(App).Assembly.GetName().Version}");
            details.AppendLine($"HRESULT: 0x{ex.HResult:X8}");
            details.AppendLine();
            details.AppendLine(ex.ToString());

            if (ex.Data.Count > 0)
            {
                details.AppendLine();
                details.AppendLine("Exception data:");
                foreach (System.Collections.DictionaryEntry item in ex.Data)
                    details.AppendLine($"{item.Key}: {item.Value}");
            }

            File.WriteAllText(logPath, details.ToString());
            MessageBoxW(0, $"MpID konnte nicht gestartet werden.\n\n{ex.Message}\nHRESULT: 0x{ex.HResult:X8}\n\nDiagnose: {logPath}", "MpID – Startfehler", 0x10);
        }
    }
}