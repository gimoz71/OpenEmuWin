using System;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenEmuWin.Models;

namespace OpenEmuWin.Shaders;

/// <summary>
/// WPF GPU PixelShader effect wrapping compiled Direct3D ps_3_0 shaders for retro displays.
/// </summary>
public class RetroShaderEffect : ShaderEffect
{
    private static readonly ConcurrentDictionary<string, PixelShader> _shaderCache = new();

    /// <summary>
    /// Frozen 1x1 black ImageBrush used as a valid default for secondary ShaderEffect samplers (s1).
    /// WPF rejects SolidColorBrush (e.g. Brushes.Black) on RegisterPixelShaderSamplerProperty with ArgumentException.
    /// </summary>
    public static readonly ImageBrush EmptyBackdropBrush = CreateEmptyBackdropBrush();

    private static ImageBrush CreateEmptyBackdropBrush()
    {
        var bmp = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, 0, 255 }, 4);
        bmp.Freeze();
        var brush = new ImageBrush(bmp) { Stretch = Stretch.Fill };
        brush.Freeze();
        return brush;
    }

    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(RetroShaderEffect), 0);

    public static readonly DependencyProperty BackdropProperty =
        RegisterPixelShaderSamplerProperty("Backdrop", typeof(RetroShaderEffect), 1, SamplingMode.Bilinear);

    public static readonly DependencyProperty SourceSizeProperty =
        DependencyProperty.Register(nameof(SourceSize), typeof(Point), typeof(RetroShaderEffect),
            new UIPropertyMetadata(new Point(256, 224), PixelShaderConstantCallback(0)));

    public static readonly DependencyProperty OutputSizeProperty =
        DependencyProperty.Register(nameof(OutputSize), typeof(Point), typeof(RetroShaderEffect),
            new UIPropertyMetadata(new Point(800, 600), PixelShaderConstantCallback(1)));

    public static readonly DependencyProperty TintColorProperty =
        DependencyProperty.Register(nameof(TintColor), typeof(Color), typeof(RetroShaderEffect),
            new UIPropertyMetadata(Colors.White, PixelShaderConstantCallback(2)));

    public static readonly DependencyProperty VectorParamsProperty =
        DependencyProperty.Register(nameof(BeamSettings), typeof(Point3D), typeof(RetroShaderEffect),
            new UIPropertyMetadata(new Point3D(1.0, 1.0, 0.22), PixelShaderConstantCallback(3)));

    public static readonly DependencyProperty FlickerPhaseProperty =
        DependencyProperty.Register(nameof(FlickerPhase), typeof(double), typeof(RetroShaderEffect),
            new UIPropertyMetadata(0.0, PixelShaderConstantCallback(4)));

    public static readonly DependencyProperty OverlayParamsProperty =
        DependencyProperty.Register(nameof(OverlayParams), typeof(Point), typeof(RetroShaderEffect),
            new UIPropertyMetadata(new Point(0, 0), PixelShaderConstantCallback(5)));

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    public Brush? Backdrop
    {
        get => (Brush?)GetValue(BackdropProperty);
        set => SetValue(BackdropProperty, value);
    }

    public Point SourceSize
    {
        get => (Point)GetValue(SourceSizeProperty);
        set => SetValue(SourceSizeProperty, value);
    }

    public Point OutputSize
    {
        get => (Point)GetValue(OutputSizeProperty);
        set => SetValue(OutputSizeProperty, value);
    }

    public Color TintColor
    {
        get => (Color)GetValue(TintColorProperty);
        set => SetValue(TintColorProperty, value);
    }

    public Point3D BeamSettings
    {
        get => (Point3D)GetValue(VectorParamsProperty);
        set => SetValue(VectorParamsProperty, value);
    }

    public double FlickerPhase
    {
        get => (double)GetValue(FlickerPhaseProperty);
        set => SetValue(FlickerPhaseProperty, value);
    }

    public Point OverlayParams
    {
        get => (Point)GetValue(OverlayParamsProperty);
        set => SetValue(OverlayParamsProperty, value);
    }

    public RetroShaderEffect(string shaderFileName)
    {
        PixelShader = _shaderCache.GetOrAdd(shaderFileName, name =>
        {
            var ps = new PixelShader
            {
                UriSource = new Uri($"pack://application:,,,/OpenEmuWin;component/Shaders/{name}.ps", UriKind.Absolute)
            };
            ps.Freeze();
            return ps;
        });

        UpdateShaderValue(InputProperty);
        if (string.Equals(shaderFileName, "VectorCrt", StringComparison.OrdinalIgnoreCase))
        {
            Backdrop = EmptyBackdropBrush;
            UpdateShaderValue(BackdropProperty);
            UpdateShaderValue(OverlayParamsProperty);
        }
        else if (string.Equals(shaderFileName, "CrtLottes", StringComparison.OrdinalIgnoreCase))
        {
            UpdateShaderValue(OverlayParamsProperty);
        }
        UpdateShaderValue(SourceSizeProperty);
        UpdateShaderValue(OutputSizeProperty);
        UpdateShaderValue(TintColorProperty);
        UpdateShaderValue(VectorParamsProperty);
        UpdateShaderValue(FlickerPhaseProperty);
    }

    public static RetroShaderEffect? CreateForMode(VideoFilterMode mode) => mode switch
    {
        VideoFilterMode.SmoothBilinear => new RetroShaderEffect("SharpBilinear"),
        VideoFilterMode.Bicubic => new RetroShaderEffect("Bicubic"),
        VideoFilterMode.CrtScanlines => new RetroShaderEffect("CrtLottes"),
        VideoFilterMode.CrtArcade => new RetroShaderEffect("CrtArcade"),
        VideoFilterMode.LcdGrid => new RetroShaderEffect("LcdHandheld"),
        VideoFilterMode.LedVisor => new RetroShaderEffect("LedVisor"),
        VideoFilterMode.CrtRfAntenna => new RetroShaderEffect("CrtRfAntenna"),
        _ => null
    };

    public static RetroShaderEffect? CreateForVector(
        VectorDisplayStyle style,
        double beamWidth = 1.0,
        double glow = 1.0,
        double flicker = 0.22,
        double phase = 0.0)
    {
        var beam = new Point3D(
            Math.Clamp(beamWidth, 0.35, 2.50),
            Math.Clamp(glow, 0.0, 2.0),
            Math.Clamp(flicker, 0.0, 1.0));

        return style switch
        {
            VectorDisplayStyle.VectorCrtColor => new RetroShaderEffect("VectorCrt") { TintColor = Color.FromArgb(255, 255, 255, 255), BeamSettings = beam, FlickerPhase = phase },
            VectorDisplayStyle.VectorCrtP4 => new RetroShaderEffect("VectorCrt") { TintColor = Color.FromArgb(0, 204, 235, 255), BeamSettings = beam, FlickerPhase = phase },
            VectorDisplayStyle.VectorCrtGreen => new RetroShaderEffect("VectorCrt") { TintColor = Color.FromArgb(0, 56, 255, 118), BeamSettings = beam, FlickerPhase = phase },
            VectorDisplayStyle.VectorCrtAmber => new RetroShaderEffect("VectorCrt") { TintColor = Color.FromArgb(0, 255, 178, 52), BeamSettings = beam, FlickerPhase = phase },
            _ => null
        };
    }
}
