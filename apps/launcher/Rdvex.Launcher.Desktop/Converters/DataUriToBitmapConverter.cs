using System;
using System.Globalization;
using System.IO;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace Rdvex.Launcher.Desktop.Converters;

/// <summary>
/// Converte um data URI de imagem em base64 (ex.: data:image/png;base64,...)
/// em Bitmap. Qualquer valor inválido ou falha de decodificação retorna null.
/// </summary>
public class DataUriToBitmapConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string dataUri ||
            !dataUri.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var separatorIndex = dataUri.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
        if (separatorIndex < 0)
        {
            return null;
        }

        try
        {
            var base64 = dataUri[(separatorIndex + "base64,".Length)..];
            var bytes = global::System.Convert.FromBase64String(base64);
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
