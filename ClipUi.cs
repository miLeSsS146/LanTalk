// Shared clipboard, the Windows half: notices a copy here and announces it (Clip.cs), and puts what another PC
// copied on this clipboard as a promise. Pictures and files are fetched only when a program pastes them; files land in
// a folder of their own first, while the program waits. (Explorer can't be fed file by file through the clipboard: Windows
// passes on no request for one file of several, so streaming straight into a copy doesn't work.)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace LanTalk {

// Lives on a thread of its own, so a paste that waits for the network never holds up the window.
public class ClipHost : Form {
    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("ole32.dll")] static extern int OleSetClipboard(ComTypes.IDataObject d);
    [DllImport("ole32.dll")] static extern int OleFlushClipboard();
    [DllImport("ole32.dll")] static extern int OleIsCurrentClipboard(ComTypes.IDataObject d);
    const int WM_CLIPBOARDUPDATE = 0x031D;

    readonly Node node;
    readonly Action<string, string> note;
    readonly string temp;
    readonly System.Windows.Forms.Timer settle = new System.Windows.Forms.Timer();
    ClipData shown;

    ClipHost(Node n, Action<string, string> say) {
        node = n; note = say; temp = Path.Combine(n.DataDir, "clip");
        ShowInTaskbar = false; FormBorderStyle = FormBorderStyle.None; Opacity = 0;
        Application.OleRequired();
        try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        settle.Interval = 200; // programs often put several formats on one after another
        settle.Tick += delegate { settle.Stop(); Look(); };
        IntPtr h = Handle;
        AddClipboardFormatListener(h);
        node.ClipArrived += delegate (ClipIn c) { try { BeginInvoke((MethodInvoker)delegate { Put(c); }); } catch (InvalidOperationException) { } };
    }
    public static ClipHost Start(Node n, Action<string, string> say) {
        ClipHost host = null;
        ManualResetEvent up = new ManualResetEvent(false);
        Thread t = new Thread(delegate () { host = new ClipHost(n, say); up.Set(); Application.Run(); });
        t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Name = "clipboard"; t.Start();
        up.WaitOne();
        return host;
    }
    public void Stop() {
        try { BeginInvoke((MethodInvoker)delegate { RemoveClipboardFormatListener(Handle); if (shown != null && OleIsCurrentClipboard(shown) == 0) Clipboard.Clear(); Application.ExitThread(); }); } catch (InvalidOperationException) { }
    }
    protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }
    protected override void WndProc(ref Message m) {
        if (m.Msg == WM_CLIPBOARDUPDATE) { settle.Stop(); settle.Start(); }
        base.WndProc(ref m);
    }

    static bool OwnedHere() {
        IntPtr w = GetClipboardOwner(); uint pid;
        return w != IntPtr.Zero && GetWindowThreadProcessId(w, out pid) != 0 && pid == (uint)Process.GetCurrentProcess().Id;
    }
    void Look() {
        if (!node.Cfg.ShareClip || !node.Peers().Any(delegate (Peer p) { return p.Online && p.Clip; })) return;
        if (OwnedHere()) return; // put here by LanTalk: what came from another PC, the pairing code, ...
        IDataObject d = null;
        for (int i = 0; i < 4 && d == null; i++) try { d = Clipboard.GetDataObject(); } catch (ExternalException) { Thread.Sleep(50); }
        ClipOffer o;
        try { o = Read(d); } catch (Exception) { return; }
        if (o == null) return;
        Bitmap pic = o.Kind == "image" && o.Png == null ? GetPicture(d) : null;
        ThreadPool.QueueUserWorkItem(delegate { try { if (Prepare(o, pic)) node.OfferClip(o); } catch (Exception) { } finally { if (pic != null) pic.Dispose(); } });
    }
    static Bitmap GetPicture(IDataObject d) { try { Image i = d.GetData(DataFormats.Bitmap, true) as Image; return i == null ? null : new Bitmap(i); } catch (Exception) { return null; } }

    // What is on the clipboard, without the slow part. Null for nothing to share, and for what must stay here.
    public static ClipOffer Read(IDataObject d) {
        if (d == null) return null;
        if (d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || d.GetDataPresent("Clipboard Viewer Ignore")) return null; // password managers mark theirs so
        foreach (string f in new string[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            if (d.GetDataPresent(f)) { MemoryStream s = d.GetData(f) as MemoryStream; if (s != null && s.Length >= 4 && BitConverter.ToInt32(s.ToArray(), 0) == 0) return null; }
        ClipOffer o = new ClipOffer();
        if (d.GetDataPresent(DataFormats.FileDrop)) {
            string[] paths = d.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0) return null;
            o.Kind = "files"; o.Full.AddRange(paths);
        } else if (d.GetDataPresent(DataFormats.UnicodeText)) {
            o.Kind = "text"; o.Text = d.GetData(DataFormats.UnicodeText) as string;
            if (string.IsNullOrEmpty(o.Text) || o.Text.Length > Node.ClipTextMax) return null;
        } else if (d.GetDataPresent("PNG")) {
            MemoryStream s = d.GetData("PNG") as MemoryStream;
            o.Kind = "image";
            if (s != null) o.Png = s.ToArray();
        } else if (d.GetDataPresent(DataFormats.Bitmap)) o.Kind = "image";
        else return null;
        return o;
    }
    // The slow part, away from the window: files listed with what is in their folders, the picture made a PNG.
    public static bool Prepare(ClipOffer o, Bitmap pic) {
        if (o.Kind == "files") {
            List<string> tops = new List<string>(o.Full); o.Full.Clear();
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string t in tops) {
                string full = Path.GetFullPath(t).TrimEnd('\\'), name = Path.GetFileName(full);
                if (name.Length == 0 || !names.Add(name)) return false; // a whole drive, or two of the same name
                if (File.Exists(full)) Add(o, full, name, false);
                else if (Directory.Exists(full)) { Add(o, full, name, true); if (!Walk(o, full, name)) return false; }
            }
            return o.Items.Count > 0;
        }
        if (o.Kind == "image") {
            if (o.Png == null) {
                if (pic == null) return false;
                using (MemoryStream s = new MemoryStream()) { pic.Save(s, ImageFormat.Png); o.Png = s.ToArray(); }
            }
            if (o.Png.Length < 24) return false;
            o.W = (o.Png[16] << 24) | (o.Png[17] << 16) | (o.Png[18] << 8) | o.Png[19]; o.H = (o.Png[20] << 24) | (o.Png[21] << 16) | (o.Png[22] << 8) | o.Png[23];
            return true;
        }
        return o.Kind == "text";
    }
    static void Add(ClipOffer o, string full, string rel, bool dir) {
        ClipItem i = new ClipItem(); i.P = rel; i.D = dir; i.S = dir ? 0 : new FileInfo(full).Length;
        o.Items.Add(i); o.Full.Add(full); o.Total += i.S;
    }
    static bool Walk(ClipOffer o, string full, string rel) {
        foreach (string f in Directory.GetFiles(full)) { if (o.Items.Count >= Node.MaxFiles) return false; Add(o, f, rel + "\\" + Path.GetFileName(f), false); }
        foreach (string d in Directory.GetDirectories(full)) {
            if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; // junctions could loop
            if (o.Items.Count >= Node.MaxFiles) return false;
            Add(o, d, rel + "\\" + Path.GetFileName(d), true);
            if (!Walk(o, d, rel + "\\" + Path.GetFileName(d))) return false;
        }
        return true;
    }

    // What another PC copied goes on the clipboard here; the old fetched files go.
    void Put(ClipIn c) {
        if (!node.Cfg.ShareClip) return;
        try {
            if (Directory.Exists(temp)) foreach (string d in Directory.GetDirectories(temp)) try { Directory.Delete(d, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        } catch (IOException) { }
        ClipData data = new ClipData(node, c, Path.Combine(temp, c.Id.Substring(0, 8)), note);
        for (int i = 0; i < 5; i++) { if (OleSetClipboard(data) == 0) break; Thread.Sleep(60); }
        shown = data;
        if (c.Kind == "text") OleFlushClipboard(); // stays after LanTalk quits
    }
}

// The clipboard's view of what another PC copied. Text is here already; the rest is fetched when asked for.
[ComVisible(true)]
public class ClipData : ComTypes.IDataObject {
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref ComTypes.STGMEDIUM m);
    const int DV_E_FORMATETC = unchecked((int)0x80040064), E_ABORT = unchecked((int)0x80004004), E_FAIL = unchecked((int)0x80004005), E_NOTIMPL = unchecked((int)0x80004001), OLE_E_ADVISENOTSUPPORTED = unchecked((int)0x80040003), DATA_S_SAMEFORMATETC = 0x00040130;
    public const short CF_UNICODETEXT = 13, CF_DIB = 8, CF_HDROP = 15;

    readonly Node node;
    readonly ClipIn c;
    readonly string folder;
    readonly Action<string, string> note;
    readonly List<ComTypes.FORMATETC> formats = new List<ComTypes.FORMATETC>();
    byte[] png;
    string[] fetched;
    bool told, fetching;
    volatile bool cancel;
    // How the fetching of files goes, for the window that shows it.
    public long Done, Total; public string Now = ""; public int NowAt, Count;
    public static int WindowAfter = 700; // ms; a quick paste shows nothing

    public ClipData(Node n, ClipIn clip, string dir, Action<string, string> say) {
        node = n; c = clip; folder = dir; note = say;
        if (c.Kind == "text") Offer(CF_UNICODETEXT, ComTypes.TYMED.TYMED_HGLOBAL);
        else if (c.Kind == "image") { Offer(Id("PNG"), ComTypes.TYMED.TYMED_HGLOBAL); Offer(CF_DIB, ComTypes.TYMED.TYMED_HGLOBAL); }
        else { Offer(CF_HDROP, ComTypes.TYMED.TYMED_HGLOBAL); Offer(Id("Preferred DropEffect"), ComTypes.TYMED.TYMED_HGLOBAL); }
        foreach (string f in new string[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard", "ExcludeClipboardContentFromMonitorProcessing" }) Offer(Id(f), ComTypes.TYMED.TYMED_HGLOBAL); // keeps it out of Win+V history and other monitors
    }
    public static short Id(string name) { return (short)DataFormats.GetFormat(name).Id; }
    void Offer(short cf, ComTypes.TYMED t) { ComTypes.FORMATETC f = new ComTypes.FORMATETC(); f.cfFormat = cf; f.dwAspect = ComTypes.DVASPECT.DVASPECT_CONTENT; f.lindex = -1; f.tymed = t; formats.Add(f); }
    bool Has(ComTypes.FORMATETC f) { return formats.Exists(delegate (ComTypes.FORMATETC x) { return x.cfFormat == f.cfFormat && (x.tymed & f.tymed) != 0; }); }

    public void GetData(ref ComTypes.FORMATETC f, out ComTypes.STGMEDIUM m) {
        m = new ComTypes.STGMEDIUM();
        if (!Has(f)) throw new COMException("format", DV_E_FORMATETC);
        short cf = f.cfFormat;
        try {
            if (cf == CF_UNICODETEXT) m = Global(Encoding.Unicode.GetBytes(c.Text + "\0"));
            else if (cf == Id("PNG")) m = Global(Picture());
            else if (cf == CF_DIB) m = Global(Dib(Picture()));
            else if (cf == CF_HDROP) m = Global(DropFiles(Files()));
            else if (cf == Id("Preferred DropEffect")) m = Global(BitConverter.GetBytes(1)); // copy
            else m = Global(BitConverter.GetBytes(0)); // the markers
        } catch (COMException) { throw; }
        catch (OperationCanceledException) { throw new COMException("cancelled", E_ABORT); } // the person said so: no note
        catch (Exception e) { Failed(e); throw new COMException(e.Message, E_FAIL); }
    }
    internal void Failed(Exception e) {
        if (told || note == null) return;
        told = true;
        if (e is ClipRefused) note(Lang.T("贴不了", "Can't paste"), e.Message);
        else note(Lang.T("贴不了：{0} 没有响应", "Can't paste: {0} isn't answering", c.FromName), Lang.T("剪贴板里的内容还在 {0} 上，它可能关机或睡眠了。", "What was copied is still on {0}, which may be off or asleep.", c.FromName));
    }
    internal Node Node { get { return node; } }
    internal ClipIn Clip { get { return c; } }

    byte[] Picture() {
        if (png != null) return png;
        long size;
        using (Stream s = node.OpenClip(c, -1, 0, out size)) {
            if (size > 512L * 1024 * 1024) throw new IOException(Lang.T("图片太大", "the picture is too big"));
            byte[] b = new byte[size]; int got = 0;
            while (got < b.Length) { int n = s.Read(b, got, b.Length - got); if (n <= 0) throw new EndOfStreamException(); got += n; }
            return png = b;
        }
    }
    static byte[] Dib(byte[] p) {
        using (MemoryStream ms = new MemoryStream(p)) using (Bitmap src = new Bitmap(ms)) using (Bitmap b = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb)) {
            using (Graphics g = Graphics.FromImage(b)) g.DrawImage(src, 0, 0, src.Width, src.Height);
            int w = b.Width, h = b.Height, row = w * 4;
            byte[] o = new byte[40 + row * h];
            BitConverter.GetBytes(40).CopyTo(o, 0); BitConverter.GetBytes(w).CopyTo(o, 4); BitConverter.GetBytes(h).CopyTo(o, 8); // bottom-up
            BitConverter.GetBytes((short)1).CopyTo(o, 12); BitConverter.GetBytes((short)32).CopyTo(o, 14); BitConverter.GetBytes(row * h).CopyTo(o, 20);
            BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { for (int y = 0; y < h; y++) Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), o, 40 + (h - 1 - y) * row, row); }
            finally { b.UnlockBits(d); }
            return o;
        }
    }
    // Files: all fetched into a folder of their own, then handed over like any copied files. The program that pastes
    // waits meanwhile; when it takes a moment, a window shows how far it got and lets the person give up.
    string[] Files() {
        if (fetched != null) return fetched;
        if (fetching) throw new COMException("busy", E_FAIL); // asked again while the window is up
        fetching = true;
        try {
            string root = Path.GetFullPath(folder);
            Exception error = null;
            cancel = false; Done = 0; Total = c.Total; Count = c.Items.Count(delegate (ClipItem it) { return !it.D; });
            Thread t = new Thread(delegate () { try { Fetch(root); } catch (Exception e) { error = e; } });
            t.IsBackground = true; t.Start();
            if (!t.Join(WindowAfter)) {
                using (ClipWait w = new ClipWait(this, c.FromName)) { w.Done = delegate { return !t.IsAlive; }; w.ShowDialog(); }
                t.Join();
            }
            if (cancel || error != null) { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            if (cancel) throw new OperationCanceledException();
            if (error != null) throw error;
            return fetched = c.Items.Where(delegate (ClipItem it) { return it.P.IndexOf('\\') < 0; }).Select(delegate (ClipItem it) { return Path.Combine(root, it.P); }).ToArray();
        } finally { fetching = false; }
    }
    public void Cancel() { cancel = true; }
    void Fetch(string root) {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        byte[] buf = new byte[256 * 1024];
        for (int i = 0; i < c.Items.Count; i++) {
            ClipItem it = c.Items[i];
            string dest = Path.GetFullPath(Path.Combine(root, it.P));
            if (!dest.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) throw new IOException(Lang.T("非法路径", "illegal path"));
            if (it.D) { Directory.CreateDirectory(dest); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            Now = Path.GetFileName(it.P); NowAt++;
            long size;
            using (Stream s = node.OpenClip(c, i, 0, out size)) using (FileStream fs = new FileStream(dest, FileMode.CreateNew, FileAccess.Write)) {
                long got = 0; int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) {
                    if (cancel) throw new OperationCanceledException();
                    fs.Write(buf, 0, n); got += n; Done += n;
                }
                if (got != size) throw new EndOfStreamException();
            }
        }
    }
    internal static byte[] DropFiles(string[] paths) {
        byte[] names = Encoding.Unicode.GetBytes(string.Join("\0", paths) + "\0\0"), o = new byte[20 + names.Length];
        BitConverter.GetBytes(20).CopyTo(o, 0); BitConverter.GetBytes(1).CopyTo(o, 16); // offset of the names; wide
        names.CopyTo(o, 20);
        return o;
    }
    internal static ComTypes.STGMEDIUM Global(byte[] b) {
        IntPtr h = GlobalAlloc(0x0042, new UIntPtr((uint)Math.Max(b.Length, 1))); // moveable, zeroed
        if (h == IntPtr.Zero) throw new OutOfMemoryException();
        IntPtr p = GlobalLock(h);
        try { Marshal.Copy(b, 0, p, b.Length); } finally { GlobalUnlock(h); }
        ComTypes.STGMEDIUM m = new ComTypes.STGMEDIUM(); m.tymed = ComTypes.TYMED.TYMED_HGLOBAL; m.unionmember = h; m.pUnkForRelease = null;
        return m;
    }

    public int QueryGetData(ref ComTypes.FORMATETC f) { return Has(f) ? 0 : DV_E_FORMATETC; }
    public ComTypes.IEnumFORMATETC EnumFormatEtc(ComTypes.DATADIR d) { if (d != ComTypes.DATADIR.DATADIR_GET) throw new COMException("set", E_NOTIMPL); return new FormatList(formats.ToArray()); }
    public int GetCanonicalFormatEtc(ref ComTypes.FORMATETC i, out ComTypes.FORMATETC o) { o = i; o.ptd = IntPtr.Zero; return DATA_S_SAMEFORMATETC; }
    public void GetDataHere(ref ComTypes.FORMATETC f, ref ComTypes.STGMEDIUM m) { throw new COMException("here", E_NOTIMPL); }
    public void SetData(ref ComTypes.FORMATETC f, ref ComTypes.STGMEDIUM m, bool release) { if (release) ReleaseStgMedium(ref m); } // Explorer reports how the paste went; nothing to do with it
    public int DAdvise(ref ComTypes.FORMATETC f, ComTypes.ADVF a, ComTypes.IAdviseSink s, out int conn) { conn = 0; return OLE_E_ADVISENOTSUPPORTED; }
    public void DUnadvise(int conn) { throw new COMException("advise", OLE_E_ADVISENOTSUPPORTED); }
    public int EnumDAdvise(out ComTypes.IEnumSTATDATA e) { e = null; return OLE_E_ADVISENOTSUPPORTED; }

    class FormatList : ComTypes.IEnumFORMATETC {
        readonly ComTypes.FORMATETC[] all; int at;
        public FormatList(ComTypes.FORMATETC[] a) { all = a; }
        public int Next(int n, ComTypes.FORMATETC[] o, int[] got) {
            int k = 0;
            while (k < n && at < all.Length) o[k++] = all[at++];
            if (got != null && got.Length > 0) got[0] = k;
            return k == n ? 0 : 1;
        }
        public int Skip(int n) { at = Math.Min(all.Length, at + n); return at < all.Length ? 0 : 1; }
        public int Reset() { at = 0; return 0; }
        public void Clone(out ComTypes.IEnumFORMATETC e) { FormatList l = new FormatList(all); l.at = at; e = l; }
    }
}

// Shows how a paste of files goes while the program that pastes waits for them.
public class ClipWait : Form {
    readonly ClipData d;
    readonly Label head = new Label(), file = new Label(), amount = new Label(), left = new Label(), hint = new Label();
    readonly Control bar = new Control();
    readonly RButton cancel = RButton.Outline("");
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
    readonly DateTime start = DateTime.UtcNow;
    public Func<bool> Done;

    public ClipWait(ClipData data, string from) {
        d = data;
        Text = Lang.T("LanTalk 剪贴板", "LanTalk clipboard"); Icon = Theme.AppIcon(); Font = Theme.Body; BackColor = Theme.Back; ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; TopMost = true; ShowInTaskbar = true; StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(Theme.S(460), Theme.S(206));
        Panel tile = new Panel(); tile.SetBounds(Theme.S(24), Theme.S(20), Theme.S(36), Theme.S(36));
        tile.Paint += delegate (object s, PaintEventArgs e) {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Theme.Fill(e.Graphics, new Rectangle(0, 0, tile.Width - 1, tile.Height - 1), Theme.S(9), Theme.AgentFill, Color.Empty);
            TextRenderer.DrawText(e.Graphics, "\uE896", Theme.Glyph, new Rectangle(0, 0, tile.Width, tile.Height), Theme.AccentText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding); // download
        };
        head.Text = Lang.T("正在从 {0} 取文件，传完就粘贴", "Fetching files from {0}; they paste when done", from); head.Font = Theme.Bold; head.SetBounds(Theme.S(72), Theme.S(18), Theme.S(370), Theme.S(22));
        file.Font = Theme.Small; file.ForeColor = Theme.Dim; file.AutoEllipsis = true; file.SetBounds(Theme.S(72), Theme.S(40), Theme.S(370), Theme.S(20));
        bar.SetBounds(Theme.S(24), Theme.S(72), Theme.S(412), Theme.S(8));
        bar.Paint += delegate (object s, PaintEventArgs e) {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.Clear(Theme.Back);
            Theme.Fill(e.Graphics, new Rectangle(0, 0, bar.Width - 1, bar.Height - 1), bar.Height, Theme.Line, Color.Empty);
            int w = d.Total > 0 ? (int)Math.Min(bar.Width - 1, (bar.Width - 1) * (double)d.Done / d.Total) : 0;
            if (w >= bar.Height) Theme.Fill(e.Graphics, new Rectangle(0, 0, w, bar.Height - 1), bar.Height, Theme.Accent, Color.Empty);
        };
        amount.Font = Theme.Small; amount.ForeColor = Theme.Soft; amount.SetBounds(Theme.S(24), Theme.S(88), Theme.S(250), Theme.S(20));
        left.Font = Theme.Small; left.ForeColor = Theme.Dim; left.TextAlign = ContentAlignment.TopRight; left.SetBounds(Theme.S(236), Theme.S(88), Theme.S(200), Theme.S(20));
        hint.Text = Lang.T("粘贴的程序会等它传完；取消就不贴了。", "The program you paste into waits for it; cancel, and nothing is pasted."); hint.Font = Theme.Small; hint.ForeColor = Theme.Dim;
        hint.SetBounds(Theme.S(24), Theme.S(158), Theme.S(300), Theme.S(36)); hint.TextAlign = ContentAlignment.MiddleLeft;
        cancel.Text = Lang.T("取消", "Cancel"); cancel.SetBounds(Theme.S(340), Theme.S(152), Theme.S(96), Theme.S(38));
        cancel.Click += delegate { d.Cancel(); cancel.Enabled = false; };
        CancelButton = cancel;
        FormClosing += delegate (object s, FormClosingEventArgs e) { if (!Done()) { d.Cancel(); e.Cancel = true; } }; // closed by hand: same as Cancel, gone once the fetch stops
        Controls.AddRange(new Control[] { tile, head, file, bar, amount, left, hint, cancel });
        tick.Interval = 150; tick.Tick += delegate { if (Done != null && Done()) { tick.Stop(); Close(); return; } Refresh2(); };
        Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        Refresh2();
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.Chrome(this, Theme.Back); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); tick.Start(); }
    public void Refresh2() {
        file.Text = d.Count > 1 ? Lang.T("{0} · 第 {1} 个，共 {2} 个", "{0} · {1} of {2}", d.Now, d.NowAt, d.Count) : d.Now;
        amount.Text = Util.SizeText(d.Done) + " / " + Util.SizeText(d.Total);
        double secs = (DateTime.UtcNow - start).TotalSeconds + 0.7, rate = d.Done / Math.Max(secs, 0.1);
        left.Text = d.Done > 0 && rate > 0 ? Lang.T("还要约 {0} 秒", "about {0} s left", Math.Max(1, (int)Math.Ceiling((d.Total - d.Done) / rate))) : "";
        bar.Invalidate();
    }
    protected override void Dispose(bool disposing) { if (disposing) tick.Dispose(); base.Dispose(disposing); }
}
}
