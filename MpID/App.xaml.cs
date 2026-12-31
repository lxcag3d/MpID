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
            var directory = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MpID");
            System.IO.Directory.CreateDirectory(directory);
            var logPath = System.IO.Path.Combine(directory, "startup-error.txt");
            System.IO.File.WriteAllText(logPath, ex.ToString());
            MessageBoxW(0, $"MpID konnte nicht gestartet werden.\n\nFehlerdetails wurden gespeichert unter:\n{logPath}\n\n{ex.GetType().FullName}: {ex.Message}", "MpID – Startfehler", 0x10);
        }
    }
}
