using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media.Imaging;

namespace OpenEmuWin.Models;

/// <summary>
/// Interactive button definition and position on a console's controller artwork.
/// </summary>
public sealed class ControllerHotspot
{
    public string Button { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public double X { get; set; }
    public double Y { get; set; }
    public bool HasHotspot { get; set; } = true;

    [JsonIgnore]
    public RetroButton RetroButton =>
        Enum.TryParse<RetroButton>(Button, ignoreCase: true, out var b) ? b : RetroButton.B;
}

/// <summary>
/// Logical canvas dimensions and interactive hotspots for a console controller.
/// </summary>
public sealed class ControllerLayout
{
    public double Width { get; set; } = 500;
    public double Height { get; set; } = 500;
    public List<ControllerHotspot> Buttons { get; set; } = [];
}

/// <summary>
/// Loads embedded OpenEmu controller illustrations and hotspot layouts.
/// </summary>
public static class ControllerLayoutStore
{
    private static readonly Lazy<Dictionary<string, ControllerLayout>> Layouts = new(LoadLayouts);

    private static Dictionary<string, ControllerLayout> LoadLayouts()
    {
        var uri = new Uri("pack://application:,,,/OpenEmuWin;component/Assets/ConsoleControllers/layouts.json", UriKind.Absolute);
        var streamInfo = Application.GetResourceStream(uri);
        if (streamInfo == null)
            return new Dictionary<string, ControllerLayout>(StringComparer.OrdinalIgnoreCase);

        using var reader = new StreamReader(streamInfo.Stream);
        string json = reader.ReadToEnd();
        var parsed = JsonSerializer.Deserialize<Dictionary<string, ControllerLayout>>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });

        return parsed != null
            ? new Dictionary<string, ControllerLayout>(parsed, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, ControllerLayout>(StringComparer.OrdinalIgnoreCase);
    }

    public static ControllerLayout GetLayout(string systemId)
    {
        if (Layouts.Value.TryGetValue(systemId, out var layout))
            return layout;

        return CreateFallbackLayout();
    }

    public static BitmapImage? LoadControllerImage(string systemId)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/OpenEmuWin;component/Assets/ConsoleControllers/{systemId}.png", UriKind.Absolute);
            var streamInfo = Application.GetResourceStream(uri);
            if (streamInfo == null)
                return null;

            using var stream = streamInfo.Stream;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static ControllerLayout CreateFallbackLayout() => new()
    {
        Width = 420,
        Height = 220,
        Buttons =
        [
            new ControllerHotspot { Button = "Up", Label = "Su (D-Pad)", X = 96, Y = 82 },
            new ControllerHotspot { Button = "Down", Label = "Giù (D-Pad)", X = 96, Y = 142 },
            new ControllerHotspot { Button = "Left", Label = "Sinistra (D-Pad)", X = 66, Y = 112 },
            new ControllerHotspot { Button = "Right", Label = "Destra (D-Pad)", X = 126, Y = 112 },
            new ControllerHotspot { Button = "B", Label = "Pulsante B", X = 324, Y = 142 },
            new ControllerHotspot { Button = "A", Label = "Pulsante A", X = 354, Y = 112 },
            new ControllerHotspot { Button = "Y", Label = "Pulsante Y", X = 294, Y = 112 },
            new ControllerHotspot { Button = "X", Label = "Pulsante X", X = 324, Y = 82 },
            new ControllerHotspot { Button = "L", Label = "Dorsale L", X = 96, Y = 22 },
            new ControllerHotspot { Button = "R", Label = "Dorsale R", X = 324, Y = 22 },
            new ControllerHotspot { Button = "Select", Label = "Select", X = 180, Y = 132 },
            new ControllerHotspot { Button = "Start", Label = "Start", X = 236, Y = 132 }
        ]
    };
}
