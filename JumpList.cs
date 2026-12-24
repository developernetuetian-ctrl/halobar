using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Halobar;

/// <summary>
/// Reads the Windows taskbar jump list of an app from disk: "Tasks" (customDestinations) and "Recent" (automaticDestinations).
/// Files are named after the app's AppID = CRC64 of its uppercase AppUserModelID (or exe path when it has none).
/// </summary>
internal static class JumpList
{
    public sealed record Item(string Title, string LinkPath);

    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Recent");
    private static readonly string Cache = Path.Combine(Path.GetTempPath(), "Halobar", "jl");

    public static (List<Item> Tasks, List<Item> Recent) Get(IEnumerable<IntPtr> windows, string exePath, int maxRecent = 8)
    {
        var tasks = new List<Item>(); var recent = new List<Item>();
        try
        {
            var ids = new List<string>();
            foreach (var w in windows.Take(1)) { var a = WindowAumid(w); if (a != null) ids.Add(a); }
            if (exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) ids.Add(exePath);
            foreach (var id in ids)
            {
                string hex = Crc64(id.ToUpperInvariant()).ToString("x16");
                string custom = Path.Combine(Dir, "CustomDestinations", hex + ".customDestinations-ms");
                string auto = Path.Combine(Dir, "AutomaticDestinations", hex + ".automaticDestinations-ms");
                if (tasks.Count == 0 && File.Exists(custom)) tasks = ReadCustom(File.ReadAllBytes(Open(custom)), hex);
                if (recent.Count == 0 && File.Exists(auto)) recent = ReadAuto(File.ReadAllBytes(Open(auto)), hex, maxRecent);
                if (tasks.Count > 0 || recent.Count > 0) break;
            }
        }
        catch { }
        return (tasks, recent);
    }

    private static string Open(string p) => p;   // files may be rewritten by Explorer; ReadAllBytes shares read access

    // ---- AppID hash: CRC64 (poly 0x92C64265D32139A4, init all ones, no final xor) over the UTF-16 text ----
    private static ulong Crc64(string s)
    {
        ulong c = ulong.MaxValue;
        foreach (byte b in Encoding.Unicode.GetBytes(s))
        {
            c ^= b;
            for (int i = 0; i < 8; i++) c = (c & 1) != 0 ? (c >> 1) ^ 0x92C64265D32139A4UL : c >> 1;
        }
        return c;
    }

    // ---- customDestinations: a run of .lnk blobs; split on the shell-link header ----
    private static readonly byte[] LnkSig = { 0x4C, 0, 0, 0, 0x01, 0x14, 0x02, 0, 0, 0, 0, 0, 0xC0, 0, 0, 0, 0, 0, 0, 0x46 };

    private static List<Item> ReadCustom(byte[] d, string hex)
    {
        var starts = new List<int>();
        for (int i = 0; i + LnkSig.Length <= d.Length; i++)
        {
            int k = 0; while (k < LnkSig.Length && d[i + k] == LnkSig[k]) k++;
            if (k == LnkSig.Length) { starts.Add(i); i += LnkSig.Length - 1; }
        }
        var list = new List<Item>();
        for (int n = 0; n < starts.Count; n++)
        {
            int end = n + 1 < starts.Count ? starts[n + 1] : d.Length;
            var it = Make(d.AsSpan(starts[n], end - starts[n]).ToArray(), hex + "_t" + n);
            if (it != null && !list.Any(x => x.Title == it.Title)) list.Add(it);
        }
        return list;
    }

    // ---- automaticDestinations: an OLE compound file with one .lnk stream per item, named by its entry number ----
    private static List<Item> ReadAuto(byte[] d, string hex, int max)
    {
        var list = new List<Item>();
        var streams = Cfb.Streams(d);
        foreach (var kv in streams.Where(s => int.TryParse(s.Key, System.Globalization.NumberStyles.HexNumber, null, out _))
                                  .OrderByDescending(s => int.Parse(s.Key, System.Globalization.NumberStyles.HexNumber)))
        {
            var it = Make(kv.Value, hex + "_r" + kv.Key);
            if (it != null && !list.Any(x => x.Title == it.Title)) list.Add(it);
            if (list.Count >= max) break;
        }
        return list;
    }

    private static Item? Make(byte[] lnk, string name)
    {
        Directory.CreateDirectory(Cache);
        string p = Path.Combine(Cache, name + ".lnk");
        File.WriteAllBytes(p, lnk);
        string title = Prop(p, new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2) ?? "";      // System.Title
        if (title.Length == 0)
        {
            try
            {
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                var l = sh.CreateShortcut(p);
                string t = l.TargetPath ?? "";
                title = string.IsNullOrEmpty((string)l.Description) ? Path.GetFileName(t.TrimEnd('\\')) : (string)l.Description;
                if (title.Length == 0) title = t;
            }
            catch { }
        }
        return title.Length == 0 ? null : new Item(title, p);
    }

    // ---- property store helpers ----
    [StructLayout(LayoutKind.Sequential)] private struct PropKey { public Guid Fmt; public uint Pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVar { [FieldOffset(0)] public ushort Vt; [FieldOffset(8)] public IntPtr P; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint c);
        [PreserveSig] int GetAt(uint i, out PropKey k);
        [PreserveSig] int GetValue(ref PropKey k, out PropVar v);
        [PreserveSig] int SetValue(ref PropKey k, ref PropVar v);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bc, int flags, ref Guid iid, out IPropertyStore ps);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, out IPropertyStore ps);
    [DllImport("propsys.dll")] private static extern int PropVariantToStringAlloc(ref PropVar v, out IntPtr s);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVar v);

    private static string? Read(IPropertyStore ps, Guid fmt, uint pid)
    {
        var k = new PropKey { Fmt = fmt, Pid = pid };
        if (ps.GetValue(ref k, out var v) != 0) return null;
        try
        {
            if (v.Vt != 31 /* VT_LPWSTR */ || PropVariantToStringAlloc(ref v, out var s) != 0) return null;
            var r = Marshal.PtrToStringUni(s); Marshal.FreeCoTaskMem(s); return r;
        }
        finally { PropVariantClear(ref v); }
    }

    private static string? Prop(string path, Guid fmt, uint pid)
    {
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            return SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out var ps) == 0 ? Read(ps, fmt, pid) : null;
        }
        catch { return null; }
    }

    private static string? WindowAumid(IntPtr hwnd)
    {
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            return SHGetPropertyStoreForWindow(hwnd, ref iid, out var ps) == 0
                ? Read(ps, new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5) : null;   // System.AppUserModel.ID
        }
        catch { return null; }
    }

    /// <summary>Minimal OLE compound file (CFB) reader: stream name to bytes.</summary>
    private static class Cfb
    {
        public static Dictionary<string, byte[]> Streams(byte[] d)
        {
            int ss = 1 << BitConverter.ToUInt16(d, 0x1E), mss = 1 << BitConverter.ToUInt16(d, 0x20);
            int Off(int sec) => (sec + 1) * ss;
            int I(int o) => BitConverter.ToInt32(d, o);

            var fatSecs = new List<int>();
            for (int i = 0; i < 109; i++) { int s = I(0x4C + i * 4); if (s >= 0) fatSecs.Add(s); }
            for (int dif = I(0x44), n = I(0x48); n-- > 0 && dif >= 0;)
            {
                for (int i = 0; i < ss / 4 - 1; i++) { int s = I(Off(dif) + i * 4); if (s >= 0) fatSecs.Add(s); }
                dif = I(Off(dif) + ss - 4);
            }
            var fat = new List<int>();
            foreach (var s in fatSecs) for (int i = 0; i < ss / 4; i++) fat.Add(I(Off(s) + i * 4));

            byte[] Chain(int start, List<int> table, int size, Func<int, int> off)
            {
                var ms = new MemoryStream();
                for (int s = start, guard = 0; s >= 0 && s < table.Count && guard++ < table.Count; s = table[s]) ms.Write(d_(off(s)), 0, size);
                return ms.ToArray();
            }
            byte[] d_(int o) { var b = new byte[ss]; Array.Copy(d, o, b, 0, Math.Min(ss, d.Length - o)); return b; }

            var dir = Chain(I(0x30), fat, ss, Off);
            var miniFat = new List<int>();
            var mf = Chain(I(0x3C), fat, ss, Off);
            for (int i = 0; i + 4 <= mf.Length; i += 4) miniFat.Add(BitConverter.ToInt32(mf, i));

            byte[]? mini = null;
            var result = new Dictionary<string, byte[]>();
            for (int e = 0; e + 128 <= dir.Length; e += 128)
            {
                int type = dir[e + 66];
                int nameLen = BitConverter.ToUInt16(dir, e + 64);
                string name = nameLen >= 2 ? Encoding.Unicode.GetString(dir, e, nameLen - 2) : "";
                int start = BitConverter.ToInt32(dir, e + 116); long size = BitConverter.ToUInt32(dir, e + 120);
                if (type == 5) { mini = Chain(start, fat, ss, Off); continue; }
                if (type != 2) continue;
                byte[] data;
                if (size < 4096 && mini != null)
                {
                    var ms = new MemoryStream();
                    for (int s = start, guard = 0; s >= 0 && s < miniFat.Count && guard++ < miniFat.Count; s = miniFat[s])
                        ms.Write(mini, s * mss, Math.Min(mss, mini.Length - s * mss));
                    data = ms.ToArray();
                }
                else data = Chain(start, fat, ss, Off);
                result[name] = data.Take((int)size).ToArray();
            }
            return result;
        }
    }
}
