using System.Runtime.InteropServices;
using Avalonia;
using NSF2NES.Cli;

namespace NSF2NES.Gui;

/// <summary>Single entry point: no arguments opens the window, anything else runs the CLI.</summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        bool ownConsole = OpenConsole();
        int exitCode = CliApp.Run(args);

        // Files dropped onto the exe: keep the new window open to read the log.
        if (ownConsole)
        {
            Console.WriteLine("Press any key to continue...");
            Console.ReadKey(intercept: true);
        }

        return exitCode;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();

    // The exe is a GUI app (no console flash on double-click), so Windows gives
    // it no console. Borrow the terminal's one, or create one if there is neither
    // a terminal nor redirected output. Returns true if a window was created.
    // Must run before the first use of Console.
    private static bool OpenConsole()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        // stdin, stdout, stderr that already lead somewhere (> file, | pipe).
        // AttachConsole may replace them, so they are put back afterwards.
        const int parentProcess = -1, unknownFileType = 0;
        var redirected = new[] { -10, -11, -12 }
            .Select(id => (Id: id, Handle: GetStdHandle(id)))
            .Where(std => GetFileType(std.Handle) != unknownFileType)
            .ToArray();

        bool ownConsole = !AttachConsole(parentProcess) && redirected.Length == 0 && AllocConsole();
        foreach ((int id, nint handle) in redirected)
        {
            SetStdHandle(id, handle);
        }

        return ownConsole;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int id);

    [DllImport("kernel32.dll")]
    private static extern bool SetStdHandle(int id, nint handle);

    [DllImport("kernel32.dll")]
    private static extern int GetFileType(nint handle);

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll")]
    private static extern bool AllocConsole();
}
