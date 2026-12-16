using System.Runtime.InteropServices;

namespace Xltl.Agent;

/// <summary>Shows or hides the agent's own console window (conhost; the sandbox has no Windows Terminal).</summary>
public static class ConsoleWindow
{
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;

    public static bool Exists => GetConsoleWindow() != 0;

    public static bool Visible => GetConsoleWindow() is var h && h != 0 && IsWindowVisible(h);

    public static void SetVisible(bool visible)
    {
        var h = GetConsoleWindow();
        if (h != 0) ShowWindow(h, visible ? SW_SHOW : SW_HIDE);
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetConsoleWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);
}
