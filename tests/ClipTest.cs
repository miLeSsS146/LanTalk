// Shared clipboard tests, part of Test.cs. The real Windows clipboard is never touched: the data object is asked directly.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace LanTalk {
static partial class Test {
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr h);
    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref ComTypes.STGMEDIUM m);

    static ComTypes.FORMATETC Fmt(short cf, ComTypes.TYMED t, int index) { ComTypes.FORMATETC f = new ComTypes.FORMATETC(); f.cfFormat = cf; f.dwAspect = ComTypes.DVASPECT.DVASPECT_CONTENT; f.lindex = index; f.tymed = t; return f; }
    static byte[] Bytes(ComTypes.IDataObject d, short cf) {
        ComTypes.FORMATETC f = Fmt(cf, ComTypes.TYMED.TYMED_HGLOBAL, -1); ComTypes.STGMEDIUM m;
        d.GetData(ref f, out m);
        try {
            IntPtr p = GlobalLock(m.unionmember); byte[] b = new byte[(int)GlobalSize(m.unionmember).ToUInt32()];
            Marshal.Copy(p, b, 0, b.Length); GlobalUnlock(m.unionmember);
            return b;
        } finally { ReleaseStgMedium(ref m); }
    }
    static void ClipTests(Node A, Node B) {
        int refusedHr;
        string ia = A.Cfg.Id, ib = B.Cfg.Id, work = Path.Combine(root, "剪贴板");
        Directory.CreateDirectory(work);
        List<ClipIn> got = new List<ClipIn>();
        B.ClipArrived += delegate (ClipIn c) { lock (got) got.Add(c); };
        Func<ClipIn> last = delegate { lock (got) return got.Count == 0 ? null : got[got.Count - 1]; };
        string told = "";
        Action<string, string> note = delegate (string h, string b) { told = h + " | " + b; };

        // what is read off the clipboard here, and what stays
        DataObject t = new DataObject(); t.SetData(DataFormats.UnicodeText, "复制的字");
        ClipOffer r = ClipHost.Read(t); Check(r != null && r.Kind == "text" && r.Text == "复制的字", "clip: text is read");
        t.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
        Check(ClipHost.Read(t) == null, "clip: what a password manager keeps out of history stays here");
        t = new DataObject(); t.SetData(DataFormats.UnicodeText, "x"); t.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        Check(ClipHost.Read(t) == null, "clip: what is excluded from monitors stays here");
        t = new DataObject(); t.SetData(DataFormats.UnicodeText, new string('x', Node.ClipTextMax + 1));
        Check(ClipHost.Read(t) == null, "clip: very long text stays here");

        Check(!A.Find(ib).Clip, "clip: off by default");
        A.Cfg.ShareClip = B.Cfg.ShareClip = true;
        Check(Until(delegate { return A.Find(ib).Clip && B.Find(ia).Clip; }, 10), "clip: sharing is announced");

        // text arrives at once
        ClipOffer o = new ClipOffer(); o.Kind = "text"; o.Text = "第一行\n\"引号\" $x";
        A.OfferClip(o);
        Check(Until(delegate { ClipIn c = last(); return c != null && c.Text == o.Text && c.FromName == "PC-A"; }, 5), "clip: copied text arrives");
        ComTypes.IDataObject d = new ClipData(B, last(), Path.Combine(work, "t"), note);
        Check(Encoding.Unicode.GetString(Bytes(d, ClipData.CF_UNICODETEXT)).TrimEnd('\0') == o.Text, "clip: text pastes");
        Check(d.QueryGetData(Fmt(ClipData.Id("CanIncludeInClipboardHistory"), ComTypes.TYMED.TYMED_HGLOBAL, -1)) == 0 && BitConverter.ToInt32(Bytes(d, ClipData.Id("CanIncludeInClipboardHistory")), 0) == 0, "clip: kept out of Win+V history");

        // a picture travels when pasted
        Bitmap pic = new Bitmap(40, 30); using (Graphics g = Graphics.FromImage(pic)) g.Clear(Color.Orange);
        o = new ClipOffer(); o.Kind = "image";
        Check(ClipHost.Prepare(o, pic) && o.W == 40 && o.H == 30 && o.Png.Length > 50, "clip: a picture becomes a PNG");
        A.OfferClip(o);
        Check(Until(delegate { ClipIn c = last(); return c != null && c.Kind == "image" && c.W == 40; }, 5), "clip: a copied picture is announced");
        ClipIn first = last();
        d = new ClipData(B, first, Path.Combine(work, "p"), note);
        Check(Bytes(d, ClipData.Id("PNG")).Take(o.Png.Length).SequenceEqual(o.Png), "clip: the picture pastes as PNG");
        byte[] dib = Bytes(d, ClipData.CF_DIB);
        Check(BitConverter.ToInt32(dib, 4) == 40 && BitConverter.ToInt32(dib, 8) == 30 && BitConverter.ToInt16(dib, 14) == 32, "clip: and as a bitmap");

        // small files: fetched into a folder of their own when pasted
        string src = Path.Combine(work, "源 文件夹"); Directory.CreateDirectory(Path.Combine(src, "子")); Directory.CreateDirectory(Path.Combine(src, "空"));
        File.WriteAllText(Path.Combine(src, "a.txt"), "甲乙丙"); byte[] rnd = Crypto.Random(300000); File.WriteAllBytes(Path.Combine(src, "子", "b.bin"), rnd);
        string one = Path.Combine(work, "单个.txt"); File.WriteAllText(one, "one");
        o = new ClipOffer(); o.Kind = "files"; o.Full.AddRange(new string[] { src, one });
        Check(ClipHost.Prepare(o, null) && o.Items.Count == 6 && o.Total == 300000 + 9 + 3, "clip: copied files are listed with what is in their folders (" + o.Items.Count + ")");
        A.OfferClip(o);
        Check(Until(delegate { ClipIn c = last(); return c != null && c.Kind == "files" && c.Items.Count == 6; }, 5), "clip: copied files are announced");
        d = new ClipData(B, last(), Path.Combine(work, "f"), note);
        Check(d.QueryGetData(Fmt(ClipData.CF_HDROP, ComTypes.TYMED.TYMED_HGLOBAL, -1)) == 0 && d.QueryGetData(Fmt(ClipData.Id("FileGroupDescriptorW"), ComTypes.TYMED.TYMED_HGLOBAL, -1)) != 0, "clip: small files paste anywhere");
        byte[] drop = Bytes(d, ClipData.CF_HDROP);
        string[] paths = Encoding.Unicode.GetString(drop, 20, drop.Length - 20).Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        Check(paths.Length == 2 && Directory.Exists(Path.Combine(paths[0], "空")) && File.ReadAllBytes(Path.Combine(paths[0], "子", "b.bin")).SequenceEqual(rnd) && File.ReadAllText(paths[1]) == "one", "clip: small files are fetched when pasted: " + string.Join(" ; ", paths));

        // big files: fetched the same way, with the progress counted; giving up leaves nothing behind
        ClipData.WindowAfter = int.MaxValue; // no window in the tests
        string bigFile = Path.Combine(work, "大.bin"); byte[] big = Crypto.Random(40 * 1024 * 1024 + 17); File.WriteAllBytes(bigFile, big);
        o = new ClipOffer(); o.Kind = "files"; o.Full.AddRange(new string[] { bigFile, src });
        ClipHost.Prepare(o, null); A.OfferClip(o);
        Check(Until(delegate { ClipIn c = last(); return c != null && c.Kind == "files" && c.Total > 40000000; }, 5), "clip: big files are announced");
        ClipData bd = new ClipData(B, last(), Path.Combine(work, "g"), note);
        d = bd;
        Check(d.QueryGetData(Fmt(ClipData.CF_HDROP, ComTypes.TYMED.TYMED_HGLOBAL, -1)) == 0, "clip: big files paste anywhere too");
        drop = Bytes(d, ClipData.CF_HDROP);
        paths = Encoding.Unicode.GetString(drop, 20, drop.Length - 20).Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        Check(paths.Length == 2 && File.ReadAllBytes(paths[0]).SequenceEqual(big) && bd.Done == bd.Total && bd.Count == 3 && bd.NowAt == 3, "clip: a big file is fetched when pasted, and counted as it goes (" + bd.Done + "/" + bd.Total + ")");
        told = "";
        bd = new ClipData(B, last(), Path.Combine(work, "h"), note); d = bd;
        Thread giveUp = new Thread(delegate () { Until(delegate { return bd.Done > 0; }, 10); bd.Cancel(); }); giveUp.Start();
        refusedHr = 0; try { Bytes(d, ClipData.CF_HDROP); } catch (COMException e) { refusedHr = e.ErrorCode; }
        giveUp.Join();
        Check(refusedHr == unchecked((int)0x80004004) && !Directory.Exists(Path.Combine(work, "h")) && told == "", "clip: a paste given up on pastes nothing, leaves nothing and says nothing");
        ClipData.WindowAfter = 700;

        // what can't be pasted
        o = new ClipOffer(); o.Kind = "text"; o.Text = "后来的"; A.OfferClip(o);
        Until(delegate { ClipIn c = last(); return c != null && c.Text == "后来的"; }, 5);
        d = new ClipData(B, first, Path.Combine(work, "old"), note);
        bool refused = false; try { Bytes(d, ClipData.Id("PNG")); } catch (COMException) { refused = true; }
        Check(refused && told.Contains("已经换了"), "clip: an old picture isn't pasted, and it says why: " + told);
        told = ""; A.Cfg.ShareClip = false;
        d = new ClipData(B, last(), Path.Combine(work, "off"), note);
        ClipIn fake = new ClipIn(); fake.Id = Util.NewId(); fake.From = ia; fake.FromName = "PC-A"; fake.Kind = "image";
        refused = false; try { Bytes(new ClipData(B, fake, Path.Combine(work, "off"), note), ClipData.Id("PNG")); } catch (COMException) { refused = true; }
        Check(refused && told.Contains("没有打开共享剪贴板"), "clip: nothing is read from a PC that stopped sharing: " + told);
        int before; lock (got) before = got.Count;
        o = new ClipOffer(); o.Kind = "text"; o.Text = "不该到"; A.OfferClip(o);
        A.Cfg.ShareClip = true; B.Cfg.ShareClip = false;
        o = new ClipOffer(); o.Kind = "text"; o.Text = "也不该到"; A.OfferClip(o);
        Thread.Sleep(1500);
        lock (got) Check(got.Count == before, "clip: nothing is sent or taken when one side doesn't share");
        B.Cfg.ShareClip = true;

        // a forged offer and request
        Dictionary<string, object> rr;
        using (Channel ch = Channel.Connect("127.0.0.1", B.Cfg.Port, Crypto.Master(B.Code))) {
            ch.SendJson(new { t = "clip", id = Util.NewId(), from = ia, name = "PC-A", port = A.Cfg.Port, to = ib, kind = "files", total = 1, items = new object[] { new { p = "..\\..\\evil.txt", s = 1, d = false } } });
            rr = ch.ReceiveJson();
        }
        Check(Util.Flag(rr, "ok") && Until(delegate { ClipIn c = last(); return c != null && c.Items.Count == 1 && c.Items[0].P == "evil.txt"; }, 5), "clip: paths from the other PC stay inside the folder");
        o = new ClipOffer(); o.Kind = "files"; o.Full.Add(one); ClipHost.Prepare(o, null); A.OfferClip(o);
        Until(delegate { ClipIn c = last(); return c != null && c.Items.Count == 1 && c.Items[0].P == "单个.txt"; }, 5);
        using (Channel ch = Channel.Connect("127.0.0.1", A.Cfg.Port, Crypto.Master(A.Code))) {
            ch.SendJson(new { t = "clipget", id = last().Id, from = ib, name = "PC-B", port = B.Cfg.Port, to = ia, i = 5, off = 0 });
            rr = ch.ReceiveJson();
        }
        Check(!Util.Flag(rr, "ok"), "clip: only what was copied can be read");
        A.Cfg.ShareClip = B.Cfg.ShareClip = false;
    }
}
}
