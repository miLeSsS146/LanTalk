// LanTalk's look: warm paper colours, one clay accent, serif headings, and the few self-drawn controls that need it.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace LanTalk {

public static class Theme {
    static Color C(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }
    public static readonly Color Back = C(0xFAF9F5), Side = C(0xF0EEE6), SideSel = C(0xE2DED1), Card = Color.White, Line = C(0xE0DCD0), LineFocus = C(0xBDB8A8);
    public static readonly Color Text = C(0x1F1E1D), Soft = C(0x3D3D3A), Dim = C(0x6B6A64);
    public static readonly Color Clay = C(0xD97757), Accent = C(0xC6613F), AccentDown = C(0xAD5233), AccentText = C(0xA04426);
    public static readonly Color Mine = C(0xECE8DC), Theirs = Color.White, AgentFill = C(0xFAEEE2), AgentLine = C(0xECD3BC);
    public static readonly Color Sand = C(0xD8D2C0), Olive = C(0x6F8753), Online = C(0x55703C), Bad = C(0xB53333);
    public static readonly Color AskFill = C(0xF6DFCB), AskLine = C(0xE3BE9F), AddFill = C(0xE0E7D4), AddText = C(0x3F5529), DelFill = C(0xF5DEDA), DelText = C(0x8E2A2A);
    public static float Scale = 1f;
    public static int S(int v) { return (int)Math.Round(v * Scale); }
    public static int Unscale(int px) { return (int)Math.Round(px / Scale); }
    public static Color Blend(Color a, Color b, float t) { return Color.FromArgb((int)(a.R * t + b.R * (1 - t)), (int)(a.G * t + b.G * (1 - t)), (int)(a.B * t + b.B * (1 - t))); } // t of a
    public static readonly Font Body = new Font("Microsoft YaHei UI", 10f), Small = new Font("Microsoft YaHei UI", 8.5f), Bold = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
    public static readonly Font Heading = Serif(14f), Greeting = Serif(19f);
    public static readonly Font Glyph = Pick(11f, "Segoe Fluent Icons", "Segoe MDL2 Assets"), GlyphBig = Pick(15f, "Segoe Fluent Icons", "Segoe MDL2 Assets"), GlyphSmall = Pick(8.5f, "Segoe Fluent Icons", "Segoe MDL2 Assets");
    public static readonly Font Mono = Pick(9.5f, "Cascadia Mono", "Consolas");
    static readonly Font wide = new Font("Microsoft YaHei UI", 9.5f);
    // The code font has no Chinese, and GDI draws boxes instead of borrowing from another font.
    public static Font MonoFor(string s) { foreach (char c in s ?? "") if (c > 0x24FF || c == 0x2212) return wide; return Mono; }
    static Font Serif(float pt) { return Pick(pt, "Source Han Serif CN", "Noto Serif SC", "Microsoft YaHei UI"); }
    static Font Pick(float pt, params string[] names) {
        foreach (string n in names) { Font f = new Font(n, pt); if (f.OriginalFontName == f.Name) return f; f.Dispose(); } // a missing family silently becomes another one
        return new Font(SystemFonts.MessageBoxFont.FontFamily, pt);
    }

    static Graphics screen;
    // MeasureText ignores NoPadding unless it gets a device context.
    public static Size Measure(string s, Font f, Size room, TextFormatFlags flags) {
        if (screen == null) screen = Graphics.FromHwnd(IntPtr.Zero);
        return TextRenderer.MeasureText(screen, s, f, room, flags);
    }

    // Height of wrapped text; translations differ a lot in length.
    public static int TextHeight(string s, Font f, int width) { return Measure(s, f, new Size(width, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak).Height; }

    // Embedded by build.cmd (/resource:LanTalk.ico); drawn by icon\make-icon.py.
    public static Icon AppIcon() { return AppIcon(SystemInformation.IconSize); }
    public static Icon AppIcon(Size size) {
        using (Stream s = typeof(Theme).Assembly.GetManifestResourceStream("LanTalk.ico"))
            return s == null ? SystemIcons.Application : new Icon(s, size);
    }
    // The tray icon with a red dot while another PC is at work here.
    static Icon busy;
    public static Icon BusyIcon() {
        if (busy != null) return busy;
        Size z = SystemInformation.SmallIconSize;
        using (Icon i = AppIcon(z)) using (Bitmap b = new Bitmap(z.Width, z.Height)) {
            using (Graphics g = Graphics.FromImage(b)) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawIcon(i, new Rectangle(Point.Empty, z));
                float d = z.Width * .56f;
                g.FillEllipse(Brushes.White, z.Width - d, z.Height - d, d, d);
                using (Brush r = new SolidBrush(Bad)) g.FillEllipse(r, z.Width - d + d * .13f, z.Height - d + d * .13f, d * .74f, d * .74f);
            }
            return busy = Icon.FromHandle(b.GetHicon());
        }
    }
    // Device icons: one-colour outlines on a 24 x 24 grid, embedded by build.cmd, drawn by icon\make-devices.py.
    static readonly Dictionary<string, GraphicsPath> devices = new Dictionary<string, GraphicsPath>();
    public static GraphicsPath DevicePath(string kind) {
        GraphicsPath p;
        if (devices.TryGetValue(kind, out p)) return p;
        p = new GraphicsPath(FillMode.Alternate);
        using (Stream s = typeof(Theme).Assembly.GetManifestResourceStream(kind + ".svg"))
            if (s != null) using (StreamReader r = new StreamReader(s))
                foreach (Match shape in Regex.Matches(r.ReadToEnd(), "M([\\d. L-]+)Z")) {
                    List<PointF> pts = new List<PointF>();
                    foreach (string xy in shape.Groups[1].Value.Split('L')) { string[] v = xy.Split(' '); pts.Add(new PointF(float.Parse(v[0], CultureInfo.InvariantCulture), float.Parse(v[1], CultureInfo.InvariantCulture))); }
                    p.AddPolygon(pts.ToArray());
                }
        return devices[kind] = p;
    }
    // The sign of the AI channel: a command prompt.
    public static void DrawPrompt(Graphics g, Rectangle r, Color c) {
        using (Pen p = new Pen(c, r.Width * .058f)) {
            p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
            g.DrawLines(p, new PointF[] { new PointF(r.X + r.Width * .29f, r.Y + r.Height * .34f), new PointF(r.X + r.Width * .45f, r.Y + r.Height * .50f), new PointF(r.X + r.Width * .29f, r.Y + r.Height * .66f) });
            g.DrawLine(p, r.X + r.Width * .53f, r.Y + r.Height * .67f, r.X + r.Width * .72f, r.Y + r.Height * .67f);
        }
    }
    public static void DrawDevice(Graphics g, string kind, RectangleF r, Color c) {
        GraphicsState old = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.Half;
        g.TranslateTransform(r.X, r.Y); g.ScaleTransform(r.Width / 24, r.Height / 24);
        using (Brush b = new SolidBrush(c)) g.FillPath(b, DevicePath(kind));
        g.Restore(old);
    }

    public static GraphicsPath Round(Rectangle r, int d) {
        d = Math.Max(1, Math.Min(d, Math.Min(r.Width, r.Height)));
        GraphicsPath p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
    public static void Fill(Graphics g, Rectangle r, int d, Color fill, Color line) {
        using (GraphicsPath p = Round(r, d)) {
            if (fill != Color.Empty) using (Brush b = new SolidBrush(fill)) g.FillPath(b, p);
            if (line != Color.Empty) using (Pen n = new Pen(line)) g.DrawPath(n, p);
        }
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    // Paper-coloured title bar. Windows 10 doesn't know these attributes and keeps its own colours.
    public static void Chrome(Form f, Color back) {
        int b = ColorTranslator.ToWin32(back), t = ColorTranslator.ToWin32(Soft);
        try { DwmSetWindowAttribute(f.Handle, 35, ref b, 4); DwmSetWindowAttribute(f.Handle, 36, ref t, 4); }
        catch (DllNotFoundException) { }
    }
    public static void InitMenus() { ToolStripManager.Renderer = new MenuLook(); }
    class MenuLook : ToolStripProfessionalRenderer {
        public MenuLook() : base(new MenuColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = Theme.Text; base.OnRenderItemText(e); }
    }
    class MenuColors : ProfessionalColorTable {
        public override Color ToolStripDropDownBackground { get { return Back; } }
        public override Color MenuBorder { get { return Line; } }
        public override Color MenuItemBorder { get { return SideSel; } }
        public override Color MenuItemSelected { get { return SideSel; } }
        public override Color ImageMarginGradientBegin { get { return Back; } }
        public override Color ImageMarginGradientMiddle { get { return Back; } }
        public override Color ImageMarginGradientEnd { get { return Back; } }
    }
    public static ContextMenuStrip Menu() { ContextMenuStrip m = new ContextMenuStrip(); m.Font = Body; m.ShowImageMargin = false; return m; }
}

// Rounded button: text, an icon glyph, or both.
public class RButton : Button {
    public Color Fill = Color.Empty, Hover = Theme.SideSel, Border = Color.Empty;
    public string Icon = ""; // Segoe icon glyph
    public bool LeftAlign;
    bool hot, down;
    public RButton(string text, string icon) {
        Text = text; Icon = icon; ForeColor = Theme.Soft; Font = Theme.Body; Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    public static RButton Primary(string text) { RButton b = new RButton(text, ""); b.Fill = Theme.Accent; b.Hover = Theme.AccentDown; b.ForeColor = Color.White; b.Font = Theme.Bold; return b; }
    public static RButton Outline(string text) { RButton b = new RButton(text, ""); b.Fill = Theme.Card; b.Hover = Theme.Side; b.Border = Theme.Line; return b; }
    static int Measure(string s, Font f) { return Theme.Measure(s, f, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width; }
    int IconWidth { get { return Icon == "" ? 0 : Measure(Icon, Theme.Glyph); } }
    int TextWidth { get { return Text == "" ? 0 : Measure(Text, Font); } }
    int Gap { get { return Icon != "" && Text != "" ? Theme.S(8) : 0; } }
    public int FitWidth { get { return IconWidth + Gap + TextWidth + Theme.S(20); } }
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics;
        g.Clear(Parent == null ? Theme.Back : Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
        Theme.Fill(g, r, Theme.S(16), hot || down ? Hover : Fill, Border);
        if (Focused && ShowFocusCues) Theme.Fill(g, Rectangle.Inflate(r, -2, -2), Theme.S(13), Color.Empty, Fill == Theme.Accent ? Color.White : Theme.Accent);
        int iw = IconWidth, tw = TextWidth, x = LeftAlign ? Theme.S(18) : (Width - iw - Gap - tw) / 2;
        TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        if (iw > 0) TextRenderer.DrawText(g, Icon, Theme.Glyph, new Rectangle(x, Theme.S(1), iw, Height), ForeColor, f);
        if (tw > 0) TextRenderer.DrawText(g, Text, Font, new Rectangle(x + iw + Gap, 0, tw + 2, Height), ForeColor, f);
    }
}

// One kind of PC to choose from: icon and name.
public class DeviceChoice : RadioButton {
    readonly string kind;
    bool hot;
    public DeviceChoice(string text, string deviceKind) {
        Text = text; kind = deviceKind; Font = Theme.Small; Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics; g.Clear(Parent == null ? Theme.Back : Parent.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
        Theme.Fill(g, r, Theme.S(18), Checked ? Theme.AgentFill : hot ? Theme.Side : Theme.Card, Checked || Focused && ShowFocusCues ? Theme.Accent : Theme.Line);
        if (Focused && ShowFocusCues) Theme.Fill(g, Rectangle.Inflate(r, -2, -2), Theme.S(15), Color.Empty, Theme.Accent);
        TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        int d = Theme.S(24), gap = Theme.S(7), w = Theme.Measure(Text, Font, new Size(int.MaxValue, int.MaxValue), f).Width, x = (Width - d - gap - w) / 2;
        Theme.DrawDevice(g, kind, new RectangleF(x, (Height - d) / 2, d, d), Checked ? Theme.AccentText : Theme.Soft);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x + d + gap, 0, w + 2, Height), Checked ? Theme.AccentText : Theme.Text, f);
    }
}

// White rounded box around an input.
public class CardPanel : Panel {
    public int Corner = 12;
    bool active;
    public CardPanel() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); BackColor = Theme.Card; }
    protected override void OnEnter(EventArgs e) { active = true; Invalidate(); base.OnEnter(e); }
    protected override void OnLeave(EventArgs e) { active = false; Invalidate(); base.OnLeave(e); }
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.Clear(Parent == null ? Theme.Back : Parent.BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Theme.Fill(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), Theme.S(2 * Corner), BackColor, active ? Theme.LineFocus : Theme.Line);
        base.OnPaint(e); // the Paint event
    }
}

// Text box with a hint while empty. No native scroll bar: the owner grows it, the wheel scrolls past that.
public class HintBox : TextBox {
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    string hint = "";
    bool composing; // an input method is showing its own text in the box
    public string Hint { get { return hint; } set { if (hint != value) { hint = value; Invalidate(); } } }
    public void ScrollLines(int n) { if (IsHandleCreated) SendMessage(Handle, 0xB6, IntPtr.Zero, (IntPtr)n); } // EM_LINESCROLL
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (TextLength <= 1) Invalidate(); }
    protected override void WndProc(ref Message m) {
        if (m.Msg == 0x20A && Multiline) { ScrollLines(((m.WParam.ToInt64() >> 16) & 0xFFFF) < 0x8000 ? -3 : 3); return; } // WM_MOUSEWHEEL
        base.WndProc(ref m);
        if (m.Msg == 0x10D || m.Msg == 0x10E) { composing = m.Msg == 0x10D; Invalidate(); } // WM_IME_STARTCOMPOSITION, WM_IME_ENDCOMPOSITION
        if ((m.Msg == 0xF || m.Msg == 0x318) && TextLength == 0 && !composing && hint != "") // WM_PAINT, WM_PRINTCLIENT
            using (Graphics g = m.Msg == 0xF ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam))
                TextRenderer.DrawText(g, hint, Font, new Rectangle(1, 0, Width - 2, Height), Theme.Dim, BackColor, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }
}

// Thin scroll bar with the members ChatView needs from VScrollBar.
public class SlimBar : Control {
    int value, min, max = 100, large = 10;
    int grab = -1;
    bool hot;
    public int SmallChange = 1;
    public event EventHandler ValueChanged;
    public SlimBar() {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false);
        Width = Theme.S(12); BackColor = Theme.Back; Cursor = Cursors.Default;
    }
    public int Minimum { get { return min; } set { min = value; Invalidate(); } }
    public int Maximum { get { return max; } set { max = value; Invalidate(); } }
    public int LargeChange { get { return large; } set { large = value; Invalidate(); } }
    int Last { get { return Math.Max(min, max - large + 1); } } // highest reachable value, as in VScrollBar
    public int Value {
        get { return value; }
        set { int v = Math.Max(min, Math.Min(Last, value)); if (v == this.value) return; this.value = v; Invalidate(); if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); }
    }
    Rectangle Thumb {
        get {
            int pad = Theme.S(3), track = Math.Max(1, Height - 2 * pad), w = Theme.S(6);
            int h = Math.Min(track, Math.Max(Theme.S(32), (int)((long)track * large / Math.Max(1, max - min + 1))));
            int y = Last <= min ? 0 : (int)((long)(track - h) * (value - min) / (Last - min));
            return new Rectangle((Width - w) / 2, pad + y, w, h);
        }
    }
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Theme.Fill(e.Graphics, Thumb, Theme.S(6), hot || grab >= 0 ? Theme.LineFocus : Theme.Sand, Color.Empty);
    }
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) {
        if (e.Button != MouseButtons.Left) return;
        Rectangle t = Thumb;
        if (e.Y >= t.Top && e.Y < t.Bottom) grab = e.Y - t.Top; else Value += e.Y < t.Top ? -large : large;
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        if (grab < 0) return;
        int pad = Theme.S(3), room = Height - 2 * pad - Thumb.Height;
        if (room > 0) Value = min + (int)((long)(Last - min) * Math.Max(0, Math.Min(room, e.Y - grab - pad)) / room);
    }
    protected override void OnMouseUp(MouseEventArgs e) { grab = -1; Invalidate(); }
    protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture) grab = -1; base.OnMouseCaptureChanged(e); }
}

// Conversation title in serif with a quiet second line.
public class HeaderBar : Control {
    string sub = "";
    public string Sub { get { return sub; } set { if (sub != value) { sub = value; Invalidate(); } } }
    public int RightSpace;
    public HeaderBar() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false); BackColor = Theme.Back; }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e) {
        TextFormatFlags f = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        int x = Theme.S(22), w = Width - x - RightSpace - Theme.S(16);
        TextRenderer.DrawText(e.Graphics, Text, Theme.Heading, new Rectangle(x, Theme.S(9), w, Theme.S(30)), Theme.Text, f);
        TextRenderer.DrawText(e.Graphics, sub, Theme.Small, new Rectangle(x, Theme.S(39), w, Theme.S(20)), Theme.Dim, f);
        using (Pen p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, 0, Height - 1, Width, Height - 1);
    }
}

// Top of the side bar: the app name and which PC this is. Deliberately no logo and no avatar, so it doesn't look like a conversation.
public class BrandBar : Control {
    public string Pc = "";
    public bool Folded;   // only the button to open the side bar again
    public int Reserve;   // room on the right for that button
    public BrandBar() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false); BackColor = Theme.Side; }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics; g.Clear(BackColor);
        if (!Folded) {
            TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            int x = Theme.S(20), w = Width - x - Reserve;
            TextRenderer.DrawText(g, "LanTalk", Theme.Heading, new Rectangle(x, Theme.S(9), w, Theme.S(30)), Theme.Text, f);
            TextRenderer.DrawText(g, Lang.T("本机：{0}", "This PC: {0}", Pc), Theme.Small, new Rectangle(x + Theme.S(1), Theme.S(39), w, Theme.S(20)), Theme.Dim, f);
        }
        using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, 0, Height - 1, Width, Height - 1); // meets the line under the title on the right
    }
}

// Right edge of the side bar: drag it to change the width, double-click for the usual width.
public class SideGrip : Control {
    public int LineY;               // where the line under the app name crosses
    public event Action<int> Dragged; // x of the mouse in the form
    public event Action Released, Reset;
    bool hot, drag;
    public bool Dragging { get { return drag; } }
    public SideGrip() {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false);
        BackColor = Theme.Side; Cursor = Cursors.SizeWE; Width = Theme.S(6);
    }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics; g.Clear(BackColor);
        using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, 0, LineY, Width, LineY);
        if (drag || hot) using (Brush b = new SolidBrush(drag ? Theme.Accent : Theme.Blend(Theme.Accent, Theme.Side, .55f))) g.FillRectangle(b, Width - Theme.S(2), 0, Theme.S(2), Height);
        else using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, Width - 1, 0, Width - 1, Height);
    }
    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left && e.Clicks == 1) { drag = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        Form f = FindForm();
        if (drag && f != null && Dragged != null) Dragged(f.PointToClient(Cursor.Position).X);
    }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); End(); }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) End(); }
    protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (e.Button == MouseButtons.Left && Reset != null) Reset(); }
    void End() { if (!drag) return; drag = false; Invalidate(); if (Released != null) Released(); }
}

// Conversation list. A caption belongs to the row below it but can't be clicked.
public class ConvList : ListBox {
    public Func<Point, bool> Dead;
    protected override void WndProc(ref Message m) {
        if ((m.Msg == 0x201 || m.Msg == 0x203 || m.Msg == 0x204) && Dead != null && Dead(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)))) return; // button down, double click, right button down
        base.WndProc(ref m);
    }
}

public class RCheck : CheckBox {
    public RCheck() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true); Cursor = Cursors.Hand; }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g = e.Graphics; g.Clear(Parent == null ? Theme.Back : Parent.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias;
        int d = Theme.S(18);
        Rectangle r = new Rectangle(2, (Height - d) / 2, d, d);
        Theme.Fill(g, r, Theme.S(10), Checked ? Theme.Accent : Theme.Card, Checked ? Theme.Accent : Theme.LineFocus);
        if (Checked) using (Pen p = new Pen(Color.White, Theme.S(2))) {
            p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
            g.DrawLines(p, new PointF[] { new PointF(r.X + d * .26f, r.Y + d * .53f), new PointF(r.X + d * .43f, r.Y + d * .70f), new PointF(r.X + d * .75f, r.Y + d * .32f) });
        }
        int x = r.Right + Theme.S(8);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x, Height), ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues) Theme.Fill(g, Rectangle.Inflate(r, 2, 2), Theme.S(13), Color.Empty, Theme.Accent);
    }
}
}
