using System.Windows.Media;
using System.Windows.Media.Imaging;
using IrisAura.Island.Providers.Media;

namespace IrisAura.Island.Views;

/// <summary>
/// Dominant colour of an image (album art §8.6.1, app icons ADR 0015): a 16 × 16 downscale averaged without near-black,
/// near-white and transparent pixels, brightened to stay readable on the dark glass (<see cref="AlbumTint"/>).
/// </summary>
public static class ImageTint
{
    /// <summary>The tint colour, or <see langword="null"/> when the image has no usable pixels (any thread).</summary>
    public static Color? ColorFrom(byte[]? bytes)
    {
        if (bytes is not { Length: > 0 } || AppVisualsResolver.Decode(bytes, 16) is not { } small)
        {
            return null;
        }

        var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        return AlbumTint.FromBgra(pixels) is { } c ? Color.FromRgb(c.R, c.G, c.B) : null;
    }

    /// <summary>A frozen brush of <see cref="ColorFrom"/>, or <see langword="null"/>.</summary>
    public static Brush? BrushFrom(byte[]? bytes)
    {
        if (ColorFrom(bytes) is not { } color)
        {
            return null;
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
