using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AprsStation.App
{
    /// <summary>Detecta si la carpeta de datos de la aplicacion esta REDIRIGIDA por Windows a otro lugar fisico (virtualizacion de archivos de un proceso empaquetado, p. ej. si la aplicacion se lanzo desde un
    /// programa MSIX o desde sus procesos hijos). En ese caso lo que esta instancia lee y escribe (perfiles, credenciales, base de datos) NO es lo que veran el inicio automatico de Windows, el acceso directo
    /// del escritorio ni otro proceso normal, y la clave de inicio con Windows escrita desde ese entorno tampoco llega al registro real. Solo lee: nunca modifica nada.</summary>
    internal static class PathReality
    {
        public sealed record Result(bool Redirected, string Requested, string Physical);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(IntPtr h, StringBuilder sb, uint n, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);

        /// <summary>Ruta fisica final de <paramref name="path"/> (carpeta o archivo existente), o null si no se pudo resolver.</summary>
        public static string Physical(string path)
        {
            try
            {
                const uint FILE_SHARE_ALL = 7, OPEN_EXISTING = 3, BACKUP_SEMANTICS = 0x02000000;
                var h = CreateFileW(path, 0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, BACKUP_SEMANTICS, IntPtr.Zero);
                if (h == new IntPtr(-1)) return null;
                try { var sb = new StringBuilder(1024); return GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0) == 0 ? null : sb.ToString(); }
                finally { CloseHandle(h); }
            }
            catch (Exception) { return null; }
        }

        /// <summary>Compara la ruta pedida con la fisica. Funcion pura (probada): redirigida si la fisica es otra (sin contar el prefijo «\\?\» ni mayusculas) y esta dentro de un almacen de paquetes.</summary>
        public static bool IsRedirected(string requested, string physical)
        {
            if (string.IsNullOrEmpty(requested) || string.IsNullOrEmpty(physical)) return false;
            string a = Norm(requested), b = Norm(physical);
            return !string.Equals(a, b, StringComparison.OrdinalIgnoreCase) && b.IndexOf("\\Packages\\", StringComparison.OrdinalIgnoreCase) >= 0 && b.IndexOf("\\LocalCache\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string Norm(string p) { p = p.Replace('/', '\\'); if (p.StartsWith("\\\\?\\")) p = p.Substring(4); return p.TrimEnd('\\'); }

        /// <summary>Comprueba la carpeta de datos: la REDIRECCION afecta a los ARCHIVOS (la carpeta en si suele resolverse a la real), asi que se comprueban los que importan (perfiles, ajustes, base de datos,
        /// estado y credenciales) y se informa del primero cuya ruta fisica es otra. Sin archivos, no hay nada que comparar.</summary>
        public static Result Check(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return new Result(false, dir, "");
                var files = new System.Collections.Generic.List<string>();
                foreach (var sub in new[] { "config\\profiles", "config", "data", "secrets" })
                {
                    var d = Path.Combine(dir, sub); if (!Directory.Exists(d)) continue;
                    int n = 0; foreach (var f in Directory.EnumerateFiles(d)) { files.Add(f); if (++n >= 8) break; }
                }
                files.Add(Path.Combine(dir, "status.json"));
                foreach (var f in files)
                {
                    if (!File.Exists(f)) continue;
                    var phys = Physical(f);
                    if (phys != null && IsRedirected(f, phys)) return new Result(true, f, phys);
                }
            }
            catch (Exception) { }
            return new Result(false, dir, "");
        }
    }
}
