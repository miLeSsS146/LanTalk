// Dragging messages out of the chat, part of Test.cs. No real drag: the data object and the picture are checked directly.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace LanTalk {
static partial class Test {
    static ChatMsg DragMsg(string kind, string state, string path) { ChatMsg m = new ChatMsg(); m.Kind = kind; m.State = state; m.Path = path; m.Text = kind == "text" ? "你好" : "a.png"; return m; }
    static void DragTests() {
        Func<string, bool> yes = delegate { return true; }, no = delegate { return false; };
        Check(DragOut.What(DragMsg("text", "ok", null), true, no) == DragOut.Kind.Text, "drag: a text message drags its text");
        Check(DragOut.What(DragMsg("file", "ok", "D:\\a.png"), false, yes) == DragOut.Kind.File, "drag: a received file drags the file");
        Check(DragOut.What(DragMsg("file", "sending", "D:\\a.png"), true, yes) == DragOut.Kind.File, "drag: a file still being sent is whole here, it drags");
        Check(DragOut.What(DragMsg("file", "recv", "D:\\a.png"), false, yes) == DragOut.Kind.Busy, "drag: a file still arriving doesn't");
        Check(DragOut.What(DragMsg("file", "ok", "D:\\a.png"), false, no) == DragOut.Kind.Gone, "drag: a moved or deleted file doesn't");
        Check(DragOut.What(DragMsg("file", "fail", "D:\\a.png"), false, yes) == DragOut.Kind.Gone, "drag: a file that failed to arrive doesn't");
        ChatMsg shot = DragMsg("run", "ok", "D:\\s.png"); shot.Op = "shot";
        ChatMsg run = DragMsg("run", "ok", null); run.Op = "run";
        Check(DragOut.What(shot, true, yes) == DragOut.Kind.File && DragOut.What(run, true, yes) == DragOut.Kind.None, "drag: a screenshot drags its picture, other remote entries nothing");

        object t = DragOut.Data("第一行\n第二行", null);
        ComTypes.IDataObject d = t as ComTypes.IDataObject;
        Check(d != null && Encoding.Unicode.GetString(Bytes(d, ClipData.CF_UNICODETEXT)).TrimEnd('\0') == "第一行\n第二行", "drag: the whole text goes along");
        string f = Path.Combine(Path.GetTempPath(), "LanTalk 拖出 " + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(f, "x");
        try {
            d = DragOut.Data(null, f) as ComTypes.IDataObject;
            byte[] drop = Bytes(d, ClipData.CF_HDROP);
            Check(Encoding.Unicode.GetString(drop, 20, drop.Length - 20).TrimEnd('\0') == f, "drag: a file goes as itself (CF_HDROP)");
            Check(BitConverter.ToInt32(Bytes(d, ClipData.Id("Preferred DropEffect")), 0) == 1, "drag: copied, never moved out of LanTalk's folder");

            using (ChatView v = new ChatView()) {
                ChatMsg m = DragMsg("text", "ok", null); m.Text = string.Join("\n", Enumerable.Range(1, 12).Select(delegate (int i) { return "第 " + i + " 行"; }).ToArray());
                ChatMsg one = DragMsg("text", "ok", null);
                using (Bitmap g = v.Ghost(m, null)) using (Bitmap g1 = v.Ghost(one, null)) {
                    Check(g.Height < g1.Height * 3 && g.Height > g1.Height * 2, "drag: the picture of a long text shows three lines (" + g1.Height + " / " + g.Height + " px)");
                    Check(g.GetPixel(0, 0).A == 0 && g.GetPixel(g.Width / 2, g.Height - 3).A > 200 && g.GetPixel(g.Width / 2, g.Height - 3).A < 255, "drag: round corners, a little see-through");
                    Check(DragOut.SetImage(d, g, new Point(10, 10)) && d.QueryGetData(Fmt(ClipData.Id("DragImageBits"), ComTypes.TYMED.TYMED_HGLOBAL, -1)) == 0, "drag: Windows takes the picture");
                }
                using (Bitmap thumb = new Bitmap(400, 300)) using (Bitmap g = v.Ghost(DragMsg("file", "ok", f), thumb)) Check(g.Width <= Theme.S(190) && g.Height <= Theme.S(140), "drag: a picture follows the mouse small");
                ChatMsg big = DragMsg("file", "ok", f); big.Text = "报价单.xlsx"; big.Size = 248 * 1024;
                using (Bitmap g = v.Ghost(big, null)) Check(g.Width == Theme.S(220), "drag: a file follows the mouse as a card");
            }
        } finally { File.Delete(f); }
    }
}
}
