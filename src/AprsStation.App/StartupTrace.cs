using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using AprsStation.Core.Storage;

namespace AprsStation.App
{
    /// <summary>Registro MINIMO de arranque (<c>logs\arranque.log</c>): una linea por hecho (inicio, quien lo lanzo, si ya habia otra instancia, decision de arrancar el motor,
    /// errores no controlados, fin). Existe para poder demostrar que ocurre al iniciar sesion en Windows, donde nadie mira la pantalla. No guarda datos personales ni
    /// credenciales, nunca lanza excepciones y se recorta solo al pasar de ~200 KB. No cambia el comportamiento de la aplicacion.</summary>
    internal static class StartupTrace
    {
        private const long MaxBytes = 200_000;
        private static readonly object Lk = new object();
        public static string Home;

        public static void Write(string evento, string detalle = "")
        {
            try
            {
                lock (Lk)
                {
                    var dir = Path.Combine(Home ?? AppPaths.Default().Root, "logs"); Directory.CreateDirectory(dir);
                    var f = Path.Combine(dir, "arranque.log");
                    if (File.Exists(f) && new FileInfo(f).Length > MaxBytes) { var l = File.ReadAllLines(f); File.WriteAllLines(f, l.Skip(l.Length / 2)); }
                    File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " pid=" + Environment.ProcessId + " " + evento + (detalle.Length > 0 ? " " + detalle : "") + Environment.NewLine);
                }
            }
            catch (Exception) { }
        }

        /// <summary>Contexto del lanzamiento: argumentos, proceso padre, sesion, tiempo desde el arranque de Windows y la carpeta de datos resuelta.</summary>
        public static string Context(string[] args)
        {
            string parent = "?";
            try
            {
                var pbi = new PBI(); int len;
                if (NtQueryInformationProcess(Process.GetCurrentProcess().Handle, 0, ref pbi, Marshal.SizeOf<PBI>(), out len) == 0)
                {
                    int pp = (int)pbi.InheritedFromUniqueProcessId.ToInt64(); string name = "?";
                    try { name = Process.GetProcessById(pp).ProcessName; } catch (Exception) { name = "(ya no existe)"; }
                    parent = pp + ":" + name;
                }
            }
            catch (Exception) { }
            string data; try { data = Home ?? AppPaths.Default().Root; } catch (Exception e) { data = "ERROR " + e.Message; }
            return "args=[" + string.Join(" ", args ?? new string[0]) + "] padre=" + parent + " sesion=" + Process.GetCurrentProcess().SessionId + " desdeArranqueWindows=" + TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"d\.hh\:mm\:ss") + " datos=" + data;
        }

        [StructLayout(LayoutKind.Sequential)] private struct PBI { public IntPtr Reserved1, PebBaseAddress, Reserved2_0, Reserved2_1, UniqueProcessId, InheritedFromUniqueProcessId; }
        [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, ref PBI info, int size, out int ret);
    }
}
