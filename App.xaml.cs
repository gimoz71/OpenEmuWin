using System;
using System.Windows;
using OpenEmuWin.Core;
using OpenEmuWin.Services;
using OpenEmuWin.Views;

namespace OpenEmuWin;

public partial class App : Application
{
    public static LibraryService Library { get; private set; } = null!;
    public static CoreManager Cores { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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

        Library = new LibraryService();
        Library.IsPlayerSubprocess = playMode;
        Cores = new CoreManager(Library.BaseDataDir);

        Window startWindow = playMode && !string.IsNullOrEmpty(gameId)
            ? new GamePlayerWindow(gameId, statePath)
            : new MainWindow();
        MainWindow = startWindow;
        startWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Library?.Save();
        base.OnExit(e);
    }
}
