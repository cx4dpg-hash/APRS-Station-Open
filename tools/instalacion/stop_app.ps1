param([int]$ProcId,[switch]$Send)
Add-Type @"
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class S {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
  public static List<string> List(uint pid, bool send) { var r = new List<string>(); EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p != pid) return true; var t = new StringBuilder(200); GetWindowText(h, t, 200); var c = new StringBuilder(200); GetClassName(h, c, 200);
      r.Add(h.ToInt64().ToString("X") + " | " + c + " | " + t);
      if (send && t.ToString().StartsWith("APRS Station")) { IntPtr q; IntPtr a = SendMessageTimeout(h, 0x11, IntPtr.Zero, IntPtr.Zero, 2, 15000, out q); r.Add("  QUERYENDSESSION -> " + q); IntPtr z; SendMessageTimeout(h, 0x16, (IntPtr)1, IntPtr.Zero, 2, 15000, out z); r.Add("  ENDSESSION enviado"); }
      return true; }, IntPtr.Zero); return r; }
}
"@
[S]::List([uint32]$ProcId, [bool]$Send)
