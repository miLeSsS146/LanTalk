// "Connect a tablet": the QR code, then Allow or Deny when a tablet comes with it.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace LanTalk {

public class PairForm : Form {
    readonly Node node;
    JoinOffer offer;
    JoinRequest asked;
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
    readonly Action<JoinRequest> onAsk;
    readonly Action<JoinOffer> onChange;
    bool[,] qr;
    public string Joined; // name of the tablet that was let in

    public PairForm(Node n) {
        node = n;
        Text = Lang.T("连接平板", "Connect a tablet"); Icon = Theme.AppIcon(); Font = Theme.Body; BackColor = Theme.Back; ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        onAsk = delegate (JoinRequest q) { try { BeginInvoke((MethodInvoker)delegate { Ask(q); }); } catch (InvalidOperationException) { q.Decide(false); } };
        onChange = delegate (JoinOffer o) { try { BeginInvoke((MethodInvoker)Build); } catch (InvalidOperationException) { } };
        node.JoinAsked += onAsk; node.JoinChanged += onChange;
        tick.Interval = 500; tick.Tick += delegate { if (asked == null) Build(); };
        NewOffer();
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.Chrome(this, Theme.Back); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); tick.Start(); }
    protected override void OnFormClosed(FormClosedEventArgs e) {
        tick.Stop(); node.JoinAsked -= onAsk; node.JoinChanged -= onChange;
        if (asked != null) asked.Decide(false);
        if (offer != null) node.EndJoin(offer);
        base.OnFormClosed(e);
    }
    protected override void Dispose(bool disposing) { if (disposing) tick.Dispose(); base.Dispose(disposing); }

    void NewOffer() { offer = node.OfferJoin(); qr = Qr.Encode(offer.Payload); asked = null; Build(); }
    public void Ask(JoinRequest q) { if (IsDisposed) { q.Decide(false); return; } asked = q; Build(); Activate(); }

    string lastState;
    Label countdown;
    void Build() {
        if (IsDisposed) return;
        string state = asked != null ? "ask" : Joined != null ? "done" : offer.Used && offer.Failures >= Node.JoinTries ? "tries" : offer.Used ? "used" : DateTime.UtcNow > offer.Until ? "late" : "qr";
        int secs = (int)Math.Max(0, (offer.Until - DateTime.UtcNow).TotalSeconds);
        string left = Lang.T("码 {0}:{1:00} 后失效，只能用一次。", "The code expires in {0}:{1:00} and works once.", secs / 60, secs % 60);
        if (state == lastState) { if (countdown != null && !countdown.IsDisposed) countdown.Text = left; return; } // only the clock moves: no flicker
        lastState = state; countdown = null;
        SuspendLayout();
        foreach (Control c in Controls.Cast<Control>().ToArray()) { Controls.Remove(c); c.Dispose(); }
        int x = Theme.S(26), w = Theme.S(408), y = Theme.S(22);
        if (state == "qr") {
            y = Head(Lang.T("用平板上的 LanTalk 扫这个码", "Scan this with LanTalk on the tablet"), y);
            Panel code = new Panel(); code.SetBounds(x, y, Theme.S(168), Theme.S(168)); code.BackColor = Theme.Back;
            code.Paint += delegate (object s, PaintEventArgs e) {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.Fill(e.Graphics, new Rectangle(0, 0, code.Width - 1, code.Height - 1), Theme.S(8), Color.White, Theme.Line);
                e.Graphics.SmoothingMode = SmoothingMode.None;
                DrawQr(e.Graphics, Rectangle.Inflate(code.ClientRectangle, -Theme.S(6), -Theme.S(6)));
            };
            Controls.Add(code);
            int tx = x + Theme.S(190), tw = w - Theme.S(190);
            Label a = countdown = Text1(left, Theme.Soft, tx, y + Theme.S(4), tw);
            Label b = Text1(Lang.T("平板要和电脑连同一个 Wi‑Fi。", "The tablet must be on the same Wi-Fi as this PC."), Theme.Soft, tx, a.Bottom + Theme.S(8), tw);
            Panel rule = new Panel(); rule.BackColor = Theme.Line; rule.SetBounds(tx, b.Bottom + Theme.S(10), tw, 1); Controls.Add(rule);
            Label m = Text1(Lang.T("扫不了就手动输入：", "Can't scan? Type in:"), Theme.Dim, tx, rule.Bottom + Theme.S(8), tw);
            string addr = (offer.Ips.Count > 0 ? offer.Ips[0] : "?") + (offer.Port != Node.DefaultPort ? ":" + offer.Port : ""); // the tablet assumes the usual port
            Label ip = Pair(Lang.T("地址", "Address"), addr, tx, m.Bottom + Theme.S(2), tw);
            Pair(Lang.T("一次性码", "One-time code"), offer.Code, tx, ip.Bottom + Theme.S(2), tw);
            y = code.Bottom + Theme.S(18);
            Label wait = Text1(Lang.T("等平板扫码…", "Waiting for the tablet…"), Theme.Dim, x, y + Theme.S(8), Theme.S(260));
            y = Buttons(y, Lang.T("取消", "Cancel"), null, delegate { Close(); }, null);
        } else if (state == "ask") {
            Panel tile = new Panel(); tile.SetBounds(x, y, Theme.S(48), Theme.S(48));
            tile.Paint += delegate (object s, PaintEventArgs e) {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.Fill(e.Graphics, new Rectangle(0, 0, tile.Width - 1, tile.Height - 1), Theme.S(12), Theme.Card, Theme.Line);
                int q = Theme.S(28); Theme.DrawDevice(e.Graphics, "tablet", new RectangleF((tile.Width - q) / 2f, (tile.Height - q) / 2f, q, q), Theme.Soft);
            };
            Controls.Add(tile);
            Label h = new Label(); h.Text = Lang.T("“{0}”想加入", "\"{0}\" wants to join", asked.Name); h.Font = Theme.Heading; h.AutoEllipsis = true; h.SetBounds(x + Theme.S(62), y, w - Theme.S(62), Theme.S(28)); Controls.Add(h);
            Text1(Lang.T("平板 · {0} · 刚扫了这台电脑的码", "Tablet · {0} · just scanned this PC's code", asked.Ip), Theme.Dim, x + Theme.S(62), y + Theme.S(28), w - Theme.S(62));
            y += Theme.S(64);
            Label t = Text1(Lang.T("允许后，这台电脑会把配对码加密发给它。之后它和其他电脑一样：能聊天、收发文件、共享剪贴板。不能控制任何电脑。", "Allow it, and this PC sends it the pairing code, encrypted. Then it is like the other PCs: chat, files, the shared clipboard. It can't control any PC."), Theme.Soft, x, y, w);
            y = Buttons(t.Bottom + Theme.S(16), Lang.T("拒绝", "Deny"), Lang.T("允许", "Allow"),
                delegate { JoinRequest q = asked; asked = null; q.Decide(false); Close(); },
                delegate { JoinRequest q = asked; asked = null; Joined = q.Name; q.Decide(true); Build(); });
        } else {
            string head = state == "done" ? Lang.T("“{0}”已加入", "\"{0}\" has joined", Joined) : state == "late" ? Lang.T("码已过期", "The code has expired") : state == "tries" ? Lang.T("这个码作废了", "This code was given up") : Lang.T("码已用过", "The code has been used");
            string body = state == "done" ? Lang.T("它会出现在每台电脑的列表里。平板切到后台时显示离线，发给它的消息会等它回来再送到。", "It shows up in every PC's list. While it is in the background it shows as offline; messages wait until it is back.")
                : state == "tries" ? Lang.T("有人用错误的码连了好几次，为了安全这个码不能再用了。", "Someone tried wrong codes several times, so this one can't be used any more.")
                : state == "late" ? Lang.T("码只在 {0} 分钟内有效。", "A code is valid for {0} minutes.", Node.JoinMinutes) : Lang.T("每个码只能用一次。", "Each code works once.");
            y = Head(head, y);
            Label t = Text1(body, Theme.Soft, x, y, w);
            y = state == "done" ? Buttons(t.Bottom + Theme.S(16), null, Lang.T("完成", "Done"), null, delegate { DialogResult = DialogResult.OK; Close(); })
                : Buttons(t.Bottom + Theme.S(16), Lang.T("关闭", "Close"), Lang.T("换一个新码", "New code"), delegate { Close(); }, delegate { NewOffer(); });
        }
        ClientSize = new Size(Theme.S(460), y + Theme.S(20));
        ResumeLayout();
    }
    int Head(string text, int y) {
        Label h = new Label(); h.Text = text; h.Font = Theme.Heading; h.AutoEllipsis = true; h.SetBounds(Theme.S(26), y, Theme.S(408), Theme.S(30)); Controls.Add(h);
        return y + Theme.S(42);
    }
    // "Address 192.168.1.56": the label in the usual font, the value in the code font.
    Label Pair(string label, string value, int x, int y, int w) {
        Label l = Text1(label, Theme.Dim, x, y, Theme.S(76));
        Label v = new Label(); v.Text = value; v.Font = Theme.Mono; v.ForeColor = Theme.Text; v.SetBounds(x + Theme.S(76), y, w - Theme.S(76), l.Height); Controls.Add(v);
        return l;
    }
    Label Text1(string text, Color ink, int x, int y, int w) {
        Label l = new Label(); l.Text = text; l.ForeColor = ink; l.Font = Theme.Body;
        l.SetBounds(x, y, w, Theme.TextHeight(text, l.Font, w) + Theme.S(2)); Controls.Add(l); return l;
    }
    int Buttons(int y, string left, string right, Action onLeft, Action onRight) {
        int r = Theme.S(434);
        if (right != null) { RButton b = RButton.Primary(right); b.SetBounds(r - Theme.S(104), y, Theme.S(104), Theme.S(38)); b.Click += delegate { onRight(); }; Controls.Add(b); AcceptButton = b; r -= Theme.S(112); }
        if (left != null) { RButton b = RButton.Outline(left); b.SetBounds(r - Theme.S(96), y, Theme.S(96), Theme.S(38)); b.Click += delegate { onLeft(); }; Controls.Add(b); CancelButton = b; }
        return y + Theme.S(38);
    }
    void DrawQr(Graphics g, Rectangle r) {
        int n = qr.GetLength(0), quiet = 2, cells = n + quiet * 2, z = Math.Max(1, r.Width / cells), off = r.X + (r.Width - z * n) / 2, top = r.Y + (r.Height - z * n) / 2;
        using (Brush b = new SolidBrush(Theme.Text))
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) if (qr[i, j]) g.FillRectangle(b, off + j * z, top + i * z, z, z);
    }
}

}
