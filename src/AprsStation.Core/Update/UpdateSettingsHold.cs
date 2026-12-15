// Mientras el actualizador comprueba la version nueva compara app-ui.json con el de antes de instalar. Las versiones ya instaladas (hasta la RC29) exigen que ningun valor anterior cambie, asi que un
// cambio legitimo de vista en ese intervalo revertia la instalacion (reproducido el 02/12). La version nueva retiene SOLO las preferencias de vista: en el archivo quedan como estaban y se guardan cuando
// el actualizador cierra la operacion. Los ajustes protegidos se escriben como siempre, de modo que la comprobacion de integridad sigue viendo cualquier cambio en ellos.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AprsStation.Core.Update;

public static class UpdateSettingsHold
{
    /// <summary>Claves de app-ui.json que solo cambian como se ve la aplicacion. La misma lista esta en tools\instalacion\actualizar.ps1 (una prueba verifica que coincidan). Toda clave que no figure aqui es protegida.</summary>
    public static readonly string[] ViewKeys =
    {
        "navCollapsed", "mapExpiryMinutes", "summaryMapFraction", "mapLayers", "mapShowIs", "mapShowRf", "mapShowTx", "mapShowLog", "mapRxFull", "mapTxFirst", "summaryActivityOpen", "mapShowSaved", "mapDark",
        "mapTrackWidth", "mapOriginOff", "mapCoverage", "registryPrefs", "commsPrefs", "viewer3DDelayS", "viewer3dTerrain", "viewer3dBase"
    };

    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

    public static bool IsViewKey(string key) { return ViewKeys.Contains(key, StringComparer.OrdinalIgnoreCase); }

    /// <summary>true si en <paramref name="dataRoot"/> hay una actualizacion sin cerrar: diario reciente sin resultado y su proceso (PowerShell) vivo.</summary>
    public static bool VerificationPending(string dataRoot, Func<int, bool>? updaterAlive = null)
    {
        try
        {
            string dir = Path.Combine(dataRoot ?? "", "logs-actualizacion"); if (!Directory.Exists(dir)) return false;
            foreach (var f in Directory.GetFiles(dir, "*.state.json"))
            {
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow - MaxAge) continue;
                try
                {
                    using var d = JsonDocument.Parse(File.ReadAllText(f).TrimStart('﻿')); var r = d.RootElement;
                    if (r.TryGetProperty("outcome", out var o) && o.ValueKind != JsonValueKind.Null) continue;
                    if (r.TryGetProperty("mainPid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int pid) && (updaterAlive ?? IsPowerShell)(pid)) return true;
                }
                catch (JsonException) { }
            }
            return false;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool IsPowerShell(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName.Equals("powershell", StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals("pwsh", StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Texto a escribir durante la comprobacion: <paramref name="next"/> con las preferencias de vista que ya existen en <paramref name="onDisk"/> tal como estan alli. <paramref name="held"/> = quedo algun cambio sin escribir.</summary>
    public static string KeepViewKeys(string next, string onDisk, out bool held)
    {
        held = false;
        try
        {
            if (JsonNode.Parse(next) is not JsonObject n || JsonNode.Parse((onDisk ?? "").TrimStart('﻿')) is not JsonObject old) return next;
            foreach (var kv in old.ToList())
            {
                if (!IsViewKey(kv.Key)) continue;
                string? key = n.Select(x => x.Key).FirstOrDefault(k => k.Equals(kv.Key, StringComparison.OrdinalIgnoreCase));
                if (key != null && JsonNode.DeepEquals(n[key], kv.Value)) continue;
                if (key != null) n.Remove(key);
                n[kv.Key] = kv.Value?.DeepClone(); held = true;
            }
            return held ? n.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) : next;
        }
        catch (JsonException) { held = false; return next; }
    }
}
