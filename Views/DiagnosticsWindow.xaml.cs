using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenEmuWin.Services;

namespace OpenEmuWin.Views;

public partial class DiagnosticsWindow : Window
{
    public DiagnosticsWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RunCheckAsync();
    }

    private async System.Threading.Tasks.Task RunCheckAsync()
    {
        RerunBtn.IsEnabled = false;
        SummaryText.Text = "Analisi BIOS, romset Arcade e file ROM in corso...";
        ItemsPanel.Children.Clear();

        var report = await LibraryDiagnosticsService.RunAsync(App.Library, App.Cores);

        SummaryText.Text =
            $"BIOS OK: {report.BiosOkCount}   •   BIOS mancanti: {report.BiosMissingCount}   •   " +
            $"Arcade verificati: {report.ArcadeGamesChecked} (problemi: {report.ArcadeIssuesCount})   •   " +
            $"ROM mancanti: {report.MissingRomCount}";

        foreach (var item in report.Items)
        {
            var (badgeColor, icon) = item.Severity switch
            {
                DiagnosticSeverity.Ok => (Color.FromRgb(76, 195, 138), "✓"),
                DiagnosticSeverity.Warning => (Color.FromRgb(245, 197, 66), "⚠"),
                _ => (Color.FromRgb(255, 92, 92), "✕")
            };

            var row = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 30, 36)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(44, 47, 55)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(4, 4, 4, 4)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var iconTxt = new TextBlock
            {
                Text = icon,
                Foreground = new SolidColorBrush(badgeColor),
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetColumn(iconTxt, 0);
            grid.Children.Add(iconTxt);

            var stack = new StackPanel();
            var topLine = new StackPanel { Orientation = Orientation.Horizontal };
            topLine.Children.Add(new TextBlock
            {
                Text = $"[{item.Category}]  ",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(badgeColor)
            });
            topLine.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold
            });
            stack.Children.Add(topLine);
            stack.Children.Add(new TextBlock
            {
                Text = item.Detail,
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });
            Grid.SetColumn(stack, 1);
            grid.Children.Add(stack);

            row.Child = grid;
            ItemsPanel.Children.Add(row);
        }

        RerunBtn.IsEnabled = true;
    }

    private void OpenBios_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(App.Library.SystemBiosDir);
        Process.Start(new ProcessStartInfo("explorer.exe", App.Library.SystemBiosDir) { UseShellExecute = true });
    }

    private async void Rerun_Click(object sender, RoutedEventArgs e) => await RunCheckAsync();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
