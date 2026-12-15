namespace AprsStation.Core.Logbook;

/// <summary>Clasificacion de lo que SE SABE de un QSO respecto a QRZ. Solo «Ok» y «Confirmed» exigen una respuesta verificable de QRZ (INSERT con RESULT=OK, o FETCH que lo devuelve confirmado);
/// el resto describe el estado local o el motivo del ultimo intento fallido. Nunca se rotula «registrado/sincronizado en QRZ» sin esa respuesta.</summary>
public enum QrzKind { Local, Pending, InProgress, Ok, Confirmed, Auth, Validation, Communication, Duplicate, Unknown }

public static class QrzStatus
{
    /// <summary>Estado QRZ del QSO a partir de su estado y del motivo guardado del ultimo intento (QrzDetail).</summary>
    public static (QrzKind Kind, string Label, string Hint) Of(Qso q)
    {
        string d = q.QrzDetail ?? "";
        bool auth = d.Contains("API Key", StringComparison.OrdinalIgnoreCase) || d.Contains("AUTH", StringComparison.Ordinal) || d.Contains("no acepta", StringComparison.OrdinalIgnoreCase);
        switch (q.State)
        {
            case QsoState.Confirmed: return (QrzKind.Confirmed, "Confirmado en QRZ (QSL)", "QRZ devolvió este QSO como confirmado por el corresponsal.");
            case QsoState.Uploaded: return (QrzKind.Ok, "Subido a QRZ · OK de QRZ", "QRZ aceptó el registro (RESULT=OK)" + (q.QrzLogId != null ? " e informó el ID " + q.QrzLogId : "") + ".");
            case QsoState.Uploading: return (QrzKind.InProgress, "Envío en curso", "Se está enviando a QRZ; no se reenvía hasta saber el resultado.");
            case QsoState.Uncertain:
                if (d.Contains("duplic", StringComparison.OrdinalIgnoreCase)) return (QrzKind.Duplicate, "Posible duplicado en QRZ", "QRZ informó que ya existe un QSO igual y no se pudo localizar su ID. Use «Verificar en QRZ»; no se reenvía.");
                return (QrzKind.Unknown, "Estado en QRZ desconocido", "No se sabe si QRZ lo recibió (corte, tiempo agotado o respuesta ilegible). Verifique en QRZ antes de reintentar." + (d.Length > 0 ? " Motivo: " + d : ""));
            default:
                if (d.Length == 0) { var miss = q.Missing(); return miss.Count > 0 ? (QrzKind.Local, "Guardado · incompleto para QRZ", "Faltan datos para subirlo: " + string.Join(", ", miss) + ".") : (QrzKind.Pending, "Pendiente de envío a QRZ", "Guardado en este equipo; todavía no se envió."); }
                if (auth) return (QrzKind.Auth, "Error de autenticación con QRZ", "QRZ no aceptó la API Key. " + d);
                if (d.StartsWith("QRZ rechazo", StringComparison.OrdinalIgnoreCase) || d.Contains("rechaz", StringComparison.OrdinalIgnoreCase)) return (QrzKind.Validation, "QRZ rechazó el QSO (validación)", d);
                return (QrzKind.Communication, "Error de comunicación con QRZ", "No se envió o no se pudo consultar. " + d);
        }
    }

    /// <summary>Etiqueta corta para la tabla.</summary>
    public static string Short(Qso q) => Of(q).Label;
}
