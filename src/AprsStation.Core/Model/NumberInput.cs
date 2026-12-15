using System.Globalization;

namespace AprsStation.Core.Model;

/// <summary>Lectura de lo que el operador escribe en un campo numerico. En un campo CON decimales, punto y coma son el separador decimal (nunca de miles): en es-UY
/// «144.390» se leia como 144390 y la frecuencia terminaba recortada a 1300 MHz.</summary>
public static class NumberInput
{
    public static bool TryParse(string? text, int decimalPlaces, CultureInfo culture, out decimal value)
    {
        var t = (text ?? "").Trim();
        if (decimalPlaces > 0)
            return decimal.TryParse(t.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
        return decimal.TryParse(t, NumberStyles.Number, culture, out value) || decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }
}
