using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FormsApplication = System.Windows.Forms.Application;
using FormsTimer = System.Windows.Forms.Timer;

namespace Xltl.Agent;

/// <summary>
/// Notification-area icon with read-only server status, a console toggle and About.
/// Runs its own STA message loop so it never blocks Kestrel; a failure here must not take the server down.
/// </summary>
public sealed class TrayIcon(AgentStatus status, ILogger<TrayIcon> log) : IHostedService
{
    public const string Name = "xltl-agent";
    private static readonly string Version =
        typeof(TrayIcon).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(TrayIcon).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    private Thread? _thread;
    private ApplicationContext? _context;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "xltl-tray" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        // ExitThread disposes the icon (via the context's form-less shutdown) so no ghost icon is left behind.
        var ctx = _context;
        if (ctx is not null) _uiSync?.Post(_ => ctx.ExitThread(), null);
        _thread?.Join(TimeSpan.FromSeconds(2));
        return Task.CompletedTask;
    }

    private SynchronizationContext? _uiSync;

    private void Run()
    {
        try
        {
            FormsApplication.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            FormsApplication.EnableVisualStyles();
            FormsApplication.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            FormsApplication.ThreadException += (_, e) => log.LogError(e.Exception, "Tray UI error");

            var icons = new Dictionary<AgentState, Icon>
            {
                [AgentState.Starting] = Dot(Color.Goldenrod),
                [AgentState.Listening] = Dot(Color.SeaGreen),
                [AgentState.Stopping] = Dot(Color.Gray),
                [AgentState.Error] = Dot(Color.Firebrick),
            };

            var consoleItem = new ToolStripMenuItem("Show console") { Enabled = ConsoleWindow.Exists };
            consoleItem.Click += (_, _) => ConsoleWindow.SetVisible(!ConsoleWindow.Visible);
            var aboutItem = new ToolStripMenuItem("About xltl-agent…");
            aboutItem.Click += (_, _) => ShowAbout();
            var statusItem = new ToolStripMenuItem { Enabled = false };

            var menu = new ContextMenuStrip();
            menu.Items.AddRange([statusItem, new ToolStripSeparator(), consoleItem, aboutItem]);
            menu.Opening += (_, _) =>
            {
                statusItem.Text = StatusLine();
                consoleItem.Text = ConsoleWindow.Visible ? "Hide console" : "Show console";
            };

            using var notify = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
            notify.DoubleClick += (_, _) => ConsoleWindow.SetVisible(!ConsoleWindow.Visible);

            void Refresh()
            {
                notify.Icon = icons[status.State];
                notify.Text = Truncate($"{Name} :{status.Port}\n{StatusLine()}", 127);
            }
            Refresh();
            using var timer = new FormsTimer { Interval = 1000 };
            timer.Tick += (_, _) => Refresh();
            timer.Start();

            _context = new ApplicationContext();
            _uiSync = SynchronizationContext.Current;
            FormsApplication.Run(_context);
            notify.Visible = false;
        }
        catch (Exception e)
        {
            log.LogError(e, "Tray icon failed; the agent keeps serving without it.");
        }
    }

    private string StatusLine()
    {
        var s = status.State switch
        {
            AgentState.Error => $"Error: {status.Error}",
            var st => st.ToString(),
        };
        s += $" · {status.Calls} calls";
        if (status.LastCallUtc is { } last) s += $" · last {Ago(DateTime.UtcNow - last)} ago";
        if (status.Rejected > 0) s += $" · {status.Rejected} rejected";
        return s;
    }

    private void ShowAbout()
    {
        var text = $"""
            xltl-agent {Version}

            Port: {status.Port} (h2c, token-gated)
            PID: {Environment.ProcessId}
            Started: {status.StartedUtc.ToLocalTime():G}
            Artifacts: {status.ArtifactsDir}
            Runtime: {RuntimeInformation.FrameworkDescription}

            https://github.com/josuave/xltl
            """;
        MessageBox.Show(text, "About xltl-agent", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static string Ago(TimeSpan t) =>
        t.TotalSeconds < 60 ? $"{(int)t.TotalSeconds}s" : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes}m" : $"{(int)t.TotalHours}h";

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    /// <summary>A filled status dot, drawn at runtime so the exe needs no .ico resources.</summary>
    private static Icon Dot(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(color);
            using var edge = new Pen(Color.White, 2.5f);
            g.FillEllipse(fill, 3, 3, 26, 26);
            g.DrawEllipse(edge, 3, 3, 26, 26);
        }
        var h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);
}
