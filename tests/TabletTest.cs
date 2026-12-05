// Tablets joining with a one-time code, and the QR code that carries it. Part of Test.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;

namespace LanTalk {
static partial class Test {
    // A tablet that asks to join: returns the reply, or null when the PC hangs up.
    static Dictionary<string, object> Join(int port, string code, string id, string name) {
        try {
            using (Channel ch = Channel.Connect("127.0.0.1", port, Node.JoinKeyOf(code), Channel.JoinMagic)) {
                ch.Timeout = 20000;
                ch.SendJson(new { t = "join", id = id, name = name, device = "tablet", port = 47939 });
                return ch.ReceiveJson();
            }
        } catch (Exception) { return null; }
    }

    static void TabletTests(string code) {
        // QR: the worked example of ISO/IEC 18004 (version 1-M, "01234567"), then the structure of a real code
        byte[] data = { 0x10, 0x20, 0x0C, 0x56, 0x61, 0x80, 0xEC, 0x11, 0xEC, 0x11, 0xEC, 0x11, 0xEC, 0x11, 0xEC, 0x11 };
        Check(Qr.Rs(data, 10).SequenceEqual(new byte[] { 0xA5, 0x24, 0xD4, 0xC1, 0xED, 0x36, 0xC7, 0x87, 0x2C, 0x55 }), "qr: Reed-Solomon bytes match the standard's example");
        Check(Qr.FormatBits(5) == 0x40CE && Qr.FormatBits(0) == 0x5412, "qr: format bits for level M");
        string payload = "LANTALK-JOIN:1:K7QM3XPA:47820:192.168.1.56,10.0.0.8";
        bool[,] m = Qr.Encode(payload); int n = m.GetLength(0);
        Func<int, int, bool> finder = delegate (int r0, int c0) {
            for (int y = 0; y < 7; y++) for (int x = 0; x < 7; x++) { int d = Math.Max(Math.Abs(y - 3), Math.Abs(x - 3)); if (m[r0 + y, c0 + x] != (d != 2)) return false; }
            return true;
        };
        int fmt = 0; for (int i = 0; i <= 5; i++) if (m[i, 8]) fmt |= 1 << i;
        if (m[7, 8]) fmt |= 1 << 6; if (m[8, 8]) fmt |= 1 << 7; if (m[8, 7]) fmt |= 1 << 8; for (int i = 9; i < 15; i++) if (m[8, 14 - i]) fmt |= 1 << i;
        int fmt2 = 0; for (int i = 0; i < 8; i++) if (m[8, n - 1 - i]) fmt2 |= 1 << i; for (int i = 8; i < 15; i++) if (m[n - 15 + i, 8]) fmt2 |= 1 << i;
        Check(n == 33 && finder(0, 0) && finder(0, n - 7) && finder(n - 7, 0) && m[n - 8, 8], "qr: version 4 for a join code with two addresses, finder patterns in place");
        Check(Enumerable.Range(0, 8).Any(delegate (int k) { return Qr.FormatBits(k) == fmt; }) && fmt == fmt2, "qr: both copies of the format information agree");
        bool threw = false; try { Qr.Encode(new string('x', Qr.MaxBytes + 1)); } catch (ArgumentException) { threw = true; }
        Check(threw && Qr.Encode(new string('x', Qr.MaxBytes)).GetLength(0) == 57, "qr: up to " + Qr.MaxBytes + " bytes, version 10");

        Node P = Make("台式机-平板", 47931, code);
        P.Start();
        List<JoinRequest> asks = new List<JoinRequest>(); bool allow = true; int changed = 0;
        P.JoinAsked += delegate (JoinRequest q) { lock (asks) asks.Add(q); q.Decide(allow); };
        P.JoinChanged += delegate { Interlocked.Increment(ref changed); };
        string tab = Util.NewId();
        Check(Join(47931, "AAAA-BBBB", tab, "平板") == null, "join: with no code on offer the PC hangs up");

        JoinOffer o = P.OfferJoin();
        Check(o.Code.Length == 9 && o.Code[4] == '-' && o.Payload == "LANTALK-JOIN:1:" + o.Code.Replace("-", "") + ":47931:127.0.0.1" && Qr.Encode(o.Payload).GetLength(0) > 0, "join: one-time code and QR text: " + o.Payload);
        Dictionary<string, object> r = Join(47931, o.Code, tab, "MatePad Air");
        Check(r != null && Util.Flag(r, "ok") && Util.Str(r, "code") == code && Util.Str(r, "id") == P.Cfg.Id && asks.Count == 1 && asks[0].Name == "MatePad Air" && asks[0].Ip == "127.0.0.1", "join: right code + Allow hands over the pairing code");
        Check(Until(delegate { return P.Tablets().Exists(delegate (Peer p) { return p.Id == tab && p.Name == "MatePad Air"; }); }, 3) && changed >= 1, "join: the tablet is in the list right away, as a tablet");
        Check(Join(47931, o.Code, Util.NewId(), "again") == null && asks.Count == 1, "join: a code works only once");

        o = P.OfferJoin(); allow = false;
        r = Join(47931, o.Code, Util.NewId(), "陌生平板");
        Check(r != null && !Util.Flag(r, "ok") && Util.Str(r, "code") == "" && asks.Count == 2, "join: Deny sends no pairing code");

        o = P.OfferJoin(); allow = true; changed = 0;
        for (int i = 0; i < Node.JoinTries; i++) Join(47931, "ZZZZ-ZZZZ", Util.NewId(), "猜码");
        Check(Join(47931, o.Code, Util.NewId(), "晚到的") == null && asks.Count == 2 && changed == 1, "join: after " + Node.JoinTries + " wrong codes the offer is given up");

        o = P.OfferJoin(); o.Until = DateTime.UtcNow.AddSeconds(-1);
        Check(Join(47931, o.Code, Util.NewId(), "过期") == null, "join: an expired code is refused");
        o = P.OfferJoin(); P.EndJoin(o);
        Check(Join(47931, o.Code, Util.NewId(), "关了窗口") == null, "join: closing the window ends the offer");
        o = P.OfferJoin();
        r = Join(47931, o.Code, "not-an-id", "坏请求");
        Check(r != null && !Util.Flag(r, "ok") && asks.Count == 2, "join: a malformed request is refused without asking");
        P.EndJoin(o);

        // a PC on another port is still found by those on the usual one
        List<IPEndPoint> bc = P.Broadcasts();
        Check(bc.Count == 0 || bc.Any(delegate (IPEndPoint e) { return e.Port == Node.DefaultPort; }) && bc.Any(delegate (IPEndPoint e) { return e.Port == 47931; }), "discovery: a PC on another port also announces itself on " + Node.DefaultPort + " (" + bc.Count + " addresses)");
        int keep = P.Cfg.Port; P.Cfg.Port = Node.DefaultPort; bool once = P.Broadcasts().All(delegate (IPEndPoint e) { return e.Port == Node.DefaultPort; }); P.Cfg.Port = keep;
        Check(once, "discovery: on the usual port it announces itself once per network");

        // a joined tablet is a node like the others, shown with the tablet icon
        Node T = Make("平板节点", 47932, code, 47931); T.Cfg.Device = "tablet";
        P.Cfg.Manual.Add("127.0.0.1:47932");
        T.Start();
        Check(Until(delegate { return P.Tablets().Exists(delegate (Peer p) { return p.Id == T.Cfg.Id && p.Online; }) && T.Find(P.Cfg.Id) != null && T.Find(P.Cfg.Id).Online; }, 8), "tablet: announces itself as a tablet");
        ChatMsg mt = T.SendText(P.Cfg.Id, "从平板发的");
        Check(Until(delegate { return mt.State == "ok"; }, 5) && Last(P, T.Cfg.Id) != null && Last(P, T.Cfg.Id).FromName == "平板节点", "tablet: its messages are signed with its name");
        // what was copied while the tablet was away reaches it when it is back; a PC doesn't get it
        P.Cfg.ShareClip = T.Cfg.ShareClip = true;
        List<ClipIn> heard = new List<ClipIn>(); T.ClipArrived += delegate (ClipIn c) { lock (heard) heard.Add(c); };
        Check(Until(delegate { Peer tp = P.Find(T.Cfg.Id); return tp != null && tp.Clip; }, 8), "tablet clipboard: the PC knows it shares");
        T.Dispose(); Check(Until(delegate { return !P.Find(T.Cfg.Id).Online; }, 8), "tablet clipboard: it went away");
        ClipOffer away = new ClipOffer(); away.Kind = "text"; away.Text = "复制时平板不在"; P.OfferClip(away);
        Thread.Sleep(500);
        T = new Node(Path.Combine(root, "平板节点"), IPAddress.Loopback); T.Cfg.ShareClip = true; T.ClipArrived += delegate (ClipIn c) { lock (heard) heard.Add(c); }; T.Start();
        Check(Until(delegate { lock (heard) return heard.Exists(delegate (ClipIn c) { return c.Text == "复制时平板不在"; }); }, 10), "tablet clipboard: what was copied while it was away arrives when it is back");
        Thread.Sleep(4000); lock (heard) Check(heard.Count(delegate (ClipIn c) { return c.Text == "复制时平板不在"; }) == 1, "tablet clipboard: only once");
        away.At = DateTime.UtcNow.AddMinutes(-Node.ClipCatchUpMinutes - 1); away.Told.Clear();
        T.Dispose(); Until(delegate { return !P.Find(T.Cfg.Id).Online; }, 8);
        T = new Node(Path.Combine(root, "平板节点"), IPAddress.Loopback); T.Cfg.ShareClip = true; int before; lock (heard) before = heard.Count; T.ClipArrived += delegate (ClipIn c) { lock (heard) heard.Add(c); }; T.Start();
        Until(delegate { return P.Find(T.Cfg.Id).Online; }, 8); Thread.Sleep(1500);
        lock (heard) Check(heard.Count == before, "tablet clipboard: an old copy is not sent");
        P.ForgetPeer(tab);
        Check(!P.Tablets().Exists(delegate (Peer p) { return p.Id == tab; }), "tablet: removing it takes it off the list");
        T.Dispose(); P.Dispose();
    }
}
}
