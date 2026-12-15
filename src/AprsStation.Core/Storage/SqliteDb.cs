using System.Runtime.InteropServices;
using System.Text;

namespace AprsStation.Core.Storage;

public sealed class SqliteException : Exception
{
    public int Code { get; }
    public SqliteException(int code, string message) : base($"SQLite {code}: {message}") { Code = code; }
}

/// <summary>Acceso minimo a SQLite por <c>winsqlite3.dll</c>, la biblioteca que trae Windows 10/11 (System32): NO se anade ningun paquete ni binario. La ingesta de produccion es Python (<c>sqlite3</c> de la
/// biblioteca estandar) y no ofrece nada reutilizable desde .NET; esta clase cubre solo lo que el almacenamiento necesita: abrir, ejecutar con parametros, consultar y transacciones. NO es segura entre hilos
/// (<see cref="StationStore"/> la protege con un cerrojo).</summary>
public sealed class SqliteDb : IDisposable
{
    private const string Lib = "winsqlite3.dll";
    private const int Ok = 0, Row = 100, Done = 101, OpenReadOnly = 1, OpenReadWrite = 2, OpenCreate = 4;
    private static readonly IntPtr Transient = new(-1);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr stmt, IntPtr tail);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_null(IntPtr stmt, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_int64(IntPtr stmt, int i, long v);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_double(IntPtr stmt, int i, double v);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(IntPtr stmt, int i, byte[] v, int n, IntPtr d);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_blob(IntPtr stmt, int i, byte[] v, int n, IntPtr d);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_zeroblob(IntPtr stmt, int i, int n);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_count(IntPtr stmt);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_type(IntPtr stmt, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern long sqlite3_column_int64(IntPtr stmt, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern double sqlite3_column_double(IntPtr stmt, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr stmt, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(IntPtr stmt, int i);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_changes(IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_libversion_number();
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void sqlite3_free(IntPtr p);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ScalarCallback(IntPtr context, int argc, IntPtr argv);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_create_function_v2(IntPtr db, byte[] name, int nArg, int textRep, IntPtr app, ScalarCallback func, IntPtr step, IntPtr final, IntPtr destroy);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_value_text(IntPtr value);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_value_bytes(IntPtr value);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void sqlite3_result_text(IntPtr context, byte[] v, int n, IntPtr d);
    private readonly List<ScalarCallback> _functions = new();          // el delegado debe vivir mientras viva la conexion

    /// <summary>Registra una funcion SQL de texto en ESTA conexion (determinista; los argumentos nulos llegan como «»). Si la funcion fallara devuelve «»: nunca atraviesa una excepcion a SQLite.</summary>
    public void CreateTextFunction(string name, int args, Func<string[], string> f)
    {
        ScalarCallback cb = (ctx, argc, argv) =>
        {
            string result = "";
            try
            {
                var a = new string[argc];
                for (int i = 0; i < argc; i++) { var v = Marshal.ReadIntPtr(argv, i * IntPtr.Size); var p = sqlite3_value_text(v); int n = sqlite3_value_bytes(v); if (p == IntPtr.Zero || n == 0) a[i] = ""; else { var b = new byte[n]; Marshal.Copy(p, b, 0, n); a[i] = Encoding.UTF8.GetString(b); } }
                result = f(a);
            }
            catch (Exception) { result = ""; }
            var o = Encoding.UTF8.GetBytes(result); sqlite3_result_text(ctx, o, o.Length, Transient);
        };
        int rc = sqlite3_create_function_v2(_db, Z(name), args, 1 | 0x800, IntPtr.Zero, cb, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (rc != Ok) throw new SqliteException(rc, Msg(_db));
        _functions.Add(cb);
    }

    private IntPtr _db;
    private SqliteDb(IntPtr db) { _db = db; }

    public static int LibraryVersion => sqlite3_libversion_number();

    private static byte[] Z(string s) { var b = Encoding.UTF8.GetBytes(s); var z = new byte[b.Length + 1]; Buffer.BlockCopy(b, 0, z, 0, b.Length); return z; }

    public static SqliteDb Open(string path, bool readOnly = false)
    {
        int rc;
        try { rc = sqlite3_open_v2(Z(path), out var db, readOnly ? OpenReadOnly : OpenReadWrite | OpenCreate, IntPtr.Zero); if (rc != Ok) { var m = db != IntPtr.Zero ? Msg(db) : "no se pudo abrir"; if (db != IntPtr.Zero) sqlite3_close_v2(db); throw new SqliteException(rc, m); } sqlite3_busy_timeout(db, 5000); return new SqliteDb(db); }
        catch (DllNotFoundException e) { throw new SqliteException(-1, "winsqlite3.dll no disponible: " + e.Message); }
        catch (EntryPointNotFoundException e) { throw new SqliteException(-1, "winsqlite3.dll incompatible: " + e.Message); }
    }

    private static string Msg(IntPtr db) => Marshal.PtrToStringUTF8(sqlite3_errmsg(db)) ?? "";

    private IntPtr Prepare(string sql, object?[] args)
    {
        if (_db == IntPtr.Zero) throw new ObjectDisposedException(nameof(SqliteDb));
        var b = Encoding.UTF8.GetBytes(sql);
        int rc = sqlite3_prepare_v2(_db, b, b.Length, out var st, IntPtr.Zero);
        if (rc != Ok) throw new SqliteException(rc, Msg(_db) + " en: " + sql);
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                int idx = i + 1;
                rc = args[i] switch
                {
                    null => sqlite3_bind_null(st, idx),
                    long l => sqlite3_bind_int64(st, idx, l),
                    int n => sqlite3_bind_int64(st, idx, n),
                    bool f => sqlite3_bind_int64(st, idx, f ? 1 : 0),
                    double d => sqlite3_bind_double(st, idx, d),
                    string s => BindText(st, idx, s),
                    byte[] bl => bl.Length == 0 ? sqlite3_bind_zeroblob(st, idx, 0) : sqlite3_bind_blob(st, idx, bl, bl.Length, Transient),
                    _ => throw new ArgumentException("Tipo de parametro no admitido: " + args[i]!.GetType().Name),
                };
                if (rc != Ok) throw new SqliteException(rc, Msg(_db));
            }
            return st;
        }
        catch { sqlite3_finalize(st); throw; }
    }

    private static int BindText(IntPtr st, int idx, string s) { var b = Encoding.UTF8.GetBytes(s); return sqlite3_bind_text(st, idx, b, b.Length, Transient); }

    /// <summary>Ejecuta una sentencia con parametros; devuelve las filas afectadas.</summary>
    public int Execute(string sql, params object?[] args)
    {
        var st = Prepare(sql, args);
        try
        {
            int rc; while ((rc = sqlite3_step(st)) == Row) { }
            if (rc != Done) throw new SqliteException(rc, Msg(_db));
            return sqlite3_changes(_db);
        }
        finally { sqlite3_finalize(st); }
    }

    /// <summary>Varias sentencias sin parametros (esquema).</summary>
    public void Script(string sql)
    {
        int rc = sqlite3_exec(_db, Z(sql), IntPtr.Zero, IntPtr.Zero, out var err);
        if (rc != Ok) { var m = err != IntPtr.Zero ? Marshal.PtrToStringUTF8(err) : Msg(_db); if (err != IntPtr.Zero) sqlite3_free(err); throw new SqliteException(rc, m ?? ""); }
    }

    public List<object?[]> Query(string sql, params object?[] args)
    {
        var st = Prepare(sql, args); var rows = new List<object?[]>();
        try
        {
            int rc, n = sqlite3_column_count(st);
            while ((rc = sqlite3_step(st)) == Row)
            {
                var r = new object?[n];
                for (int c = 0; c < n; c++)
                    r[c] = sqlite3_column_type(st, c) switch
                    {
                        1 => sqlite3_column_int64(st, c),
                        2 => sqlite3_column_double(st, c),
                        3 => ReadText(st, c),
                        4 => ReadBlob(st, c),
                        _ => null,
                    };
                rows.Add(r);
            }
            if (rc != Done) throw new SqliteException(rc, Msg(_db));
            return rows;
        }
        finally { sqlite3_finalize(st); }
    }

    private static string ReadText(IntPtr st, int c) { var p = sqlite3_column_text(st, c); int n = sqlite3_column_bytes(st, c); if (p == IntPtr.Zero || n == 0) return ""; var b = new byte[n]; Marshal.Copy(p, b, 0, n); return Encoding.UTF8.GetString(b); }
    private static byte[] ReadBlob(IntPtr st, int c) { var p = sqlite3_column_blob(st, c); int n = sqlite3_column_bytes(st, c); if (p == IntPtr.Zero || n == 0) return Array.Empty<byte>(); var b = new byte[n]; Marshal.Copy(p, b, 0, n); return b; }

    public long? ScalarLong(string sql, params object?[] args) { var r = Query(sql, args); return r.Count > 0 && r[0].Length > 0 && r[0][0] is long l ? l : null; }

    public void Dispose() { var d = _db; _db = IntPtr.Zero; if (d != IntPtr.Zero) sqlite3_close_v2(d); }
}
