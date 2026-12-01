using System.Windows;
using OpenEmuWin.Core;
using OpenEmuWin.Services;

namespace OpenEmuWin;

public partial class App : Application
{
    public static LibraryService Library { get; private set; } = null!;
    public static CoreManager Cores { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        Library = new LibraryService();
        Cores = new CoreManager(Library.BaseDataDir);
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Library?.Save();
        base.OnExit(e);
    }
}
