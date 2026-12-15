namespace AprsStation.Core.Model;

/// <summary>Perfiles de ejemplo FICTICIOS (indicativo de relleno, coordenadas de ejemplo, sin credenciales).</summary>
public static class SampleProfiles
{
    /// <summary>Estacion de solo recepcion con entrada UDP (la alimenta el puente) y TX desactivado.</summary>
    public static Profile FictitiousRxOnly() => new()
    {
        Id = "ficticio-rx",
        Name = "Ficticio RX",
        Notes = "Perfil de ejemplo. Indicativo de relleno: no puede transmitir.",
        Role = StationRole.Monitor,
        Station = new StationInfo
        {
            Callsign = "N0CALL",
            Ssid = 7,
            Symbol = new SymbolInfo { Table = "/", Code = "-" },
            Comment = "Perfil ficticio",
            Location = new LocationInfo { Mode = LocationMode.Fixed, Latitude = 10.5, Longitude = -20.25 },
        },
        Audio = new AudioSettings
        {
            Input = new AudioEndpoint { Api = AudioApi.Udp, Channels = new List<int> { 0 } },
        },
    };
}
