// Shared clipboard, the network half. What is copied here is announced to the PCs that share theirs too;
// text goes along at once, pictures and files only when something over there pastes them.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace LanTalk {

// The other PC answered, and said no (it stopped sharing, the clipboard there changed, ...).
public class ClipRefused : IOException { public ClipRefused(string s) : base(s) { } }

public class ClipItem { public string P; public long S; public bool D; } // path relative to the copy ("a\\b.txt"), size, a folder

// What was copied on this PC.
public class ClipOffer {
    public string Id, Kind, Text;   // Kind: text | image | files
    public int W, H;
    public byte[] Png;
    public long Total;
    public readonly List<ClipItem> Items = new List<ClipItem>();
    public readonly List<string> Full = new List<string>(); // where each item is here, same order as Items
    public DateTime At = DateTime.UtcNow;
    public readonly HashSet<string> Told = new HashSet<string>(); // peers that have heard of it
}

// What another PC copied.
public class ClipIn {
    public string Id, From, FromName, Kind, Text;
    public int W, H;
    public long Total;
    public List<ClipItem> Items = new List<ClipItem>();
}

public partial class Node {
    public const int ClipTextMax = 1000000; // characters
    public event Action<ClipIn> ClipArrived;
    readonly object clipLock = new object();
    ClipOffer clipNow, clipBefore; // the one before stays readable, for a paste that is still going on

    public bool SharesClipWith(Peer p) { return Cfg.ShareClip && p.Clip && p.Online; }

    // Tells the PCs that share their clipboard what was just copied here.
    public void OfferClip(ClipOffer o) {
        if (!Cfg.ShareClip) return;
        o.Id = Util.NewId(); o.At = DateTime.UtcNow;
        lock (clipLock) { clipBefore = clipNow; clipNow = o; }
        List<Peer> to; lock (L) to = Cfg.Peers.Where(delegate (Peer p) { return p.Online && p.Clip; }).ToList();
        foreach (Peer p in to) { Peer peer = p; Run(delegate { TellClip(peer, o); }); }
    }
    public const int ClipCatchUpMinutes = 10;
    // A tablet is offline whenever its app is in the background, which is exactly when something gets copied for it.
    // When it is back, it hears of the last copy here if that is recent and it hasn't yet. PCs don't: one waking up
    // from sleep shouldn't get an old clipboard.
    void ClipCatchUp(string peerId) {
        Peer p = Find(peerId);
        ClipOffer o;
        lock (clipLock) o = clipNow;
        if (p == null || p.Device != "tablet" || !Cfg.ShareClip || o == null || (DateTime.UtcNow - o.At).TotalMinutes > ClipCatchUpMinutes) return;
        lock (clipLock) if (o.Told.Contains(p.Id)) return;
        Run(delegate { TellClip(p, o); });
    }
    Dictionary<string, object> ClipHeader(string type, string to, string id) {
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["t"] = type; d["id"] = id; d["from"] = Cfg.Id; d["name"] = Cfg.Name; d["port"] = Cfg.Port; d["to"] = to;
        return d;
    }
    void TellClip(Peer p, ClipOffer o) {
        try {
            string ip; int port; byte[] key;
            lock (L) { ip = p.Ip; port = p.Port; key = master; }
            using (Channel ch = Channel.Connect(ip, port, key)) {
                Dictionary<string, object> h = ClipHeader("clip", p.Id, o.Id);
                h["kind"] = o.Kind; h["text"] = o.Text ?? ""; h["w"] = o.W; h["h"] = o.H; h["total"] = o.Total;
                h["items"] = o.Items.Select(delegate (ClipItem i) { Dictionary<string, object> d = new Dictionary<string, object>(); d["p"] = i.P; d["s"] = i.S; d["d"] = i.D; return d; }).ToArray();
                ch.SendJson(h);
                ch.ReceiveJson();
                lock (clipLock) o.Told.Add(p.Id);
            }
        } catch (Exception) { } // offline, or it stopped sharing: the next copy tries again
    }

    void ServeClip(Channel ch, Dictionary<string, object> h, string from) {
        if (!Cfg.ShareClip) { Reply(ch, false, Lang.M("这台没有打开共享剪贴板", "this PC doesn't share its clipboard")); return; }
        Peer p = Find(from);
        if (p == null) return;
        ClipIn c = new ClipIn();
        c.Id = Util.Str(h, "id"); c.From = from; c.FromName = p.Name; c.Kind = Util.Str(h, "kind");
        c.W = (int)Math.Min(Util.Num(h, "w"), 100000); c.H = (int)Math.Min(Util.Num(h, "h"), 100000);
        if (c.Kind == "text") {
            c.Text = Util.Str(h, "text");
            if (c.Text.Length == 0 || c.Text.Length > ClipTextMax) { Reply(ch, false, BadList); return; }
        } else if (c.Kind == "files") {
            IEnumerable list = h.ContainsKey("items") ? h["items"] as IEnumerable : null;
            if (list == null) { Reply(ch, false, BadList); return; }
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object o in list) {
                Dictionary<string, object> f = o as Dictionary<string, object>;
                if (f == null || c.Items.Count >= MaxFiles) { Reply(ch, false, BadList); return; }
                ClipItem i = new ClipItem(); i.P = Util.SafeRelative(Util.Str(f, "p")); i.S = Util.Num(f, "s"); i.D = Util.Flag(f, "d");
                if (i.S < 0 || i.D && i.S != 0 || !seen.Add(i.P)) { Reply(ch, false, BadList); return; }
                c.Items.Add(i); c.Total += i.S;
            }
            if (c.Items.Count == 0 || c.Total != Util.Num(h, "total")) { Reply(ch, false, BadList); return; }
        } else if (c.Kind != "image") { Reply(ch, false, OldVersion); return; }
        lock (L) p.Clip = true;
        Reply(ch, true, null);
        Action<ClipIn> a = ClipArrived;
        if (a != null) a(c);
    }

    // Sends one picture or file of what was copied here: header {ok, size}, then its bytes from the offset on.
    void ServeClipGet(Channel ch, Dictionary<string, object> h, string from) {
        if (!Cfg.ShareClip || Find(from) == null) { Reply(ch, false, Lang.M("这台没有打开共享剪贴板", "this PC doesn't share its clipboard")); return; }
        string id = Util.Str(h, "id");
        ClipOffer o;
        lock (clipLock) o = clipNow != null && clipNow.Id == id ? clipNow : clipBefore != null && clipBefore.Id == id ? clipBefore : null;
        if (o == null) { Reply(ch, false, Lang.M("那台的剪贴板已经换了", "the clipboard over there has changed")); return; }
        int i = (int)Util.Num(h, "i"); long off = Util.Num(h, "off");
        Stream s = null;
        try {
            if (o.Kind == "image" && i == -1 && o.Png != null) s = new MemoryStream(o.Png, false);
            else if (o.Kind == "files" && i >= 0 && i < o.Items.Count && !o.Items[i].D) s = new FileStream(o.Full[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        } catch (Exception e) { Reply(ch, false, Msg.Of(e)); return; }
        if (s == null || off < 0 || off > s.Length) { if (s != null) s.Dispose(); Reply(ch, false, BadList); return; }
        using (s) {
            long size = s.Length;
            ch.SendJson(new { ok = true, size = size });
            s.Position = off;
            ch.Timeout = 60000;
            byte[] buf = new byte[Chunk];
            long left = size - off;
            while (left > 0 && !stopping) {
                int n = s.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0) break; // it got shorter: the other side notices the missing bytes
                ch.Send(buf, n);
                left -= n;
            }
        }
    }

    // Reads one picture (index -1) or file of what another PC copied, from the offset on.
    public Stream OpenClip(ClipIn c, int index, long offset, out long size) {
        Peer p = Find(c.From);
        if (p == null) throw new IOException(Lang.T("找不到那台电脑", "that PC is gone"));
        string ip; int port; byte[] key;
        lock (L) { ip = p.Ip; port = p.Port; key = master; }
        Channel ch = Channel.Connect(ip, port, key);
        try {
            Dictionary<string, object> h = ClipHeader("clipget", c.From, c.Id);
            h["i"] = index; h["off"] = offset;
            ch.SendJson(h);
            Dictionary<string, object> r = ch.ReceiveJson();
            if (!Util.Flag(r, "ok")) throw new ClipRefused(Msg.Wire(r, "err") ?? Lang.M("那台拒绝了", "the other PC said no"));
            size = Util.Num(r, "size");
            if (size < offset) throw new IOException(Lang.T("数据长度错误", "wrong data length"));
            return new ClipStream(ch, size - offset);
        } catch { ch.Dispose(); throw; }
    }

    class ClipStream : Stream {
        readonly Channel ch; long left; byte[] part; int at;
        public ClipStream(Channel c, long n) { ch = c; left = n; ch.Timeout = 30000; }
        public override int Read(byte[] buffer, int offset, int count) {
            if (left == 0 || count == 0) return 0;
            if (part == null || at == part.Length) {
                part = ch.Receive(); at = 0;
                if (part.Length == 0 || part.Length > left) throw new IOException(Lang.T("数据长度错误", "wrong data length"));
            }
            int n = Math.Min(count, part.Length - at);
            Buffer.BlockCopy(part, at, buffer, offset, n);
            at += n; left -= n;
            return n;
        }
        protected override void Dispose(bool disposing) { if (disposing) ch.Dispose(); base.Dispose(disposing); }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }
}
}
