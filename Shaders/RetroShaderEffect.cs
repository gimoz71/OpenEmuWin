using System;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using OpenEmuWin.Models;

namespace OpenEmuWin.Shaders;

/// <summary>
/// WPF GPU PixelShader effect wrapping compiled Direct3D ps_3_0 shaders for retro displays.
/// </summary>
public class RetroShaderEffect : ShaderEffect
{
    private static readonly ConcurrentDictionary<string, PixelShader> _shaderCache = new();

    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(RetroShaderEffect), 0);

    public static readonly DependencyProperty SourceSizeProperty =
        DependencyProperty.Register(nameof(SourceSize), typeof(Point), typeof(RetroShaderEffect),
            new UIPropertyMetadata(new Point(256, 224), PixelShaderConstantCallback(0)));

    public static readonly DependencyProperty OutputSizeProperty =
        DependencyProperty.Register(nameof(OutputSize), typeof(Point), typeof(RetroShaderEffect),
            new UIPropertyMetadata(new Point(800, 600), PixelShaderConstantCallback(1)));

    public static readonly DependencyProperty TintColorProperty =
        DependencyProperty.Register(nameof(TintColor), typeof(Color), typeof(RetroShaderEffect),
            new UIPropertyMetadata(Colors.White, PixelShaderConstantCallback(2)));

    public Brush Input
    {
        get => (Brush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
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
        UpdateShaderValue(SourceSizeProperty);
        UpdateShaderValue(OutputSizeProperty);
        UpdateShaderValue(TintColorProperty);
    }

    public static RetroShaderEffect? CreateForMode(VideoFilterMode mode) => mode switch
    {
        VideoFilterMode.SmoothBilinear => new RetroShaderEffect("SharpBilinear"),
        VideoFilterMode.CrtScanlines => new RetroShaderEffect("CrtLottes"),
        VideoFilterMode.CrtArcade => new RetroShaderEffect("CrtArcade"),
        VideoFilterMode.LcdGrid => new RetroShaderEffect("LcdHandheld"),
        _ => null
    };

    public static RetroShaderEffect? CreateForVector(VectorDisplayStyle style) => style switch
    {
        VectorDisplayStyle.VectorCrtP4 => new RetroShaderEffect("VectorCrt") { TintColor = Color.FromRgb(204, 235, 255) },
        VectorDisplayStyle.VectorCrtGreen => new RetroShaderEffect("VectorCrt") { TintColor = Color.FromRgb(56, 255, 118) },
        VectorDisplayStyle.VectorCrtAmber => new RetroShaderEffect("VectorCrt") { TintColor = Color.FromRgb(255, 178, 52) },
        _ => null
    };
}
