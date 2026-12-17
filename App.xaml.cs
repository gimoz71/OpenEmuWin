using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OpenEmuWin.Core;
using OpenEmuWin.Services;
using OpenEmuWin.Views;

namespace OpenEmuWin;

public partial class App : Application
{
    public static LibraryService Library { get; private set; } = null!;
    public static CoreManager Cores { get; private set; } = null!;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;

    protected override void OnStartup(StartupEventArgs e)
    {
        bool playMode = false;
        string? gameId = null;
        string? statePath = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            if (string.Equals(e.Args[i], "--play", StringComparison.OrdinalIgnoreCase))
                playMode = true;
            else if (string.Equals(e.Args[i], "--game-id", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
                gameId = e.Args[++i];
            else if (string.Equals(e.Args[i], "--state", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
                statePath = e.Args[++i];
        }

        // Show native Win32 layered SplashScreen immediately before Library.Load() & MainWindow XAML init
        SplashScreen? splash = null;
        if (!playMode)
        {
            try
            {
                splash = new SplashScreen("Assets/Splash.png");
                splash.Show(autoClose: false, topMost: true);
            }
            catch { splash = null; }
        }

        base.OnStartup(e);

        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) => { if (s is Window w) ApplyDarkTitleBar(w); }));

        try
        {
            Library = new LibraryService();
            Library.IsPlayerSubprocess = playMode;
            if (!playMode)
                Library.MigrateLegacyDataLayout();
            Cores = new CoreManager(Library.BaseDataDir);

            Window startWindow = playMode && !string.IsNullOrEmpty(gameId)
                ? new GamePlayerWindow(gameId, statePath)
                : new MainWindow();
            MainWindow = startWindow;

            if (splash != null)
            {
                var capturedSplash = splash;
                startWindow.ContentRendered += (_, _) =>
                {
                    try { capturedSplash.Close(TimeSpan.FromMilliseconds(220)); } catch { }
                };
            }

            startWindow.Show();
        }
        catch
        {
            try { splash?.Close(TimeSpan.Zero); } catch { }
            throw;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Library?.Save();
        base.OnExit(e);
    }

    private static void ApplyDarkTitleBar(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = 1;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref dark, sizeof(int));

            // Windows 11+: match native caption bar & text to OpenEmuWin dark toolbar (#222428 / #ECEEF2)
            int captionColor = 0x00282422; // COLORREF 0x00BBGGRR
            int textColor = 0x00F2EEEC;
            int borderColor = 0x0036302E;
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref textColor, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
        }
        catch { }
    }
}
