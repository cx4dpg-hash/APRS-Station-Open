using AprsStation.Core.Model;

namespace AprsStation.Core.Radio;

/// <summary>Metodo de PTT ofrecido por la pantalla. <see cref="Selectable"/> solo es true cuando el MOTOR (generador de Dire Wolf) tiene
/// soporte comprobado; <see cref="Support"/> dice exactamente que se comprobo y que no.</summary>
public sealed record PttMethodInfo(PttMethod Method, string Label, bool Selectable, bool NeedsSerialPort, string Support);

public static class PttCapabilities
{
    private const string SerialNote =
        "Dire Wolf 1.8.1 admite «PTT COMn RTS|DTR» (también con polaridad invertida «-RTS|-DTR»). Comprobado: lectura de su código fuente y de la configuración que genera esta aplicación. NO probado con hardware.";

    private static readonly PttMethodInfo[] Table =
    {
        new(PttMethod.None,      "Deshabilitado",                         true,  false, "Sin control de PTT: el perfil no podrá habilitar TX (salvo VOX)."),
        new(PttMethod.SerialRts, "RTS (puerto serie)",                    true,  true,  SerialNote),
        new(PttMethod.SerialDtr, "DTR (puerto serie)",                    true,  true,  SerialNote),
        new(PttMethod.Vox,       "VOX del equipo (sin línea PTT)",        true,  false, "El equipo conmuta solo al detectar audio; la aplicación no controla el PTT ni puede cortarlo. Comprobado: la configuración generada no contiene línea PTT. NO probado con hardware."),
        new(PttMethod.Cm108,     "CM108 (GPIO de tarjeta USB)",           false, false, "Sin soporte comprobado: Dire Wolf en Windows exige la ruta HID explícita y la aplicación aún no la gestiona."),
        new(PttMethod.Hamlib,    "CAT / Hamlib",                          false, false, "Sin soporte: el control CAT no está implementado."),
    };

    public static IReadOnlyList<PttMethodInfo> All => Table;
    public static PttMethodInfo Get(PttMethod m) => Table.First(t => t.Method == m);
}
