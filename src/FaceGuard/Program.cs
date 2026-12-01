using FaceGuard.UI;

namespace FaceGuard;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        using var singleInstance = new Mutex(initiallyOwned: true, "FaceGuard_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "FaceGuard is already running. Check the Windows system tray.",
                "FaceGuard",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        bool startMinimized = args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        Application.Run(new MainForm(startMinimized));
    }
}
