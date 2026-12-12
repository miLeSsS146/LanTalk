// Dragging a message out of the chat into another program (WeChat, Claude, a folder...): its text, or the file or picture on this PC.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace LanTalk {

public static class DragOut {
    public enum Kind { None, Text, File, Busy, Gone } // Busy: still arriving; Gone: the file isn't on this PC (any more)

    public static Kind What(ChatMsg m, bool mine, Func<string, bool> exists) {
        if (m == null) return Kind.None;
        if (m.Kind == "file" || m.Op == "shot" && m.Path != null) {
            if (m.State == "recv") return Kind.Busy;
            if (m.Path == null || !mine && m.Kind == "file" && m.State != "ok" || !exists(m.Path)) return Kind.Gone;
            return Kind.File;
        }
        return m.Kind == "text" && !string.IsNullOrEmpty(m.Text) ? Kind.Text : Kind.None;
    }
    public static bool Exists(string p) { return p != null && (File.Exists(p) || Directory.Exists(p)); }

    [DllImport("shell32.dll")] static extern int SHCreateDataObject(IntPtr folder, uint count, IntPtr items, ComTypes.IDataObject inner, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object o);
    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref ComTypes.STGMEDIUM m);
    const short CF_TEXT = 1;

    // The shell's own data object: it keeps whatever is put in it, which the drag picture needs.
    // Without it (never seen) a plain WinForms one, and the drag has no picture.
    public static object Data(string text, string path) {
        ComTypes.IDataObject d = null;
        try { object o; Guid iid = typeof(ComTypes.IDataObject).GUID; if (SHCreateDataObject(IntPtr.Zero, 0, IntPtr.Zero, null, ref iid, out o) == 0) d = o as ComTypes.IDataObject; } catch (Exception) { d = null; }
        if (d == null) {
            DataObject w = new DataObject();
            if (text != null) w.SetText(text); else { w.SetData(DataFormats.FileDrop, new string[] { path }); w.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1))); }
            return w;
        }
        if (text != null) { Put(d, ClipData.CF_UNICODETEXT, Encoding.Unicode.GetBytes(text + "\0")); Put(d, CF_TEXT, Encoding.Default.GetBytes(text + "\0")); }
        else { Put(d, ClipData.CF_HDROP, ClipData.DropFiles(new string[] { path })); Put(d, ClipData.Id("Preferred DropEffect"), BitConverter.GetBytes(1)); } // copy, never move it out of LanTalk's folder
        return d;
    }
    static void Put(ComTypes.IDataObject d, short cf, byte[] b) {
        ComTypes.FORMATETC f = new ComTypes.FORMATETC(); f.cfFormat = cf; f.dwAspect = ComTypes.DVASPECT.DVASPECT_CONTENT; f.lindex = -1; f.tymed = ComTypes.TYMED.TYMED_HGLOBAL;
        ComTypes.STGMEDIUM m = ClipData.Global(b);
        try { d.SetData(ref f, ref m, true); } catch (Exception) { ReleaseStgMedium(ref m); throw; }
    }

    [StructLayout(LayoutKind.Sequential)] struct ShDragImage { public Size Size; public Point Offset; public IntPtr Bitmap; public int ColorKey; }
    [ComImport, Guid("4657278A-411B-11D2-839A-00C04FD918D0")] class DragDropHelper { }
    [ComImport, Guid("83E07D0D-0C5F-4163-BF1A-60B274051E40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDragSourceHelper2 { void InitializeFromBitmap(ref ShDragImage i, ComTypes.IDataObject d); void InitializeFromWindow(IntPtr w, ref Point p, ComTypes.IDataObject d); void SetFlags(int flags); }
    [ComImport, Guid("4657278B-411B-11D2-839A-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDropTargetHelper { void DragEnter(IntPtr w, ComTypes.IDataObject d, ref Point p, int effect); void DragLeave(); void DragOver(ref Point p, int effect); void Drop(ComTypes.IDataObject d, ref Point p, int effect); void Show(bool show); }
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, byte[] info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    // The picture that follows the mouse; offset: where the mouse is on it. False when Windows won't take it.
    public static bool SetImage(object data, Bitmap b, Point offset) {
        ComTypes.IDataObject d = data as ComTypes.IDataObject;
        if (d == null || data is DataObject) return false;
        IntPtr h = IntPtr.Zero;
        try {
            IDragSourceHelper2 s = (IDragSourceHelper2)new DragDropHelper();
            try { s.SetFlags(1); } catch (Exception) { } // DSH_ALLOWDROPDESCRIPTIONTEXT: Explorer may write "Copy to Desktop" under it
            ShDragImage i = new ShDragImage(); i.Size = b.Size; i.Offset = offset; i.Bitmap = h = Hbitmap(b); i.ColorKey = 0;
            if (h == IntPtr.Zero) return false;
            s.InitializeFromBitmap(ref i, d);
            h = IntPtr.Zero; // Windows owns it now
            return true;
        } catch (Exception) { return false; }
        finally { if (h != IntPtr.Zero) DeleteObject(h); }
    }
    // A bottom-up 32-bit DIB with premultiplied alpha, what the shell expects.
    static IntPtr Hbitmap(Bitmap b) {
        int w = b.Width, h = b.Height, row = w * 4;
        byte[] info = new byte[40];
        BitConverter.GetBytes(40).CopyTo(info, 0); BitConverter.GetBytes(w).CopyTo(info, 4); BitConverter.GetBytes(h).CopyTo(info, 8);
        BitConverter.GetBytes((short)1).CopyTo(info, 12); BitConverter.GetBytes((short)32).CopyTo(info, 14);
        IntPtr bits, hb = CreateDIBSection(IntPtr.Zero, info, 0, out bits, IntPtr.Zero, 0);
        if (hb == IntPtr.Zero) return hb;
        BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try {
            byte[] line = new byte[row];
            for (int y = 0; y < h; y++) { Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), line, 0, row); Marshal.Copy(line, 0, new IntPtr(bits.ToInt64() + (long)(h - 1 - y) * row), row); }
        } finally { b.UnlockBits(d); }
        return hb;
    }

    // LanTalk's own window as a drop target: shows the picture over it too (also for files dragged in from Explorer).
    static IDropTargetHelper target;
    public static object Current; // the data object of a drag that started here
    static ComTypes.IDataObject Com(IDataObject e) { return Current as ComTypes.IDataObject ?? e as ComTypes.IDataObject; }
    static IDropTargetHelper Target() { if (target == null) target = (IDropTargetHelper)new DragDropHelper(); return target; }
    public static void Enter(Control c, DragEventArgs e) { try { ComTypes.IDataObject d = Com(e.Data); Point p = new Point(e.X, e.Y); if (d != null) Target().DragEnter(c.Handle, d, ref p, (int)e.Effect); } catch (Exception) { } }
    public static void Over(DragEventArgs e) { try { Point p = new Point(e.X, e.Y); Target().DragOver(ref p, (int)e.Effect); } catch (Exception) { } }
    public static void Leave() { try { Target().DragLeave(); } catch (Exception) { } }
    public static void Drop(DragEventArgs e) { try { ComTypes.IDataObject d = Com(e.Data); Point p = new Point(e.X, e.Y); if (d != null) Target().Drop(d, ref p, (int)e.Effect); } catch (Exception) { } }
}
}
