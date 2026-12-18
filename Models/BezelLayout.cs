namespace OpenEmuWin.Models;

public enum BezelKind
{
    /// <summary>
    /// Full-frame overlay stretched directly over the active game image (e.g., Vectrex screen films).
    /// </summary>
    ScreenFilm,

    /// <summary>
    /// Outer cabinet/TV/device bezel with an inner transparent window where the game viewport is placed.
    /// </summary>
    CabinetBezel
}

public readonly record struct NormalizedRect(double X, double Y, double Width, double Height)
{
    public static NormalizedRect Full => new(0.0, 0.0, 1.0, 1.0);

    public bool IsValid =>
        Width > 0.05 && Height > 0.05 &&
        X >= 0.0 && Y >= 0.0 &&
        X + Width <= 1.001 && Y + Height <= 1.001;

    public double GetPixelAspect(int bezelWidth, int bezelHeight)
    {
        if (bezelWidth <= 0 || bezelHeight <= 0 || Height <= 0)
            return 4.0 / 3.0;
        return (Width * bezelWidth) / (Height * bezelHeight);
    }
}

public sealed record BezelLayout(
    string ImagePath,
    int ImageWidth,
    int ImageHeight,
    BezelKind Kind,
    NormalizedRect ScreenRect,
    string? SourceName = null)
{
    public double BezelAspectRatio => ImageHeight > 0 ? (double)ImageWidth / ImageHeight : 16.0 / 9.0;
    public double ScreenAspectRatio => ScreenRect.GetPixelAspect(ImageWidth, ImageHeight);
    public bool IsVerticalScreen => ScreenAspectRatio < 0.95;
}
