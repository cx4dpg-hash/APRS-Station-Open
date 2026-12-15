using AprsStation.Core.Position;

namespace AprsStation.Core.Storage;

/// <summary>Un tramo DOCUMENTADO de una transmision propia: <see cref="From"/> vacio = esta estacion (primer tramo, receptor directo). <see cref="ToIgate"/> distingue el iGate que la subio a APRS-IS de un digipeater.
/// <see cref="Candidates"/> &gt; 1: habia varias emisiones identicas y la evidencia se asigno a la mas reciente.</summary>
public sealed record TxLink(string From, string To, bool ToIgate, long AtMs, bool ByRadio, bool ByIs, int Candidates)
{
    public bool FromOwn => From.Length == 0;
    public bool Ambiguous => Candidates > 1;
    public string SourceText => ByRadio && ByIs ? "RF oída de vuelta y APRS-IS" : ByRadio ? "RF oída de vuelta" : "APRS-IS";
}

/// <summary>Recorrido de UNA transmision (una operacion de TX) armado solo con lo que declaran las rutas de sus observaciones con evidencia externa. Dos nodos se unen unicamente si son consecutivos y ambos tienen indicativo;
/// un alias sin indicativo corta la cadena (<see cref="Gap"/>). No se agregan receptores supuestos. <see cref="Primary"/> es el primer receptor confirmado; si <see cref="PrimaryDirect"/> es false, es el primero CONOCIDO
/// y no consta que haya recibido directamente a esta estacion.</summary>
public sealed record TxTrace(string Primary, bool PrimaryDirect, IReadOnlyList<TxLink> Links, bool Gap, long AtMs, int RadioCopies, int IsCopies)
{
    public const string NoLaterText = "No se encontraron receptores posteriores en las observaciones disponibles";
    public IEnumerable<TxLink> Direct => Links.Where(l => l.FromOwn);
    public IEnumerable<TxLink> Later => Links.Where(l => !l.FromOwn);

    /// <summary>Una cadena ya interpretada (ruta anterior al receptor y, si corresponde, el iGate).</summary>
    private static List<(string? Call, bool Igate)> Chain(RfRoute route, string igate, string own)
    {
        var chain = new List<(string? Call, bool Igate)> { ("", false) };
        foreach (var h in route.Hops) if (h.Call == null || !TxObservation.SameStation(h.Call, own)) chain.Add((h.Call, false));
        if (igate.Length > 0)
        {
            var g = igate.Trim().ToUpperInvariant();
            if (chain.Count > 1 && string.Equals(chain[^1].Call, g, StringComparison.OrdinalIgnoreCase)) chain[^1] = (g, true); else chain.Add((g, true));
        }
        return chain;
    }

    /// <summary>null si ninguna observacion acredita recepcion externa. Las observaciones deben ser de UNA sola operacion.</summary>
    public static TxTrace? Build(IEnumerable<TxObservation> observations)
    {
        var ext = observations.Where(o => o.External).OrderBy(o => o.AtMs).ToList(); if (ext.Count == 0) return null;
        var links = new List<TxLink>(); bool gap = false; string? firstNamed = null;
        foreach (var o in ext)
        {
            var chain = Chain(RfRoute.Parse(o.KnownPath), o.ByRadio ? "" : o.Igate, o.Own);
            for (int i = 1; i < chain.Count; i++)
            {
                var (to, ig) = chain[i]; var from = chain[i - 1].Call;
                if (to == null) { gap = true; continue; }
                firstNamed ??= to;
                if (from == null) continue;
                var l = new TxLink(from.ToUpperInvariant(), to.ToUpperInvariant(), ig, o.AtMs, o.ByRadio, !o.ByRadio, o.Candidates);
                int k = links.FindIndex(x => x.From == l.From && x.To == l.To);
                if (k < 0) links.Add(l); else { var p = links[k]; links[k] = p with { ToIgate = p.ToIgate || l.ToIgate, AtMs = Math.Min(p.AtMs, l.AtMs), ByRadio = p.ByRadio || l.ByRadio, ByIs = p.ByIs || l.ByIs, Candidates = Math.Min(p.Candidates, l.Candidates) }; }
            }
        }
        var direct = links.Where(l => l.FromOwn).OrderBy(l => l.Ambiguous).ThenByDescending(l => l.ByRadio).ThenBy(l => l.AtMs).FirstOrDefault();
        var primary = direct?.To ?? firstNamed?.ToUpperInvariant() ?? ext[0].Igate.ToUpperInvariant();
        return new TxTrace(primary, direct != null, links.OrderByDescending(l => l.FromOwn).ThenBy(l => l.AtMs).ToList(), gap, ext[0].AtMs, ext.Count(o => o.ByRadio), ext.Count(o => !o.ByRadio));
    }

    /// <summary>Recorrido a partir de una sola ruta ya interpretada que termina en <paramref name="receiver"/>.</summary>
    public static TxTrace From(RfRoute route, string receiver, long atMs)
    {
        var chain = Chain(route, receiver, ""); var links = new List<TxLink>(); bool gap = false;
        for (int i = 1; i < chain.Count; i++)
        {
            if (chain[i].Call == null || chain[i - 1].Call == null) { gap = true; continue; }
            links.Add(new TxLink(chain[i - 1].Call!, chain[i].Call!, chain[i].Igate, atMs, false, true, 1));
        }
        var d = links.FirstOrDefault(l => l.FromOwn);
        return new TxTrace(d?.To ?? receiver, d != null, links, gap, atMs, 0, 1);
    }
}
