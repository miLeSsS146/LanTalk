// Loopback tests: three nodes plus an outsider with another pairing code. Run tests\run-tests.cmd.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LanTalk {
static partial class Test {
    static string root, ltExe;
    static int passed, failed;
    static void Check(bool ok, string what) { if (ok) passed++; else failed++; Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what); }
    static bool Until(Func<bool> f, int seconds) {
        DateTime end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (f()) return true; Thread.Sleep(50); }
        return f();
    }
    static Node Make(string name, int port, string code, params int[] others) {
        string d = Path.Combine(root, name);
        Directory.CreateDirectory(d);
        Node n = new Node(d, IPAddress.Loopback);
        n.Cfg.Name = name; n.Cfg.Port = port; n.Cfg.Lang = "zh"; n.Cfg.SaveDir = Path.Combine(root, name + "-收到");
        n.Cfg.Manual = others.Select(delegate (int p) { return "127.0.0.1:" + p; }).ToList();
        n.SetCode(code);
        return n;
    }
    static string Hash(string f) { using (SHA256 s = SHA256.Create()) using (FileStream fs = File.OpenRead(f)) return Convert.ToBase64String(s.ComputeHash(fs)); }
    static ChatMsg Last(Node n, string conv) { return n.History(conv, 1).FirstOrDefault(); }
    static string Lt(string data, out int code, string args) { return Lt(data, out code, args, null); }
    static string Lt(string data, out int code, string args, string stdin) {
        ProcessStartInfo si = new ProcessStartInfo(ltExe, args + " --data \"" + data + "\"");
        si.UseShellExecute = false; si.RedirectStandardOutput = true; si.RedirectStandardInput = true; si.StandardOutputEncoding = Encoding.UTF8; si.CreateNoWindow = true;
        using (Process p = Process.Start(si)) {
            if (stdin != null) { byte[] b = Encoding.UTF8.GetBytes(stdin); p.StandardInput.BaseStream.Write(b, 0, b.Length); }
            p.StandardInput.Close();
            string o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); code = p.ExitCode; return o;
        }
    }
    static Dictionary<string, object> Evil(Node from, Node to, string id, string title, bool folder, string path, byte[] body) {
        Dictionary<string, object> f = new Dictionary<string, object>(); f["p"] = path; f["s"] = body.Length;
        Dictionary<string, object> h = new Dictionary<string, object>();
        h["t"] = "file"; h["id"] = id; h["from"] = from.Cfg.Id; h["name"] = from.Cfg.Name; h["port"] = from.Cfg.Port; h["to"] = to.Cfg.Id; h["time"] = Util.Now();
        h["text"] = title; h["total"] = body.Length; h["folder"] = folder; h["files"] = new object[] { f };
        using (Channel ch = Channel.Connect("127.0.0.1", to.Cfg.Port, Crypto.Master(from.Code))) {
            ch.SendJson(h);
            Dictionary<string, object> r = ch.ReceiveJson();
            if (!Util.Flag(r, "ok")) return r;
            ch.Send(body, body.Length);
            return ch.ReceiveJson();
        }
    }

    [STAThread] static int Main(string[] a) {
        root = a[0]; ltExe = a[1];
        foreach (string v in new string[] { "AI_AGENT", "CLAUDECODE", "GEMINI_CLI" }) Environment.SetEnvironmentVariable(v, null); // lt signs by these; the tests set them where they look at it
        if (a.Length > 2) { Shot(a[2]); return 0; }
        Directory.CreateDirectory(root);
        string code = Crypto.NewCode();
        Check(Crypto.NormalizeCode(code.ToLowerInvariant().Replace("-", " ")) == code && Crypto.NormalizeCode("123456") == null, "pairing code normalizes, weak codes rejected");
        foreach (string[] t in new string[][] { new string[] { "..\\..\\evil.txt", "evil.txt" }, new string[] { "C:\\Windows\\x", "C_\\Windows\\x" }, new string[] { "a/../../b", "a\\b" }, new string[] { "NUL.txt", "_NUL.txt" }, new string[] { "x.txt::$DATA", "x.txt__$DATA" }, new string[] { " ... ", "file" } })
            Check(Util.SafeRelative(t[0]) == t[1], "SafeRelative " + t[0] + " -> " + Util.SafeRelative(t[0]));

        Node A = Make("PC-A", 47901, code, 47902, 47903), B = Make("PC-B", 47902, code, 47901, 47903), C = Make("PC-C", 47903, code, 47901, 47902), X = Make("Outsider", 47904, Crypto.NewCode(), 47901, 47902, 47903);
        A.Cfg.Manual.Add("127.0.0.1:47904");
        A.Start(); B.Start(); C.Start(); X.Start();
        new IpcServer(A, Path.Combine(root, "PC-A")).Start(); new IpcServer(B, Path.Combine(root, "PC-B")).Start();
        Check(Until(delegate { return A.Peers().Count(delegate (Peer p) { return p.Online; }) == 2 && B.Peers().Count == 2 && C.Peers().Count == 2; }, 10), "three nodes find each other");
        Thread.Sleep(3500);
        Check(X.Peers().Count == 0 && A.Peers().Count == 2, "node with another pairing code stays invisible");

        string ia = A.Cfg.Id, ib = B.Cfg.Id, ic = C.Cfg.Id;
        ChatMsg m = A.SendText(ib, "你好 日本語 😀\n第二行");
        Check(Until(delegate { return m.State == "ok"; }, 5) && Last(B, ia).Text == m.Text && Last(C, ia) == null, "direct text arrives intact, only at its target");
        m = B.SendText(Node.All, "大家好");
        Check(Until(delegate { return m.State == "ok"; }, 5) && Last(A, Node.All).Text == "大家好" && Last(C, Node.All).Text == "大家好", "group text reaches everyone");

        // files
        string f = Path.Combine(root, "大文件.bin"); byte[] rnd = Crypto.Random(1024 * 1024);
        using (FileStream fs = File.Create(f)) for (int i = 0; i < 300; i++) fs.Write(rnd, 0, rnd.Length);
        Stopwatch sw = Stopwatch.StartNew();
        ChatMsg big = A.SendPath(ib, f);
        Thread.Sleep(150);
        ChatMsg quick = A.SendText(ib, "插队");
        bool q1 = Until(delegate { return quick.State == "ok"; }, 5), stillSending = big.State == "sending";
        Check(Until(delegate { return big.State == "ok"; }, 90), "300 MB file delivered, " + (300 / sw.Elapsed.TotalSeconds).ToString("0") + " MB/s");
        Check(q1 && stillSending, "text overtakes a running file transfer");
        ChatMsg got = B.History(ia, 10).Find(delegate (ChatMsg x) { return x.Id == big.Id; });
        Check(got.State == "ok" && Hash(got.Path) == Hash(f), "file content identical");
        string small = Path.Combine(root, "a.txt"); File.WriteAllText(small, "one");
        m = A.SendPath(ib, small); ChatMsg m2 = A.SendPath(ib, small);
        Check(Until(delegate { return m.State == "ok" && m2.State == "ok"; }, 8) && File.Exists(Path.Combine(B.Cfg.SaveDir, "a.txt")) && File.Exists(Path.Combine(B.Cfg.SaveDir, "a (1).txt")), "same name twice: second one is numbered, nothing overwritten");
        string empty = Path.Combine(root, "empty.dat"); File.WriteAllBytes(empty, new byte[0]);
        m = A.SendPath(ib, empty);
        Check(Until(delegate { return m.State == "ok"; }, 5) && File.Exists(Path.Combine(B.Cfg.SaveDir, "empty.dat")), "empty file");
        string d = Path.Combine(root, "项目 v1.0"); Directory.CreateDirectory(Path.Combine(d, "子目录")); File.WriteAllText(Path.Combine(d, "子目录", "x.txt"), "深"); File.WriteAllText(Path.Combine(d, "y.txt"), "浅");
        m = A.SendPath(Node.Ai, d, "Claude");
        Check(Until(delegate { return m.State == "ok"; }, 8) && File.ReadAllText(Path.Combine(B.Cfg.SaveDir, "项目 v1.0", "子目录", "x.txt")) == "深" && File.Exists(Path.Combine(C.Cfg.SaveDir, "项目 v1.0", "y.txt")), "folder to a group keeps its structure");
        m = A.SendPath(ib, small); File.Delete(small);
        Until(delegate { return m.State == "ok" || m.State == "fail"; }, 8);
        Check(m.State == "ok" || m.State == "fail" && m.Error != null, "source deleted while sending ends cleanly (" + m.State + ")");

        big = A.SendPath(ib, f);
        Until(delegate { return big.Done > 20 * 1024 * 1024; }, 10);
        A.Cancel(big);
        Check(Until(delegate { ChatMsg g = B.History(ia, 20).Find(delegate (ChatMsg x) { return x.Id == big.Id; }); return big.State == "cancel" && g != null && g.State == "fail"; }, 15), "cancel stops the transfer on both sides");
        Check(Until(delegate { return Directory.GetDirectories(B.Cfg.SaveDir, ".recv-*").Length == 0; }, 5), "no partial files left behind");

        // hostile but paired sender
        string idx = Util.NewId();
        Evil(A, B, idx, "..\\..\\evil.txt", false, "..\\..\\evil.txt", new byte[] { 1, 2, 3 });
        Evil(A, B, Util.NewId(), "dir", true, "dir/../../../evil2.txt", new byte[] { 1, 2, 3 });
        Evil(A, B, Util.NewId(), "C:\\evil3.txt", false, "C:\\evil3.txt", new byte[] { 1 });
        Thread.Sleep(300);
        Check(!File.Exists(Path.Combine(root, "evil.txt")) && !Directory.GetFiles(root, "evil*", SearchOption.AllDirectories).Any(delegate (string p) { return !p.StartsWith(B.Cfg.SaveDir + "\\"); }) && !File.Exists("C:\\evil3.txt"), "path traversal stays inside the receive folder");
        bool refused = false;
        try { using (Channel ch = Channel.Connect("127.0.0.1", 47902, Crypto.Master(X.Code))) { ch.SendJson(new { t = "text", id = Util.NewId(), from = ia, to = ib, text = "fake" }); ch.ReceiveJson(); } } catch (Exception) { refused = true; }
        Check(refused && !B.History(ia, 50).Exists(delegate (ChatMsg x) { return x.Text == "fake"; }), "wrong pairing code is refused");
        Dictionary<string, object> wrong;
        using (Channel ch = Channel.Connect("127.0.0.1", 47902, Crypto.Master(code))) { ch.SendJson(new { t = "text", id = Util.NewId(), from = ia, to = ic, text = "relayed" }); wrong = ch.ReceiveJson(); }
        Check(!Util.Flag(wrong, "ok"), "message addressed to another PC is refused");
        string dup = Util.NewId();
        for (int i = 0; i < 2; i++) using (Channel ch = Channel.Connect("127.0.0.1", 47902, Crypto.Master(code))) { ch.SendJson(new { t = "text", id = dup, from = ia, to = ib, name = "PC-A", port = 47901, text = "dup", time = Util.Now() }); ch.ReceiveJson(); }
        Check(B.History(ia, 100).Count(delegate (ChatMsg x) { return x.Id == dup; }) == 1, "resent message shows once");
        using (TcpClient t = new TcpClient("127.0.0.1", 47902)) { byte[] junk = Crypto.Random(500); t.GetStream().Write(junk, 0, 500); }
        using (UdpClient u = new UdpClient()) { byte[] junk = Crypto.Random(200); u.Send(junk, 200, "127.0.0.1", 47902); }
        m = A.SendText(ib, "still alive");
        Check(Until(delegate { return m.State == "ok"; }, 5), "survives garbage on both ports");

        // command line
        int rc; string da = Path.Combine(root, "PC-A"), db = Path.Combine(root, "PC-B");
        string o = Lt(da, out rc, "list"); Check(rc == 0 && o.Contains("[在线] PC-B"), "lt list");
        Lt(db, out rc, "inbox"); // clear what the folder test left
        o = Lt(da, out rc, "send --to PC-B \"编译好了吗？\""); Check(rc == 0 && o.StartsWith("已送达"), "lt send: " + o.Trim());
        o = Lt(da, out rc, "send -", "多行\n\"引号\" $x `y`\n"); Check(rc == 0, "lt send from stdin to the AI channel");
        o = Lt(db, out rc, "inbox --json"); Check(o.Contains("编译好了吗？") && o.Contains("\\\"引号\\\" $x `y`") && o.Contains("\"agent\":\"AI\"") && !o.Contains("插队"), "lt inbox: AI messages only, human private chat left out, signed AI when the tool is unknown");
        foreach (string[] t in new string[][] { new string[] { "CLAUDECODE", "1", "", "Claude" }, new string[] { "AI_AGENT", "codex_0-58", "", "GPT" }, new string[] { "GEMINI_CLI", "1", "", "Gemini" }, new string[] { "AI_AGENT", "some-tool_1-2_agent", "", "some-tool" }, new string[] { "CLAUDECODE", "1", "--as Kimi ", "Kimi" } }) {
            Environment.SetEnvironmentVariable(t[0], t[1]); Lt(da, out rc, "send " + t[2] + "签名"); Environment.SetEnvironmentVariable(t[0], null);
            o = Lt(db, out rc, "inbox --json"); Check(o.Contains("\"agent\":\"" + t[3] + "\""), "lt send is signed " + t[3] + " for " + t[0] + "=" + t[1] + " " + t[2]);
        }
        Check(IpcServer.AgentName("claude-code") == "Claude" && IpcServer.AgentName("codex-mcp-client") == "GPT" && IpcServer.AgentName("openai-mcp") == "GPT" && IpcServer.AgentName("ChatGPT") == "GPT" && IpcServer.AgentName("gemini-cli-mcp-client") == "Gemini" && IpcServer.AgentName("cursor-vscode") == "Cursor" && IpcServer.AgentName("") == "AI" && IpcServer.AgentName("<>") == "AI" && IpcServer.AgentName("Visual Studio Code") == "Visual Studio Code", "AI tool names: by family of models, the tool when it has several, others kept");
        o = Lt(db, out rc, "inbox"); Check(o.Contains("没有消息"), "lt inbox is empty the second time");
        Thread th = new Thread(delegate () { Thread.Sleep(1500); C.SendText(Node.Ai, "我是用户，插一句"); }); th.Start();
        sw.Restart(); o = Lt(db, out rc, "wait --timeout 20"); Check(rc == 0 && o.Contains("用户@PC-C") && sw.Elapsed.TotalSeconds < 8, "lt wait wakes up on a message: " + o.Replace("\n", " | "));
        o = Lt(db, out rc, "wait --timeout 1"); Check(rc == 3, "lt wait times out with exit code 3");
        File.WriteAllText(small, "cli"); o = Lt(da, out rc, "file --to PC-B \"" + small + "\""); Check(rc == 0, "lt file: " + o.Trim());
        o = Lt(db, out rc, "wait --timeout 5 --json --ascii"); Check(rc == 0 && o.All(delegate (char c) { return c < 128; }) && o.Contains("a (") , "lt file shows up with its saved path, --ascii");
        o = Lt(da, out rc, "send --to nobody hi"); Check(rc == 1 && o.Contains("没有叫"), "lt: unknown PC is an error");
        Directory.CreateDirectory(Path.Combine(root, "none")); File.WriteAllText(Path.Combine(root, "none", "config.json"), "{\"Lang\":\"zh\"}");
        o = Lt(Path.Combine(root, "none"), out rc, "list"); Check(rc == 2 && o.Contains("没有运行"), "lt: app not running is an error");

        ControlTests(A, B, C, da, db);
        RemoteTests(A, B, da, db);
        WorkTests(A, B, da, db);
        InputTests(A, B, da, db);
        LangTests(A, B, da);
        DeviceTests(A, B, code);
        SideTests(code);
        ClipTests(A, B);
        DragTests();
        TabletTests(code);

        // offline queue, restart
        B.Dispose();
        Check(Until(delegate { return !A.Find(ib).Online; }, 5), "closing one is seen at once");
        m = A.SendText(ib, "离线消息"); m2 = A.SendPath(ib, small);
        o = Lt(da, out rc, "send --to PC-B later"); Check(rc == 4 && o.Contains("等待：PC-B"), "lt send to an offline PC reports queued: " + o.Trim());
        Thread.Sleep(1500);
        Check(m.State == "queued" && m2.State == "queued", "messages wait while the target is offline");
        A.Dispose(); Thread.Sleep(500);
        Node A2 = new Node(da, IPAddress.Loopback), B2 = new Node(db, IPAddress.Loopback);
        A2.Start();
        Check(A2.History(ib, 100).Count(delegate (ChatMsg x) { return x.State == "queued"; }) == 3, "queue survives a restart");
        B2.Start();
        Check(Until(delegate { return B2.History(ia, 100).Exists(delegate (ChatMsg x) { return x.Text == "离线消息"; }) && A2.History(ib, 100).All(delegate (ChatMsg x) { return x.Pending.Count == 0; }); }, 25), "queued text and file delivered after it comes back");
        Check(B2.History(ia, 9999).Exists(delegate (ChatMsg x) { return x.Text == "编译好了吗？" && x.Agent == "AI"; }), "history survives a restart");
        Check(!File.ReadAllText(Path.Combine(da, "config.json")).Contains(code), "pairing code is not stored in plain text");
        A2.Dispose(); B2.Dispose(); C.Dispose(); X.Dispose();
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    // Renders the window off-screen into a PNG, to look at the layout.
    static void Shot(string file) {
        Program.InitUi();
        string code = Crypto.NewCode();
        Node A = Make("笔记本", 47911, code, 47912, 47913), B = Make("台式机", 47912, code, 47911), C = Make("第三台", 47913, code, 47911);
        B.Cfg.Device = "tower"; C.Cfg.Device = "mini";
        A.Cfg.ShareClip = B.Cfg.ShareClip = true; // the side bar and settings show it
        B.Cfg.Manual.Add("127.0.0.1:47913"); C.Cfg.Manual.Add("127.0.0.1:47912");
        A.Start(); B.Start(); C.Start();
        Until(delegate { return A.Peers().Count == 2 && B.Peers().Count == 2; }, 10);
        MainForm form = new MainForm(A, Path.Combine(root, "笔记本"));
        form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-5000, -5000); form.ShowInTaskbar = false; form.Show();
        string pic = Path.Combine(root, "示意图.png");
        using (Bitmap b = new Bitmap(600, 300)) { using (Graphics g = Graphics.FromImage(b)) { g.Clear(Color.SteelBlue); g.FillEllipse(Brushes.Orange, 200, 60, 200, 180); } b.Save(pic); }
        string doc = Path.Combine(root, "需求说明.docx"); File.WriteAllBytes(doc, new byte[123456]);
        B.SendText(Node.Ai, "接口改完了：/api/items 现在返回分页字段 next。笔记本那边可以联调。", "Claude"); Pump(900);
        A.SendText(Node.Ai, "收到，我先跑一遍测试，再把日志发你。", "GPT"); Pump(900);
        B.SendText(Node.Ai, "测试数据用昨天那份。"); Pump(900);
        A.SendText(Node.Ai, "好的，别动 main 分支。很长的链接也要能换行：https://example.com/" + new string('a', 120)); Pump(900);
        C.SendPath(Node.Ai, pic, "Claude"); Pump(1500);
        A.SendPath(Node.Ai, doc, "GPT"); Pump(1500);
        C.SendText(A.Cfg.Id, "在吗"); Pump(900);
        C.Dispose(); Pump(900);
        Save(form, file);
        form.DragSide(Theme.S(340)); Pump(300); Save(form, file.Replace(".png", "-wide.png"));
        form.ToggleSide(); Pump(300); Save(form, file.Replace(".png", "-fold.png"));
        form.ResetSide(); Pump(100);
        using (SettingsForm s = new SettingsForm(A, true)) { s.StartPosition = FormStartPosition.Manual; s.Location = new Point(-5000, -5000); s.ShowInTaskbar = false; s.Show(); Pump(300); Save(s, file.Replace(".png", "-settings.png")); }
        Node T = Make("MatePad Air", 47914, code, 47911); T.Cfg.Device = "tablet"; A.Cfg.Manual.Add("127.0.0.1:47914"); T.Start();
        Until(delegate { return A.Tablets().Count == 1; }, 8);
        using (SettingsForm s = new SettingsForm(A, false)) { s.StartPosition = FormStartPosition.Manual; s.Location = new Point(-5000, -5000); s.ShowInTaskbar = false; s.Show(); Pump(300); Save(s, file.Replace(".png", "-settings-tablet.png")); }
        using (PairForm pf = new PairForm(A)) {
            pf.StartPosition = FormStartPosition.Manual; pf.Location = new Point(-5000, -5000); pf.Show(); Pump(300); Save(pf, file.Replace(".png", "-pair.png"));
            JoinRequest q = new JoinRequest(); q.Name = "MatePad Air"; q.Ip = "192.168.1.151"; pf.Ask(q); Pump(300); Save(pf, file.Replace(".png", "-pair-ask.png"));
        }
        T.Dispose();
        ClipIn ci = new ClipIn(); ci.Id = Util.NewId(); ci.From = B.Cfg.Id; ci.FromName = "台式机"; ci.Kind = "files";
        ClipData cd = new ClipData(A, ci, Path.Combine(root, "clipshot"), null); cd.Total = 2254857830; cd.Done = 1331439862; cd.Now = "设计稿 v3.psd"; cd.NowAt = 2; cd.Count = 3;
        using (ClipWait w = new ClipWait(cd, "台式机")) { w.Done = delegate { return false; }; w.Location = new Point(-5000, -5000); w.ShowInTaskbar = false; w.Show(); w.Refresh2(); Pump(300); Save(w, file.Replace(".png", "-clipwait.png")); w.Done = delegate { return true; }; }
        A.Dispose(); B.Dispose();
    }
    static void SideTests(string code) {
        Node n = Make("侧栏", 47921, code); string d = Path.Combine(root, "侧栏"), cfg = Path.Combine(d, "config.json");
        Func<MainForm> open = delegate {
            MainForm f = new MainForm(n, d); f.StartPosition = FormStartPosition.Manual; f.Location = new Point(-5000, -5000); f.ShowInTaskbar = false;
            f.Show(); f.ClientSize = new Size(Theme.S(900), Theme.S(620)); Pump(200); return f;
        };
        MainForm w = open();
        Func<int, bool> width = delegate (int x) { return w.SideWidthNow == Theme.S(x); };
        Check(width(236) && !w.SideFolded, "side bar: the usual width at first: " + w.SideWidthNow);
        w.DragSide(Theme.S(300)); Check(width(300), "side bar: dragging the edge sets the width");
        w.DragSide(Theme.S(900)); bool most = width(360); w.DragSide(Theme.S(150)); Check(most && width(200), "side bar: between 200 and 360: " + w.SideWidthNow);
        w.DragSide(Theme.S(100)); Check(w.SideFolded && width(72), "side bar: dragged to the far left it folds to the icons");
        w.DragSide(Theme.S(320)); Check(!w.SideFolded && width(320), "side bar: dragged out again it opens");
        w.ClientSize = new Size(Theme.S(640), Theme.S(620)); Pump(100); bool small = width(240);
        w.ClientSize = new Size(Theme.S(900), Theme.S(620)); Pump(100); Check(small && width(320), "side bar: a small window keeps room for the chat, then the width comes back");
        w.ToggleSide(); Check(w.SideFolded && width(72) && File.ReadAllText(cfg).Contains("\"SideWidth\":320") && File.ReadAllText(cfg).Contains("\"SideFolded\":true"), "side bar: folding with the button, remembered");
        w.Dispose(); w = open();
        bool kept = w.SideFolded && width(72); w.ToggleSide();
        Check(kept && !w.SideFolded && width(320), "side bar: after a restart still folded, opens to the chosen width");
        w.ResetSide(); Check(width(236) && File.ReadAllText(cfg).Contains("\"SideWidth\":236"), "side bar: double-clicking the edge gives the usual width");
        w.Dispose(); n.Dispose();
    }
    static void DeviceTests(Node A, Node B, string code) {
        byte[] smbios = { 0, 3, 0, 0, 0, 0, 0, 0,  0, 5, 0, 0, 1, (byte)'x', 0, 0,  1, 4, 0, 0, 0, 0,  3, 9, 0, 0, 1, 0x8A, 0, 0, 0, 0, 0 };
        Check(Device.Chassis(smbios) == 10 && Device.Chassis(new byte[0]) == 0 && Device.Chassis(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }) == 0 && Device.Chassis(smbios.Take(26).ToArray()) == 0, "device: chassis read from SMBIOS, damaged tables ignored");
        Check(Device.FromChassis(10) == "laptop" && Device.FromChassis(31) == "laptop" && Device.FromChassis(35) == "mini" && Device.FromChassis(3) == "tower" && Device.FromChassis(0) == "tower", "device: kinds");
        Check(Device.Kinds.Contains(Device.Detected) && B.Device == Device.Detected, "device: detected here: " + Device.Detected);
        Func<string> seen = delegate { return A.Peers().Find(delegate (Peer p) { return p.Id == B.Cfg.Id; }).Device; };
        Check(Until(delegate { return seen() == Device.Detected; }, 8), "device: the other PC knows it");
        int changed = 0; Action h = delegate { changed++; }; A.PeersChanged += h;
        B.Cfg.Device = "mini"; Check(Until(delegate { return seen() == "mini" && changed > 0; }, 8), "device: a new choice arrives and refreshes the list");
        B.SendText(A.Cfg.Id, "device"); Until(delegate { return Last(A, B.Cfg.Id).Text == "device"; }, 5); Check(seen() == "mini", "device: messages leave it alone");
        string f = Path.Combine(root, "PC-A", "config.json"); Check(File.ReadAllText(f).Contains("\"Device\":\"mini\""), "device: remembered for when it is offline");
        B.Cfg.Device = "../x"; Thread.Sleep(3500); Check(seen() == "mini", "device: unknown kinds are ignored");
        B.Cfg.Device = null; A.PeersChanged -= h;
        string d = Path.Combine(root, "device-config"); Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "config.json"), "{\"Device\":\"toaster\",\"Peers\":[{\"Id\":\"" + new string('a', 32) + "\",\"Device\":\"fridge\"}]}");
        Node n = new Node(d, IPAddress.Loopback); Check(n.Cfg.Device == null && n.Peers()[0].Device == null, "device: bad values in the config are dropped");
        foreach (string k in Device.Kinds) { RectangleF r = Theme.DevicePath(k).PointCount == 0 ? RectangleF.Empty : Theme.DevicePath(k).GetBounds(); Check(r.Width >= 12 && r.Height >= 12 && r.Left >= 0 && r.Top >= 0 && Math.Abs(r.Left + r.Right - 24) < .1 && Math.Abs(r.Top + r.Bottom - 24) < .5, "device: icon " + k + " is centred " + r); }
    }
    static void Pump(int ms) { DateTime end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(20); } }
    static void Save(Form f, string file) { using (Bitmap b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); b.Save(file); } }
}
}
