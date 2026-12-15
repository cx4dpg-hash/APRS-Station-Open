namespace AprsStation.Core.Position;

/// <summary>Familia de dibujo de un simbolo APRS. «Generic» = simbolo valido que la aplicacion no dibuja con un pictograma propio, o ausente/invalido: se muestra un marcador neutro y NO se deduce ningun tipo de estacion.</summary>
public enum SymbolGlyph { Generic, Dot, House, Car, Truck, Van, Bus, Bike, Motorcycle, Boat, Aircraft, Helicopter, Balloon, Person, Digipeater, Gateway, Weather, Antenna, Ambulance, FireTruck, Train, Satellite, Hospital, Emergency }

/// <summary>Simbolo APRS (APRS101, cap. 20 y apendice 2): tabla primaria «/», tabla alternativa «\» o sobreimpresion (overlay) alfanumerica sobre la alternativa, mas el codigo de un caracter ASCII imprimible.
/// Funcion pura. <b>Nunca inventa</b>: si la tabla o el codigo faltan o no son validos, <see cref="Valid"/> es false y el pictograma es <see cref="SymbolGlyph.Generic"/>. Los graficos del mapa son las hojas de
/// aprs-symbols (hessu, ver assets/aprs-symbols/CREDITOS.md); <see cref="Glyph"/> es solo una clasificacion historica; los nombres vienen de la especificacion APRS (hechos, no obra protegida).</summary>
public sealed record AprsSymbol(char Table, char Code, char Overlay, bool Valid, SymbolGlyph Glyph, string? Name)
{
    /// <summary>Tabla alternativa (con o sin overlay).</summary>
    public bool Alternate => Valid && Table != '/';
    public bool HasOverlay => Valid && Overlay != '\0';

    public static readonly AprsSymbol None = new('\0', '\0', '\0', false, SymbolGlyph.Generic, null);

    /// <summary>«tabla+codigo» tal como llega en el paquete o se guarda en el perfil (p. ej. «/-», «\\>», «D#»). Vacio o de otra longitud = sin simbolo.</summary>
    public static AprsSymbol Parse(string? tableAndCode) => tableAndCode is { Length: 2 } ? Of(tableAndCode[0], tableAndCode[1]) : None;

    /// <summary>Del perfil: tabla («/», «\», letra o digito) y codigo como cadenas de un caracter.</summary>
    public static AprsSymbol Parse(string? table, string? code) => table is { Length: 1 } && code is { Length: 1 } ? Of(table[0], code[0]) : None;

    public static AprsSymbol Of(char table, char code)
    {
        if (code < '!' || code > '~') return None;                                            // el codigo es un caracter imprimible (33-126)
        char overlay = '\0';
        if (table == '/' || table == '\\') { }
        else if ((table >= 'A' && table <= 'Z') || (table >= '0' && table <= '9')) overlay = table;      // overlay sobre la tabla alternativa
        else return None;                                                                     // cualquier otra cosa (incluidas a-j fuera de una posicion comprimida) no es una tabla
        bool prim = table == '/';
        return new AprsSymbol(table, code, overlay, true, GlyphOf(prim, code), NameOf(prim, code));
    }

    /// <summary>Texto corto: «/-», «\\>», «D#» (el overlay sustituye a la tabla alternativa, como en el aire).</summary>
    public string Raw => Valid ? new string(new[] { Table, Code }) : "";

    /// <summary>Descripcion legible: «Casa (VHF)», «Automovil con overlay D», o «Simbolo /s» si no se conoce su nombre (no se deduce el tipo).</summary>
    public string Describe()
    {
        if (!Valid) return "sin símbolo válido";
        string t = Alternate ? (HasOverlay ? "tabla alternativa, overlay «" + Overlay + "»" : "tabla alternativa") : "tabla primaria";
        return (Name ?? "símbolo «" + Raw + "»") + " (" + t + ")";
    }

    private static SymbolGlyph GlyphOf(bool primary, char c)
    {
        if (primary)
            return c switch
            {
                '#' => SymbolGlyph.Digipeater, '&' => SymbolGlyph.Gateway, '\'' => SymbolGlyph.Aircraft, '^' => SymbolGlyph.Aircraft, 'g' => SymbolGlyph.Aircraft, '(' => SymbolGlyph.Satellite, '-' => SymbolGlyph.House,
                '/' => SymbolGlyph.Dot, '<' => SymbolGlyph.Motorcycle, '=' => SymbolGlyph.Train, '>' => SymbolGlyph.Car, 'j' => SymbolGlyph.Car, 'O' => SymbolGlyph.Balloon, 'R' => SymbolGlyph.Van, 'v' => SymbolGlyph.Van,
                'U' => SymbolGlyph.Bus, 'X' => SymbolGlyph.Helicopter, 'Y' => SymbolGlyph.Boat, 's' => SymbolGlyph.Boat, 'C' => SymbolGlyph.Boat, '[' => SymbolGlyph.Person, '_' => SymbolGlyph.Weather,
                'a' => SymbolGlyph.Ambulance, 'b' => SymbolGlyph.Bike, 'f' => SymbolGlyph.FireTruck, 'h' => SymbolGlyph.Hospital, '+' => SymbolGlyph.Hospital, 'k' => SymbolGlyph.Truck, 'u' => SymbolGlyph.Truck,
                'r' => SymbolGlyph.Antenna, 'y' => SymbolGlyph.Antenna, '`' => SymbolGlyph.Antenna, _ => SymbolGlyph.Generic
            };
        return c switch { '#' => SymbolGlyph.Digipeater, '&' => SymbolGlyph.Gateway, '>' => SymbolGlyph.Car, '_' => SymbolGlyph.Weather, '-' => SymbolGlyph.House, '!' => SymbolGlyph.Emergency, _ => SymbolGlyph.Generic };
    }

    // Tabla primaria, codigos 33 («!») a 126 («~»); null = reservado o sin definir (no se atribuye ningun nombre).
    private static readonly string?[] Primary =
    {
        "Policía", null, "Digipetidor", "Teléfono", "Clúster DX", "Pasarela HF", "Avioneta", "Estación satelital móvil", "Silla de ruedas", "Moto de nieve", "Cruz Roja", "Boy Scouts", "Casa (VHF)", "Equis", "Punto rojo",
        "Círculo 0", "Círculo 1", "Círculo 2", "Círculo 3", "Círculo 4", "Círculo 5", "Círculo 6", "Círculo 7", "Círculo 8", "Círculo 9", "Incendio", "Camping", "Motocicleta", "Locomotora", "Automóvil", "Servidor de archivos", "Huracán",
        "Puesto de ayuda", "BBS", "Canoa", null, "Ojo (eyeball)", "Tractor", "Cuadrícula", "Hotel", "TCP/IP", null, "Escuela", "Usuario de PC", "MacAPRS", "Estación NTS", "Globo", "Policía", null, "Casa rodante", "Transbordador espacial",
        "SSTV", "Autobús", "ATV", "Servicio Meteorológico", "Helicóptero", "Yate", "WinAPRS", "Persona (corredor)", "Triángulo (DF)", "PBBS", "Avión grande", "Estación meteorológica", "Antena parabólica", "Ambulancia", "Bicicleta",
        "Puesto de comando", "Bomberos", "Caballo", "Camión de bomberos", "Planeador", "Hospital", "IOTA", "Jeep", "Camión", "Portátil", "Repetidor Mic-E", "Nodo", "Centro de operaciones (EOC)", "Perro (rover)", "Cuadrícula", "Antena",
        "Barco", "Parada de camiones", "Camión de 18 ruedas", "Furgoneta", "Estación de agua", "xAPRS", "Yagi", "Refugio", null, "Conmutador TNC", null, "Conmutador TNC"
    };

    private static string? NameOf(bool primary, char c)
    {
        if (primary) return Primary[c - '!'];
        return c switch { '!' => "Emergencia", '#' => "Digipetidor", '$' => "Banco / cajero", '&' => "Pasarela (iGate)", '\'' => "Lugar de accidente", '+' => "Iglesia", '-' => "Casa (HF)", '>' => "Automóvil", '_' => "Estación meteorológica", '0' => "Círculo", _ => null };
    }
}
