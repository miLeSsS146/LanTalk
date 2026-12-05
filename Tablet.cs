// Tablets: the LanTalk app on a tablet joins like another PC. It can't type a 16-character pairing code comfortably,
// so a PC shows a QR code with its addresses and a one-time code; the tablet connects with a key made from that code,
// asks to join, and once someone here clicks Allow it gets the pairing code over that encrypted channel.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace LanTalk {

// One "Connect a tablet" window: a code that works once, for a few minutes.
public class JoinOffer {
    public string Code;          // XXXX-XXXX
    public DateTime Until;       // UTC
    public List<string> Ips = new List<string>();
    public int Port;
    public byte[] Key;
    public int Failures;         // connections that used another code
    public bool Used;            // a tablet came with the right code; it can't be used again
    public string Payload { get { return "LANTALK-JOIN:1:" + Code.Replace("-", "") + ":" + Port + ":" + string.Join(",", Ips.ToArray()); } }
}

// A tablet that came with the right code and waits for Allow or Deny.
public class JoinRequest {
    public string Id, Name, Ip;
    public int Port;
    readonly ManualResetEvent decided = new ManualResetEvent(false);
    bool allow;
    public void Decide(bool yes) { allow = yes; decided.Set(); }
    public bool Wait(int ms) { return decided.WaitOne(ms) && allow; }
}

public partial class Node {
    public const int JoinMinutes = 5, JoinTries = 5;
    const int JoinCodeLength = 8;
    JoinOffer join;
    public event Action<JoinRequest> JoinAsked;     // on a worker thread; call Decide within two minutes
    public event Action<JoinOffer> JoinChanged;     // the offer was used up or given up

    public static byte[] JoinKeyOf(string code) {
        using (Rfc2898DeriveBytes k = new Rfc2898DeriveBytes(code.Replace("-", "").ToUpperInvariant(), Encoding.ASCII.GetBytes("LanTalk-v1-join"), 100000, HashAlgorithmName.SHA256)) return k.GetBytes(32);
    }

    // Starts offering a one-time code; a new offer replaces the one before.
    public JoinOffer OfferJoin() {
        const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        byte[] r = Crypto.Random(JoinCodeLength);
        StringBuilder b = new StringBuilder();
        for (int i = 0; i < JoinCodeLength; i++) { if (i == 4) b.Append('-'); b.Append(Alphabet[r[i] & 31]); }
        JoinOffer o = new JoinOffer();
        o.Code = b.ToString(); o.Until = DateTime.UtcNow.AddMinutes(JoinMinutes); o.Port = Cfg.Port; o.Ips = LocalIps(); o.Key = JoinKeyOf(o.Code);
        lock (L) join = o;
        return o;
    }
    public void EndJoin(JoinOffer o) { lock (L) if (join == o) join = null; }
    byte[] JoinKey() { // caller holds L
        if (join == null || join.Used || DateTime.UtcNow > join.Until) return null;
        return join.Key;
    }
    // Addresses a tablet on the same network can reach, private ones first.
    public List<string> LocalIps() {
        List<string> r = new List<string>();
        if (!IPAddress.Any.Equals(bind)) { r.Add(bind.ToString()); return r; }
        try {
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces()) {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (n.GetIPProperties().GatewayAddresses.Count == 0) continue; // virtual switches (WSL, Hyper-V) have none
                foreach (UnicastIPAddressInformation u in n.GetIPProperties().UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork) r.Add(u.Address.ToString());
            }
        } catch (NetworkInformationException) { }
        return r.Distinct().OrderBy(delegate (string ip) { return ip.StartsWith("192.168.") ? 0 : ip.StartsWith("10.") || ip.StartsWith("172.") ? 1 : 2; }).Take(4).ToList();
    }

    void ServeJoin(Channel ch, byte[] key) {
        JoinOffer o; lock (L) o = join;
        if (o == null || o.Key != key) return;
        Dictionary<string, object> h;
        try { h = ch.ReceiveJson(); }
        catch (CryptographicException) { // another code: after a few, give up the offer, so it can't be guessed
            bool over; lock (L) { over = ++o.Failures >= JoinTries; if (over) o.Used = true; }
            if (over) Fire(o);
            return;
        }
        lock (L) { if (o.Used) return; o.Used = true; }
        Fire(o);
        string id = Util.Str(h, "id"), name = Util.Cut(Util.Str(h, "name").Trim(), 40);
        int port = (int)Util.Num(h, "port");
        if (Util.Str(h, "t") != "join" || !Util.IsId(id) || id == Cfg.Id || name.Length == 0 || port < 1 || port > 65535) { Reply(ch, false, Lang.M("请求无效", "invalid request")); return; }
        JoinRequest q = new JoinRequest(); q.Id = id; q.Name = name; q.Ip = ch.RemoteIp; q.Port = port;
        Action<JoinRequest> ask = JoinAsked;
        if (ask == null) { Reply(ch, false, Lang.M("这台电脑现在不能确认", "this PC can't confirm it now")); return; }
        ch.Timeout = 150000;
        ask(q);
        if (!q.Wait(120000)) { Reply(ch, false, Lang.M("电脑上没有点“允许”", "nobody clicked Allow on the PC")); return; }
        string code = Code;
        ch.SendJson(new { ok = true, code = code, id = Cfg.Id, name = Cfg.Name, port = Cfg.Port });
        Seen(id, name, q.Ip, port, "tablet", null, null, false);
    }
    void Fire(JoinOffer o) { Action<JoinOffer> h = JoinChanged; if (h != null) h(o); }

    public List<Peer> Tablets() { lock (L) return Cfg.Peers.Where(delegate (Peer p) { return p.Device == "tablet"; }).OrderBy(delegate (Peer p) { return p.Name; }).ToList(); }
}
}
