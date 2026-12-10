# -*- coding: utf-8 -*-
"""Write in Huawei Notes on the MatePad from this PC, in the note that is open, as if with a stylus.

Needs: the tablet in developer mode with wireless debugging on, DevEco Studio on this PC, and the pen module
installed once with pen.cmd. The tablet side is LanTalk's test module (PenRunner): it runs with `aa test`, listens on the tablet's 127.0.0.1:18765
and injects stylus / finger input through the system test framework. This file starts it, reaches it with `hdc fport`
and turns drawing commands into strokes. All coordinates are screen pixels of the 2800x1840 landscape screen.

  python notepen.py ping                 start the pen server if needed and check it answers
  python notepen.py shot [out.png]       screenshot
  python notepen.py run ops.json         do a list of operations (see OPS below), then screenshot
  python notepen.py stop                 stop the pen server

OPS, one JSON object each:
  {"op":"tool","name":"pen|pencil|marker|eraser|lasso|text|shape"}   pick a tool on the Notes toolbar
  {"op":"color","n":1}                   1..3: the three colour dots at the right end of the toolbar (the tool's favourites)
  {"op":"color","name":"red"}            or "#1E60E0": opens the tool's panel and taps the nearest colour dot there
                                         (pen, pencil, marker, shape); names: black red blue green yellow purple pink cyan
  {"op":"stroke","pts":[[x,y],...]}      one stroke through the points (straight between them)
  {"op":"curve","pts":[[x,y],...]}       one smooth stroke through the points
  {"op":"line","a":[x,y],"b":[x,y]}
  {"op":"arrow","a":[x,y],"b":[x,y]}                    straight arrow
  {"op":"arrow","a":[x,y],"b":[x,y],"through":[x,y]}     curved arrow passing through that point
  {"op":"arc","a":[x,y],"b":[x,y],"through":[x,y]}       curved line, no head
  {"op":"select","at":[x,y]}             show the handles of a shape drawn earlier (finger tap on its line)
  {"op":"handle","from":[x,y],"to":[x,y]}  drag the shape handle nearest `from` (an arrow / arc has three:
                                         start, middle, end; the curve always passes through the middle one)
  {"op":"rect","a":[x,y],"b":[x,y],"r":0}                r = corner radius
  {"op":"ellipse","c":[x,y],"rx":100,"ry":60}
     line, straight arrow, square rect and ellipse are drawn with Notes' shape tool (一笔成形), which turns them into exact
     shapes; an arrow is one stroke: the line, then a short hook back at its end, as a hand would draw it. A curved
     stroke with the hook becomes a curved arrow with three handles; this file then drags the middle one exactly
     onto `through`. (a pen stroke is smoothed by Notes at corners, so one-stroke boxes come out bent). Add "color":1..3 or a colour
     name to pick the shape tool's colour; add "pen":true to draw with the current pen instead. Curves, curved arrows and
     rounded boxes use the pen, one stroke per side / corner.
  {"op":"underline","a":[x,y],"b":[x,y]}               a straight stroke with the current tool (marker: highlight)
  {"op":"text","at":[x,y],"text":"...","width":800}     new text box at that point (Notes' current text style)
  {"op":"lasso","pts":[[x,y],...]} / {"op":"lassorect","a":[x,y],"b":[x,y]}   select (picks the lasso tool)
  {"op":"move","from":[x,y],"to":[x,y]}                drag the selection (press inside it)
  {"op":"pan","dx":0,"dy":-600}                        move the canvas with a finger
  {"op":"tap","at":[x,y]} / {"op":"undo"} / {"op":"wait","s":0.5} / {"op":"shot","out":"x.png"}

What else is on the Notes toolbar (screen x at y 154): pencil 470 (HB, two tips), marker 568, eraser 668 (dot / whole
stroke / lasso erase), lasso 766 (free or rectangle; can limit to images, text boxes, handwriting, attachments; after a
selection a menu above it offers cut, copy, delete, resize, colour, convert, share), text 866 (size, B, I, U, colour,
paragraph on the right of the toolbar), shape 966, image 1064 (camera, picture, scan), stickers 1164, laser pointer 1292,
stylus-only switch 1390 (on: fingers pan the canvas), attachment 1490, timer 1590, paper / template 1688.
Never tap: the eraser panel's 清空笔划 (clears every stroke), the template panel's ✓ (changes the paper), the two AI
buttons at 1790 and 1886 (they send the note to a cloud service). A second tap on the current tool opens its panel;
Back (key 2) closes it.
"""
import json, math, os, secrets, socket, subprocess, sys, time

HDC = os.path.join(os.environ.get('DEVECO', r'D:\DevEco Studio'), r'sdk\default\openharmony\toolchains\hdc.exe')
TABLET = os.environ.get('NOTEPEN_TABLET', '192.168.1.151:34177')   # the tablet's wireless-debugging address
PORT = 18765
BUNDLE = 'io.github.milesss146.lantalk'
STATE = os.path.join(os.environ.get('LOCALAPPDATA', os.path.expanduser('~')), 'NotePen')
TOKEN_FILE = os.path.join(STATE, 'token')

TOOLS = {'pen': 370, 'pencil': 470, 'marker': 568, 'eraser': 668, 'lasso': 766, 'text': 866, 'shape': 966}
TOOLBAR_Y = 154
COLORS = {1: 2310, 2: 2410, 3: 2508}
# each tool's settings panel: where its colour wheel sits; five colour dots follow it, 67 px apart
PANEL_DOTS = {'pen': (236, 1189), 'pencil': (335, 1166), 'marker': (435, 1058), 'shape': (831, 831)}
NAMED = {'black': (20, 20, 20), 'red': (229, 64, 45), 'blue': (31, 96, 224), 'green': (107, 182, 100),
         'yellow': (240, 205, 30), 'purple': (184, 18, 224), 'pink': (218, 131, 182), 'cyan': (70, 178, 227)}
UNDO = (144, 154)
KEY_CTRL, KEY_V = 2072, 2038


def hdc(*args, timeout=60):
    env = dict(os.environ, MSYS_NO_PATHCONV='1')
    return subprocess.run([HDC, *args], capture_output=True, text=True, encoding='utf8', errors='replace',
                          timeout=timeout, env=env).stdout


def sh(cmd, timeout=60):
    return hdc('shell', cmd, timeout=timeout)


class PenError(Exception):
    pass


class Pen:
    def __init__(self):
        self.cur = None        # the Notes tool last picked through this object
        self.sock = None
        self.f = None
        self.token = None

    # ---- connection -------------------------------------------------------------------------------------
    def _connect(self):
        s = socket.create_connection(('127.0.0.1', PORT), timeout=5)
        s.settimeout(120)
        self.sock, self.f = s, s.makefile('r', encoding='utf8')

    def _try_ping(self):
        try:
            if self.sock is None:
                self._connect()
            return self.cmd({'op': 'ping'}) == 'ok pen'
        except (OSError, PenError):
            self.sock = None
            return False

    def start(self):
        if TABLET not in hdc('list', 'targets'):
            hdc('tconn', TABLET)
            if TABLET not in hdc('list', 'targets'):
                raise PenError('the tablet is not connected over hdc (wireless debugging off, or the tablet asleep?)')
        if os.path.exists(TOKEN_FILE):
            self.token = open(TOKEN_FILE).read().strip()
        if 'tcp:%d tcp:%d' % (PORT, PORT) not in hdc('fport', 'ls'):
            hdc('fport', 'tcp:%d' % PORT, 'tcp:%d' % PORT)
        if self.token and self._try_ping():
            return self
        # start a new server with a new token
        if 'uitest start-daemon' not in sh('ps -ef | grep "uitest start-daemon" | grep -v grep'):
            sh('uitest start-daemon default')
            time.sleep(1)
        self.token = secrets.token_hex(16)
        os.makedirs(STATE, exist_ok=True)
        open(TOKEN_FILE, 'w').write(self.token)
        flags = 0x00000008 | 0x00000200 if os.name == 'nt' else 0   # DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP
        log = open(os.path.join(STATE, 'server.log'), 'w')
        subprocess.Popen([HDC, 'shell', 'aa test -b %s -m entry_test -s unittest /ets/testrunner/PenRunner '
                          '-s token %s -w 86400' % (BUNDLE, self.token)],
                         stdout=log, stderr=log, stdin=subprocess.DEVNULL, creationflags=flags,
                         env=dict(os.environ, MSYS_NO_PATHCONV='1'))
        for _ in range(30):
            time.sleep(0.5)
            if self._try_ping():
                return self
        raise PenError('the pen server did not start; see %s' % os.path.join(STATE, 'server.log'))

    def cmd(self, c):
        c = dict(c, token=self.token)
        self.sock.sendall((json.dumps(c) + '\n').encode('utf8'))
        reply = self.f.readline().strip()
        if not reply.startswith('ok'):
            raise PenError('%s: %s' % (c.get('op'), reply or 'no answer'))
        return reply

    def stop(self):
        if self._try_ping():
            try:
                self.cmd({'op': 'quit'})
            except (OSError, PenError):
                pass
        hdc('fport', 'rm', 'tcp:%d' % PORT, 'tcp:%d' % PORT)

    # ---- low level ----------------------------------------------------------------------------------------
    def stroke(self, pts, speed=5000, pressure=0.6):
        flat = []
        for x, y in densify(pts):
            flat += [round(x), round(y)]
        self.cmd({'op': 'pen', 'pts': flat, 'speed': speed, 'pressure': pressure})
        time.sleep(0.05)

    def finger(self, pts, speed=1500):
        flat = []
        for x, y in pts:
            flat += [round(x), round(y)]
        self.cmd({'op': 'touch', 'pts': flat, 'speed': speed})

    def tap(self, x, y, wait=0.5):
        self.cmd({'op': 'click', 'x': round(x), 'y': round(y)})
        time.sleep(wait)

    def keys(self, *k):
        self.cmd({'op': 'keys', 'keys': list(k)})

    def clip(self, text):
        self.cmd({'op': 'clip', 'text': text})

    # ---- Notes ----------------------------------------------------------------------------------------------
    def tool(self, name):
        self.tap(TOOLS[name], TOOLBAR_Y, 0.6)
        self.cur = name

    def _shape_tool(self, color=None):
        prev = self.cur
        if self.cur != 'shape':
            self.tool('shape')
        if isinstance(color, str):
            self.color_named(color)
        elif color:
            self.color(color)
        return prev

    def _shape(self, strokes, color=None):
        """Draw with the shape tool (Notes makes each stroke an exact line / box / ellipse), then go back."""
        prev = self._shape_tool(color)
        for s in strokes:
            self.stroke(s)
            time.sleep(0.5)
        if prev and prev != 'shape':
            self.tool(prev)

    def color(self, n):
        self.tap(COLORS[n], TOOLBAR_Y, 0.5)

    def color_named(self, want):
        """Pick the colour dot in the current tool's panel nearest to `want` (a name or '#rrggbb')."""
        if self.cur not in PANEL_DOTS:
            raise PenError('pick a pen, pencil, marker or shape tool before a named colour')
        rgb = NAMED.get(want) or tuple(int(want.lstrip('#')[i:i + 2], 16) for i in (0, 2, 4))
        self.tap(TOOLS[self.cur], TOOLBAR_Y, 1.0)            # second tap opens the panel
        img = grab()
        x0, y = PANEL_DOTS[self.cur]
        if max(img.getpixel((x0 - 80, y))) > 120:            # the panel's dark background is not there
            raise PenError('the %s panel did not open' % self.cur)
        best = None
        for i in range(5):
            x = x0 + 72 + 67 * i
            # the outer part of the dot: the selected dot is drawn as a coloured ring around a dark centre
            px = [img.getpixel((x + dx, y + dy)) for dx, dy in ((17, 0), (-17, 0), (0, 17), (0, -17), (12, 12),
                                                                 (-12, 12), (12, -12), (-12, -12), (17, 3))]
            c = tuple(sorted(q[k] for q in px)[4] for k in range(3))
            d = sum((a - b) ** 2 for a, b in zip(c, rgb))
            if best is None or d < best[0]:
                best = (d, x, c)
        self.tap(best[1], y, 0.6)
        self.keys(2)                                           # Back closes the panel
        time.sleep(0.6)
        return best[2]

    def undo(self):
        self.tap(*UNDO, wait=0.4)

    def line(self, a, b, pen=False, color=None, **kw):
        if pen:
            self.stroke([a, b], **kw)
        else:
            self._shape([[a, b]], color)

    def arc(self, a, b, through, head=False, color=None, **kw):
        """A curved line or arrow made by the shape tool, then its middle handle dragged exactly onto `through`."""
        # a quadratic curve whose midpoint is `through`
        cx, cy = 2 * through[0] - (a[0] + b[0]) / 2, 2 * through[1] - (a[1] + b[1]) / 2
        pts = [((1 - t) ** 2 * a[0] + 2 * (1 - t) * t * cx + t * t * b[0],
                (1 - t) ** 2 * a[1] + 2 * (1 - t) * t * cy + t * t * b[1]) for t in [i / 40 for i in range(41)]]
        if head:
            px, py = pts[-4]
            ang = math.atan2(b[1] - py, b[0] - px) + math.pi - math.radians(45)
            pts.append((b[0] + 60 * math.cos(ang), b[1] + 60 * math.sin(ang)))
        prev = self._shape_tool(color)
        self.stroke(pts, **kw)
        time.sleep(0.8)
        hs = handles()
        if len(hs) == 3:
            mid = min(hs, key=lambda h: math.hypot(h[0] - through[0], h[1] - through[1]))
            if math.hypot(mid[0] - through[0], mid[1] - through[1]) > 4:
                self.drag(mid, through)
        if prev and prev != 'shape':
            self.tool(prev)

    def drag(self, frm, to):
        """Finger drag with a short hold first (moves a handle or a selection, not the canvas)."""
        self.finger([frm] * 6 + [(frm[0] + (to[0] - frm[0]) * i / 30, frm[1] + (to[1] - frm[1]) * i / 30)
                                 for i in range(1, 31)] + [to] * 3, speed=800)
        time.sleep(0.8)

    def handle(self, frm, to):
        hs = handles()
        if not hs:
            raise PenError('no shape handles on screen: draw or select a shape first')
        h = min(hs, key=lambda q: math.hypot(q[0] - frm[0], q[1] - frm[1]))
        self.drag(h, to)

    def select(self, at):
        if self.cur != 'shape':
            self.tool('shape')
        self.tap(at[0], at[1], 0.8)

    def arrow(self, a, b, head=40, via=None, pen=False, color=None, through=None, **kw):
        if through is not None and not pen:
            self.arc(a, b, through, head=True, color=color, **kw)
            return
        path = [a] + (via or []) + [b]
        px, py = path[-2]
        ang = math.atan2(b[1] - py, b[0] - px)
        heads = []
        for s in (1, -1):
            t = ang + math.pi - s * math.radians(28)
            heads.append([(b[0] + head * math.cos(t), b[1] + head * math.sin(t)), b])
        if via or pen:
            self.stroke(smooth(path) if via else path, **kw)
            for h in heads:
                self.stroke(h, **kw)
        else:   # shape tool: the line and a short hook back at its end, in one stroke, becomes an exact arrow
            t = ang + math.pi - math.radians(45)
            hook = (b[0] + 60 * math.cos(t), b[1] + 60 * math.sin(t))
            self._shape([[a, b, hook]], color)

    def rect(self, a, b, r=0, pen=False, color=None, **kw):
        x0, y0 = min(a[0], b[0]), min(a[1], b[1])
        x1, y1 = max(a[0], b[0]), max(a[1], b[1])
        r = min(r, (x1 - x0) / 2, (y1 - y0) / 2)
        if r <= 0 and not pen:
            self._shape([[(x0, y0), (x1, y0), (x1, y1), (x0, y1), (x0, y0)]], color)
            return
        # with the pen: each side and each corner its own stroke, so nothing gets rounded off or bent
        sides = [[(x0 + r, y0), (x1 - r, y0)], [(x1, y0 + r), (x1, y1 - r)],
                 [(x1 - r, y1), (x0 + r, y1)], [(x0, y1 - r), (x0, y0 + r)]]
        for sd in sides:
            self.stroke(sd, **kw)
        if r > 0:
            for cx, cy, a0 in ((x1 - r, y0 + r, -90), (x1 - r, y1 - r, 0), (x0 + r, y1 - r, 90), (x0 + r, y0 + r, 180)):
                self.stroke([(cx + r * math.cos(math.radians(a0 + 5 * i)), cy + r * math.sin(math.radians(a0 + 5 * i)))
                             for i in range(19)], **kw)

    def ellipse(self, c, rx, ry, pen=False, color=None, **kw):
        n = max(24, int((rx + ry) / 6))
        pts = [(c[0] + rx * math.cos(2 * math.pi * i / n), c[1] + ry * math.sin(2 * math.pi * i / n)) for i in range(n + 1)]
        if pen:
            self.stroke(pts, **kw)
        else:
            self._shape([pts], color)

    def lasso(self, pts):
        self.tool('lasso')
        pts = list(pts) + [pts[0]]
        self.stroke(pts, speed=4000)
        time.sleep(0.6)

    def lassorect(self, a, b):
        x0, y0, x1, y1 = a[0], a[1], b[0], b[1]
        self.lasso([(x0, y0), (x1, y0), (x1, y1), (x0, y1)])

    def move(self, frm, to):
        """Drag the current selection: press, hold a moment, then move slowly so it is not a fling."""
        pts = [frm] * 8 + [(frm[0] + (to[0] - frm[0]) * i / 40, frm[1] + (to[1] - frm[1]) * i / 40)
                           for i in range(1, 41)] + [to] * 4
        self.finger(pts, speed=800)
        time.sleep(0.6)

    def pan(self, dx, dy):
        """Move the canvas by (dx, dy) screen pixels with one finger (Notes in stylus-only mode: fingers pan)."""
        x0, y0 = 1400 - dx / 2, 1000 - dy / 2
        pts = [(x0 + dx * i / 40, y0 + dy * i / 40) for i in range(41)] + [(x0 + dx, y0 + dy)] * 6
        self.finger(pts, speed=1200)
        time.sleep(0.8)

    def text(self, at, text, width=None):
        """A new text box at `at` holding `text` (pasted, so it takes Notes' current text style)."""
        self.tool('text')
        self.tap(at[0], at[1], 1.2)
        if width:
            self.finger([(at[0] + 512, at[1] + 120)] * 6 + [(at[0] + 512 + (width - 512) * i / 20, at[1] + 120)
                                                             for i in range(1, 21)] + [(at[0] + width, at[1] + 120)] * 3,
                        speed=800)
            time.sleep(1.0)
        self.clip(text)
        time.sleep(0.3)
        self.keys(KEY_CTRL, KEY_V)
        time.sleep(0.8)
        self.tool('pen')

    def run(self, ops):
        for o in ops:
            k = o['op']
            if k == 'tool': self.tool(o['name'])
            elif k == 'color':
                if 'name' in o: self.color_named(o['name'])
                else: self.color(o['n'])
            elif k == 'stroke': self.stroke(o['pts'], **_style(o))
            elif k == 'curve': self.stroke(smooth(o['pts']), **_style(o))
            elif k == 'line': self.line(o['a'], o['b'], **_shape_style(o))
            elif k == 'underline': self.line(o['a'], o['b'], pen=True, **_style(o))
            elif k == 'arrow': self.arrow(o['a'], o['b'], head=o.get('head', 40), via=o.get('via'),
                                          through=o.get('through'), **_shape_style(o))
            elif k == 'arc': self.arc(o['a'], o['b'], o['through'], color=o.get('color'), **_style(o))
            elif k == 'select': self.select(o['at'])
            elif k == 'handle': self.handle(o['from'], o['to'])
            elif k == 'rect': self.rect(o['a'], o['b'], r=o.get('r', 0), **_shape_style(o))
            elif k == 'ellipse': self.ellipse(o['c'], o['rx'], o['ry'], **_shape_style(o))
            elif k == 'text': self.text(o['at'], o['text'], o.get('width'))
            elif k == 'lasso': self.lasso(o['pts'])
            elif k == 'lassorect': self.lassorect(o['a'], o['b'])
            elif k == 'move': self.move(o['from'], o['to'])
            elif k == 'pan': self.pan(o.get('dx', 0), o.get('dy', 0))
            elif k == 'tap': self.tap(*o['at'])
            elif k == 'undo': self.undo()
            elif k == 'wait': time.sleep(o.get('s', 0.5))
            elif k == 'shot': shot(o.get('out', 'shot.png'))
            else: raise PenError('unknown op %s' % k)


def _style(o):
    kw = {}
    if 'speed' in o: kw['speed'] = o['speed']
    if 'pressure' in o: kw['pressure'] = o['pressure']
    return kw


def _shape_style(o):
    kw = _style(o)
    if o.get('pen'): kw['pen'] = True
    if 'color' in o: kw['color'] = o['color']
    return kw


def densify(pts, step=12):
    """Points no more than `step` px apart, so Notes sees a steady stroke."""
    out = [tuple(pts[0])]
    for (x0, y0), (x1, y1) in zip(pts, pts[1:]):
        n = max(1, int(math.hypot(x1 - x0, y1 - y0) / step))
        out += [(x0 + (x1 - x0) * i / n, y0 + (y1 - y0) * i / n) for i in range(1, n + 1)]
    return out


def smooth(pts, per=12):
    """Catmull-Rom curve through the points."""
    p = [tuple(pts[0])] + [tuple(q) for q in pts] + [tuple(pts[-1])]
    out = []
    for i in range(1, len(p) - 2):
        p0, p1, p2, p3 = p[i - 1], p[i], p[i + 1], p[i + 2]
        for j in range(per):
            t = j / per
            out.append(tuple(0.5 * ((2 * p1[k]) + (-p0[k] + p2[k]) * t + (2 * p0[k] - 5 * p1[k] + 4 * p2[k] - p3[k]) * t * t
                                    + (-p0[k] + 3 * p1[k] - 3 * p2[k] + p3[k]) * t ** 3) for k in (0, 1)))
    out.append(tuple(pts[-1]))
    return out


def grab():
    """The screen as a PIL image (lossless)."""
    from PIL import Image
    sh('uitest screenCap -p /data/local/tmp/notepen.png')
    tmp = os.path.join(STATE, 'grab.png')
    os.makedirs(STATE, exist_ok=True)
    hdc('file', 'recv', '/data/local/tmp/notepen.png', tmp)
    return Image.open(tmp).convert('RGB')


def handles(img=None):
    """Centres of the blue shape handles (small rings) on screen."""
    img = img or grab()
    w, h = img.size
    px = img.load()
    hits = [(x, y) for y in range(110, h, 3) for x in range(0, w, 3)
            if px[x, y][2] > 200 and px[x, y][0] < 120 and 90 < px[x, y][1] < 200]
    groups = []
    for x, y in hits:
        for g in groups:
            if abs(g[0] / g[2] - x) < 30 and abs(g[1] / g[2] - y) < 30:
                g[0] += x; g[1] += y; g[2] += 1
                break
        else:
            groups.append([x, y, 1])
    out = []
    for gx, gy, n in groups:
        cx, cy = int(gx / n), int(gy / n)
        if n >= 4 and min(px[cx, cy]) > 225:       # a ring: white inside (a blue line is not)
            out.append((gx / n, gy / n))
    return out


def shot(out='shot.png'):
    sh('snapshot_display -f /data/local/tmp/notepen.jpeg')
    tmp = os.path.join(STATE, 'shot.jpeg')
    os.makedirs(STATE, exist_ok=True)
    hdc('file', 'recv', '/data/local/tmp/notepen.jpeg', tmp)
    from PIL import Image
    Image.open(tmp).save(out)
    return out


def main(argv):
    if not argv or argv[0] in ('-h', '--help'):
        print(__doc__)
        return 0
    k = argv[0]
    if k == 'shot':
        print(shot(argv[1] if len(argv) > 1 else 'shot.png'))
        return 0
    pen = Pen()
    if k == 'stop':
        pen.stop()
        print('stopped')
        return 0
    pen.start()
    if k == 'ping':
        print('pen server ready')
    elif k == 'run':
        ops = json.load(open(argv[1], encoding='utf8'))
        pen.run(ops)
        if not any(o.get('op') == 'shot' for o in ops):
            print(shot(os.path.splitext(argv[1])[0] + '_after.png'))
    else:
        print(__doc__)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
