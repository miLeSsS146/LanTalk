// The tablet as a LanTalk member: the same discovery, messages and files as Node in the PC's Core.cs.
// It only runs while the app is in front; the PCs keep what they send to it until it says hello again.
import { socket, connection } from '@kit.NetworkKit';
import { hilog } from '@kit.PerformanceAnalysisKit';
import { fileIo as fs } from '@kit.CoreFileKit';
import { Channel, BadMac, JOIN_MAGIC, MAGIC, flag, num, str } from './Channel';
import { discoveryKey, hmac, isId, joinKey, master, newId } from './Crypto';
import { concat, fromUtf8, same, toBuffer, utf8 } from './Bytes';

export const PORT = 47820;
export const ALL = 'all';
export const AI = 'ai';
export const VERSION = '0.3.3';
const CHUNK = 256 * 1024;
const MAX_TEXT = 100000;

export class Peer {
  id: string = '';
  name: string = '';
  ip: string = '';
  port: number = PORT;
  device: string = '';
  lastSeen: number = 0;
  retryAfter: number = 0;
  clip: boolean = false;
  online(): boolean { return Date.now() - this.lastSeen < 12000; }
}

export class ChatMsg {
  id: string = '';
  conv: string = '';
  from: string = '';
  fromName: string = '';
  agent: string = '';
  kind: string = 'text';    // text | file
  text: string = '';
  path: string = '';        // file: where it is here
  state: string = 'queued'; // queued | sending | ok | recv | fail | cancel
  error: string = '';
  time: number = 0;
  size: number = 0;
  done: number = 0;
  pending: string[] = [];
}

export class ClipNote {
  id: string = '';
  from: string = '';
  fromName: string = '';
  kind: string = '';  // text | image | files
  text: string = '';
  w: number = 0;
  h: number = 0;
  total: number = 0;
  count: number = 0;
  at: number = 0;
}

class SavedPeer { id: string = ''; name: string = ''; ip: string = ''; port: number = PORT; device: string = ''; }
class Config {
  id: string = '';
  name: string = '';
  code: string = '';
  stayOnline: boolean = true;   // keep the network in the background (a continuous task)
  autoClip: boolean = true;     // put what a PC copies on the tablet's clipboard at once
  peers: SavedPeer[] = [];
}

export interface JoinResult { ok: boolean; error: string; pcName: string; }

export class Node {
  private static one: Node | null = null;
  static get(): Node { if (Node.one === null) Node.one = new Node(); return Node.one; }

  dir: string = '';
  cfg: Config = new Config();
  peers: Peer[] = [];
  private history: Map<string, ChatMsg[]> = new Map<string, ChatMsg[]>();
  private key: Uint8Array = new Uint8Array(0);
  private disc: Uint8Array = new Uint8Array(0);
  private udp: socket.UDPSocket | null = null;
  private server: socket.TCPSocketServer | null = null;
  private timer: number = -1;
  private busy: Set<string> = new Set<string>();
  private running = false;
  private listeners: (() => void)[] = [];
  clip: ClipNote | null = null;
  onFileReceived: ((m: ChatMsg) => void) | null = null;  // the page opens notes sent from a PC in Huawei Notes
  wokeAt: number = 0;          // when the app last came to the front; the PCs answer within a second or two
  lastError: string = '';

  // ---- setup ----
  load(filesDir: string): void {
    this.dir = filesDir;
    try {
      const t = fs.readTextSync(this.dir + '/config.json');
      const c = JSON.parse(t) as Config;
      this.cfg.id = c.id ?? ''; this.cfg.name = c.name ?? ''; this.cfg.code = c.code ?? ''; this.cfg.peers = c.peers ?? []; this.cfg.stayOnline = c.stayOnline ?? true; this.cfg.autoClip = c.autoClip ?? true;
    } catch (e) { }
    if (!isId(this.cfg.id)) { this.cfg.id = newId(); this.save(); }
    this.peers = [];
    for (const s of this.cfg.peers) {
      if (!isId(s.id)) continue;
      const p = new Peer(); p.id = s.id; p.name = s.name; p.ip = s.ip; p.port = s.port || PORT; p.device = s.device ?? '';
      this.peers.push(p);
    }
    this.loadHistory();
  }
  joined(): boolean { return this.cfg.code.length > 0; }
  save(): void {
    this.cfg.peers = this.peers.map((p: Peer): SavedPeer => { const s = new SavedPeer(); s.id = p.id; s.name = p.name; s.ip = p.ip; s.port = p.port; s.device = p.device; return s; });
    const f = fs.openSync(this.dir + '/config.json.tmp', fs.OpenMode.CREATE | fs.OpenMode.TRUNC | fs.OpenMode.WRITE_ONLY);
    fs.writeSync(f.fd, JSON.stringify(this.cfg));
    fs.closeSync(f);
    fs.renameSync(this.dir + '/config.json.tmp', this.dir + '/config.json');
  }
  onChange(f: () => void): void { this.listeners.push(f); }
  offChange(f: () => void): void { this.listeners = this.listeners.filter((x: () => void) => x !== f); }
  changed(): void { for (const f of this.listeners) { try { f(); } catch (e) { } } }

  // ---- joining: the one-time code from a PC's QR code ----
  async join(payload: string, name: string): Promise<JoinResult> {
    const p = payload.trim().split(':');
    const r: JoinResult = { ok: false, error: '', pcName: '' };
    if (p.length < 5 || p[0] !== 'LANTALK-JOIN' || p[1] !== '1') { r.error = '这不是 LanTalk 电脑上显示的码'; return r; }
    const code = p[2], port = Number(p[3]), ips = p[4].split(',').filter((x: string) => x.length > 0);
    const key = joinKey(code);
    for (const ip of ips) {
      let ch: Channel | null = null;
      try {
        ch = await Channel.connect(ip, port, key, JOIN_MAGIC);
        ch.timeout = 150000;
        const req: Record<string, Object> = { 't': 'join', 'id': this.cfg.id, 'name': name, 'device': 'tablet', 'port': PORT, 'ver': VERSION };
        await ch.sendJson(req);
        const a = await ch.receiveJson();
        ch.close();
        if (!flag(a, 'ok')) { r.error = str(a, 'err') || '电脑拒绝了'; return r; }
        this.cfg.name = name; this.cfg.code = str(a, 'code');
        this.seen(str(a, 'id'), str(a, 'name'), ip, num(a, 'port'), '', false);
        this.save();
        r.ok = true; r.pcName = str(a, 'name');
        return r;
      } catch (e) {
        if (ch !== null) ch.close();
        r.error = e instanceof BadMac ? '码不对或已失效' : '连不上 ' + ip + '：' + (e as Error).message;
      }
    }
    if (r.error === '') r.error = '码里没有电脑地址';
    if (r.error.indexOf('连接已断开') >= 0) r.error = '码不对、已过期或已用过。请在电脑上换一个新码再扫。';
    return r;
  }
  leave(): void {
    this.stop(); this.cfg.code = ''; this.peers = []; this.save();
    this.history.forEach((l: ChatMsg[]) => { // what still waited for the old PCs never goes out now
      for (const m of l) if (m.pending.length > 0 && m.state !== 'ok') { m.pending = []; m.state = 'cancel'; this.append(m); }
    });
    this.changed();
  }
  rename(name: string): void { this.cfg.name = name.trim().substring(0, 40); this.save(); this.hello(false); this.changed(); }

  // ---- running ----
  // The sockets are opened once and kept for the life of the app: closing them on the way into the background and
  // opening them again on the way back raced with the system still releasing the port, and the tablet went deaf.
  private async sockets(): Promise<void> {
    const at: socket.NetAddress = { address: '0.0.0.0', port: PORT, family: 1 };
    try {
      if (this.server === null) {
        const tcp = socket.constructTCPSocketServerInstance();
        tcp.on('connect', (c: socket.TCPSocketConnection) => { this.serve(c); });
        await tcp.listen(at);
        this.server = tcp;
      }
      if (this.udp === null) {
        const u = socket.constructUDPSocketInstance();
        await u.bind(at);
        const ux: socket.UDPExtraOptions = { broadcast: true };
        await u.setExtraOptions(ux);
        let self = false;
        u.on('message', (v: socket.SocketMessageInfo) => {
          this.heardAt = Date.now();
          if (!self && v.remoteInfo.address === '127.0.0.1') { self = true; hilog.info(0x4c54, 'LanTalk', 'udp: hears itself'); }
          this.heard(new Uint8Array(v.message), v.remoteInfo.address);
        });
        this.udp = u; this.heardAt = Date.now(); this.deafTicks = 0;
      }
      if (this.lastError.startsWith('网络端口')) this.lastError = '';
    } catch (e) {
      this.lastError = '网络端口 ' + PORT + ' 打不开：' + ((e as Error).message ?? String(e));
      hilog.error(0x4c54, 'LanTalk', 'sockets: %{public}s', this.lastError);
    }
  }
  async start(): Promise<void> {
    if (this.running || !this.joined()) return;
    this.running = true;
    this.key = master(this.cfg.code); this.disc = discoveryKey(this.key);
    await this.sockets();
    this.hello(false);
    this.tickAt = Date.now();
    this.timer = setInterval(() => {
      this.checkDeaf();
      if (this.udp === null || this.server === null) this.sockets();
      this.hello(false); this.pump(); this.changed();
    }, 3000);
    this.pump();
    this.changed();
  }
  // After a long day of going in and out of the background the UDP socket once stopped handing over what arrived:
  // the system's queue for it sat full, every hello was dropped and all the PCs showed offline while they were there.
  // Each hello also goes to the tablet itself, so something always comes back; when nothing has for about 15 seconds
  // of running (time frozen in the background doesn't count), the socket is closed and opened again.
  private heardAt = 0;
  private tickAt = 0;
  private deafTicks = 0;
  private checkDeaf(): void {
    const now = Date.now(), prev = this.tickAt;
    this.tickAt = now;
    if (this.udp === null || now - prev > 10000) { this.deafTicks = 0; return; }
    this.deafTicks = this.heardAt >= prev ? 0 : this.deafTicks + 1;
    if (this.deafTicks < 5) return;
    hilog.warn(0x4c54, 'LanTalk', 'udp: nothing for %{public}d ms, opening it again', now - this.heardAt);
    const u = this.udp;
    this.udp = null; this.deafTicks = 0;
    try { u.off('message'); } catch (e) { }
    u.close().catch(() => { });
  }
  wake(): void { this.wokeAt = Date.now(); if (this.running) { this.hello(false); this.pump(); } }
  async stop(): Promise<void> {
    if (!this.running) return;
    this.running = false;
    if (this.timer >= 0) clearInterval(this.timer);
    this.timer = -1;
    await this.hello(true);
    for (const p of this.peers) p.lastSeen = 0;
  }

  // ---- discovery ----
  // Every host of the local subnets (at most a /22): routers often don't pass broadcasts between Wi-Fi and cable,
  // and a PC that gets a hello straight to it answers straight back.
  private sweep(): string[] {
    const r: string[] = [];
    try {
      const props = connection.getConnectionPropertiesSync(connection.getDefaultNetSync());
      for (const l of props.linkAddresses) {
        const a = l.address.address.split('.').map((x: string) => Number(x));
        if (a.length !== 4 || l.prefixLength < 22 || l.prefixLength > 30) continue;
        const me = ((a[0] << 24) | (a[1] << 16) | (a[2] << 8) | a[3]) >>> 0;
        const mask = (0xffffffff << (32 - l.prefixLength)) >>> 0, net = (me & mask) >>> 0, last = (net | (~mask >>> 0)) >>> 0;
        for (let ip = net + 1; ip < last; ip++) if (ip !== me) r.push([(ip >>> 24) & 255, (ip >>> 16) & 255, (ip >>> 8) & 255, ip & 255].join('.'));
      }
    } catch (e) { }
    return r;
  }
  // A little of the sweep with each hello, and only while a PC is missing: hundreds of packets at once to addresses
  // nobody has fill the socket's buffer while the system looks for them, and the send then waits on the UI thread.
  private sweepList: string[] = [];
  private sweepAt = 0;
  private sweepStarted = 0;
  private sweepSome(): string[] {
    if (this.peers.length > 0 && this.peers.every((p: Peer) => p.online())) return [];
    if (this.sweepAt >= this.sweepList.length) {
      if (Date.now() - this.sweepStarted < 60000) return [];
      this.sweepList = this.sweep(); this.sweepAt = 0; this.sweepStarted = Date.now();
    }
    const r = this.sweepList.slice(this.sweepAt, this.sweepAt + 24);
    this.sweepAt += 24;
    return r;
  }
  private broadcasts(): string[] {
    const r: string[] = [];
    try {
      const props = connection.getConnectionPropertiesSync(connection.getDefaultNetSync());
      for (const l of props.linkAddresses) {
        const a = l.address.address.split('.').map((x: string) => Number(x));
        if (a.length !== 4 || l.prefixLength <= 0 || l.prefixLength > 30) continue;
        let ip = ((a[0] << 24) | (a[1] << 16) | (a[2] << 8) | a[3]) >>> 0;
        ip = (ip | (0xffffffff >>> l.prefixLength)) >>> 0;
        r.push([(ip >>> 24) & 255, (ip >>> 16) & 255, (ip >>> 8) & 255, ip & 255].join('.'));
      }
    } catch (e) { }
    if (r.length === 0) r.push('255.255.255.255');
    return r;
  }
  localIp(): string {
    try {
      const props = connection.getConnectionPropertiesSync(connection.getDefaultNetSync());
      for (const l of props.linkAddresses) if (l.address.address.indexOf('.') > 0) return l.address.address;
    } catch (e) { }
    return '';
  }
  async hello(bye: boolean): Promise<void> {
    const u = this.udp;
    if (u === null) return;
    const body: Record<string, Object> = { 'id': this.cfg.id, 'name': this.cfg.name, 'port': PORT, 'device': 'tablet', 'ver': VERSION, 'build': '', 'bye': bye, 'clip': true };
    const b = utf8(JSON.stringify(body));
    const pkt = toBuffer(concat([hmac(this.disc, [b]), b]));
    const to: string[] = [];
    for (const p of this.peers) if (p.ip.length > 0) to.push(p.ip + ':' + p.port);
    for (const a of this.broadcasts()) to.push(a + ':' + PORT);
    if (!bye) to.push('127.0.0.1:' + PORT); // comes back to us: proof the socket still hears (checkDeaf)
    if (!bye) for (const a of this.sweepSome()) to.push(a + ':' + PORT);
    const sends: Promise<void>[] = []; // all at once: a send to an address nobody has can wait a long time
    for (const t of Array.from(new Set<string>(to))) {
      const i = t.lastIndexOf(':');
      const o: socket.UDPSendOptions = { data: pkt, address: { address: t.substring(0, i), port: Number(t.substring(i + 1)), family: 1 } };
      sends.push(u.send(o).catch(() => { }));
    }
    await Promise.all(sends);
  }
  private heard(d: Uint8Array, from: string): void {
    if (d.length < 34 || d.length > 4096) return;
    const body = d.subarray(32);
    if (!same(d.subarray(0, 32), hmac(this.disc, [body]))) return;
    try {
      const j = JSON.parse(fromUtf8(body)) as Record<string, Object>;
      const p = this.seen(str(j, 'id'), str(j, 'name'), from, num(j, 'port'), str(j, 'device'), flag(j, 'bye'));
      if (p !== null && !flag(j, 'bye')) p.clip = flag(j, 'clip');
    } catch (e) { }
  }
  private seen(id: string, name: string, ip: string, port: number, device: string, bye: boolean): Peer | null {
    if (!isId(id) || id === this.cfg.id || port < 1 || port > 65535) return null;
    name = name.trim().substring(0, 40) || ip;
    let p = this.peers.find((x: Peer) => x.id === id);
    let save = false;
    if (p === undefined) { if (bye) return null; p = new Peer(); p.id = id; this.peers.push(p); save = true; }
    if (p.name !== name || p.ip !== ip || p.port !== port) { p.name = name; p.ip = ip; p.port = port; save = true; }
    if (device.length > 0 && p.device !== device) { p.device = device; save = true; }
    const came = !bye && !p.online();
    p.lastSeen = bye ? 0 : Date.now();
    if (came) p.retryAfter = 0;
    if (save) this.save();
    if (came) this.pump();
    this.changed();
    return p;
  }
  find(id: string): Peer | undefined { return this.peers.find((p: Peer) => p.id === id); }

  // ---- history: one JSON-lines file per conversation, a later line with the same id wins ----
  private loadHistory(): void {
    this.history.clear();
    let names: string[] = [];
    try { names = fs.listFileSync(this.dir); } catch (e) { }
    for (const f of names) {
      if (!f.startsWith('chat-') || !f.endsWith('.jsonl')) continue;
      const conv = f.substring(5, f.length - 6);
      const map = new Map<string, ChatMsg>();
      try {
        for (const line of fs.readTextSync(this.dir + '/' + f).split('\n')) {
          if (line.length === 0) continue;
          try { const m = JSON.parse(line) as ChatMsg; if (isId(m.id)) { map.delete(m.id); map.set(m.id, Node.fix(m)); } } catch (e) { }
        }
      } catch (e) { }
      const list = Array.from(map.values());
      const known = new Set<string>(this.peers.map((p: Peer) => p.id));
      for (const m of list) {
        if (m.state === 'sending') m.state = 'queued';
        if (m.pending.length > 0 && m.state === 'queued') { // waiting for PCs of an earlier network: they never come
          m.pending = m.pending.filter((id: string) => known.has(id));
          if (m.pending.length === 0) m.state = 'cancel';
        }
        if (m.state === 'recv') { m.state = 'fail'; m.error = '传输中断'; }
      }
      this.history.set(conv, list);
    }
  }
  private static fix(m: ChatMsg): ChatMsg {
    const r = new ChatMsg();
    r.id = m.id; r.conv = m.conv ?? ''; r.from = m.from ?? ''; r.fromName = m.fromName ?? ''; r.agent = m.agent ?? ''; r.kind = m.kind ?? 'text';
    r.text = m.text ?? ''; r.path = m.path ?? ''; r.state = m.state ?? 'ok'; r.error = m.error ?? ''; r.time = m.time ?? 0; r.size = m.size ?? 0;
    r.done = m.done ?? 0; r.pending = Array.isArray(m.pending) ? m.pending : [];
    return r;
  }
  private append(m: ChatMsg): void {
    const f = fs.openSync(this.dir + '/chat-' + m.conv + '.jsonl', fs.OpenMode.CREATE | fs.OpenMode.APPEND | fs.OpenMode.WRITE_ONLY);
    fs.writeSync(f.fd, JSON.stringify(m) + '\n');
    fs.closeSync(f);
  }
  list(conv: string): ChatMsg[] { let l = this.history.get(conv); if (l === undefined) { l = []; this.history.set(conv, l); } return l; }
  private add(m: ChatMsg): void {
    const l = this.list(m.conv);
    const i = l.findIndex((x: ChatMsg) => x.id === m.id);
    if (i >= 0) l.splice(i, 1);
    l.push(m);
    this.append(m);
    this.changed();
  }

  // ---- sending ----
  private own(conv: string, kind: string, text: string): ChatMsg {
    const m = new ChatMsg();
    m.id = newId(); m.conv = conv; m.from = this.cfg.id; m.fromName = this.cfg.name; m.kind = kind; m.text = text; m.time = Date.now(); m.state = 'queued';
    m.pending = conv === ALL || conv === AI ? this.peers.map((p: Peer) => p.id) : [conv];
    if (m.pending.length === 0) throw new Error('还没有发现电脑');
    return m;
  }
  sendText(conv: string, text: string): ChatMsg {
    if (text.trim().length === 0) throw new Error('消息是空的');
    if (text.length > MAX_TEXT) throw new Error('文字太长');
    const m = this.own(conv, 'text', text);
    this.add(m); this.pump();
    return m;
  }
  // path: a file in this app's folder (copied there from the picker or the share sheet)
  sendFile(conv: string, path: string, name: string): ChatMsg {
    const m = this.own(conv, 'file', name);
    m.path = path; m.size = fs.statSync(path).size;
    this.add(m); this.pump();
    return m;
  }
  retry(m: ChatMsg): void {
    if (m.from !== this.cfg.id || (m.state !== 'fail' && m.state !== 'cancel')) return;
    m.error = ''; m.state = 'queued'; m.done = 0;
    m.pending = m.conv === ALL || m.conv === AI ? this.peers.map((p: Peer) => p.id) : [m.conv];
    this.append(m); this.pump(); this.changed();
  }
  private next(peer: string, kind: string): ChatMsg | null {
    let best: ChatMsg | null = null;
    this.history.forEach((l: ChatMsg[]) => {
      for (const m of l) if (m.kind === kind && m.pending.indexOf(peer) >= 0 && m.state !== 'cancel' && (best === null || m.time < best.time)) best = m;
    });
    return best;
  }
  pump(): void {
    if (!this.running) return;
    for (const p of this.peers) {
      if (!p.online() || Date.now() < p.retryAfter) continue;
      for (const kind of ['text', 'file']) {
        const k = p.id + kind;
        if (this.busy.has(k) || this.next(p.id, kind) === null) continue;
        this.busy.add(k);
        this.drain(p, kind).finally(() => { this.busy.delete(k); });
      }
    }
  }
  private header(type: string, p: Peer, m: ChatMsg): Record<string, Object> {
    const d: Record<string, Object> = {
      't': type, 'id': m.id, 'from': this.cfg.id, 'name': this.cfg.name, 'port': PORT, 'to': p.id,
      'conv': m.conv === ALL || m.conv === AI ? m.conv : '', 'agent': m.agent, 'time': m.time, 'text': m.text
    };
    return d;
  }
  private async drain(p: Peer, kind: string): Promise<void> {
    while (this.running) {
      const m = this.next(p.id, kind);
      if (m === null) return;
      m.state = 'sending'; this.changed();
      let error = '', permanent = false;
      let ch: Channel | null = null;
      try {
        ch = await Channel.connect(p.ip, p.port, this.key);
        if (kind === 'text') {
          await ch.sendJson(this.header('text', p, m));
          const r = await ch.receiveJson();
          if (!flag(r, 'ok')) { permanent = true; error = str(r, 'err') || '对方拒绝接收'; }
        } else {
          const r = await this.sendFileTo(ch, p, m);
          if (r.length > 0) { permanent = true; error = r; }
        }
      } catch (e) {
        error = (e as Error).message || '发送失败';
      }
      if (ch !== null) ch.close();
      if (error === '' || permanent) {
        m.pending = m.pending.filter((x: string) => x !== p.id);
        if (permanent) m.error = p.name + '：' + error;
        m.state = m.pending.length > 0 ? 'queued' : (m.error.length > 0 ? 'fail' : 'ok');
        if (error === '') p.lastSeen = Date.now();
      } else { m.state = 'queued'; m.done = 0; p.retryAfter = Date.now() + 5000; }
      this.append(m); this.changed();
      if (error !== '' && !permanent) return;
    }
  }
  // '' when delivered, else why the other side refused it
  private async sendFileTo(ch: Channel, p: Peer, m: ChatMsg): Promise<string> {
    let size = 0;
    try { size = fs.statSync(m.path).size; } catch (e) { return '原文件已不存在'; }
    const h = this.header('file', p, m);
    const f: Record<string, Object> = { 'p': m.text, 's': size };
    h['total'] = size; h['files'] = [f]; h['folder'] = false;
    m.size = size; m.done = 0;
    ch.timeout = 60000;
    await ch.sendJson(h);
    const r = await ch.receiveJson();
    if (!flag(r, 'ok')) return str(r, 'err') || '对方拒绝接收';
    if (flag(r, 'have')) return '';
    const file = fs.openSync(m.path, fs.OpenMode.READ_ONLY);
    try {
      const buf = new ArrayBuffer(CHUNK);
      let at = 0, tick = Date.now();
      while (at < size) {
        const n = fs.readSync(file.fd, buf, { offset: at, length: Math.min(CHUNK, size - at) });
        if (n <= 0) return '发送过程中文件被修改';
        await ch.send(new Uint8Array(buf, 0, n).slice());
        at += n; m.done = at;
        if (Date.now() - tick > 200) { tick = Date.now(); this.changed(); }
      }
    } finally { fs.closeSync(file); }
    const done = await ch.receiveJson();
    return flag(done, 'ok') ? '' : (str(done, 'err') || '对方保存失败');
  }

  // ---- receiving ----
  private async serve(c: socket.TCPSocketConnection): Promise<void> {
    let ch: Channel | null = null;
    try {
      ch = await Channel.accept(c, (magic: Uint8Array): Uint8Array | null => same(magic, MAGIC) ? this.key : null);
      const h = await ch.receiveJson();
      const from = str(h, 'from'), id = str(h, 'id'), type = str(h, 't');
      const reply = async (ok: boolean, err: string): Promise<void> => { const o: Record<string, Object> = { 'ok': ok, 'err': err, 'err_en': '' }; await ch!.sendJson(o); };
      if (str(h, 'to') !== this.cfg.id) { await reply(false, '这条消息不是发给本机的'); return; }
      if (!isId(from) || from === this.cfg.id || !isId(id)) return;
      this.seen(from, str(h, 'name'), ch.remoteIp(), num(h, 'port'), '', false);
      if (type === 'key' || type === 'control') { await reply(false, '平板不能被控制'); return; }
      if (type === 'clip') { await this.serveClip(ch, h, from); return; }
      if (type === 'clipget') { await reply(false, '平板没有可取的内容'); return; }
      const g = str(h, 'conv');
      const m = new ChatMsg();
      m.id = id; m.conv = g === ALL || g === AI ? g : from; m.from = from; m.fromName = str(h, 'name').substring(0, 40); m.agent = str(h, 'agent').substring(0, 20);
      m.time = num(h, 'time'); m.text = str(h, 'text').substring(0, MAX_TEXT);
      const have = this.list(m.conv).some((x: ChatMsg) => x.id === id && x.state === 'ok');
      if (type === 'text') {
        m.kind = 'text'; m.state = 'ok';
        if (!have) this.add(m);
        await reply(true, '');
      } else if (type === 'file') {
        if (have) { const o: Record<string, Object> = { 'ok': true, 'have': true }; await ch.sendJson(o); return; }
        await this.receiveFile(ch, h, m, reply);
      } else await reply(false, '版本不一致');
    } catch (e) {
    } finally {
      if (ch !== null) ch.close(); else c.close().catch(() => {});
    }
  }
  static safeName(s: string): string {
    let r = s.replace(/[\\/:*?"<>|\u0000-\u001f]/g, '_').trim();
    while (r.endsWith('.')) r = r.substring(0, r.length - 1);
    return r.substring(0, 150) || 'file';
  }
  recvDir(): string { const d = this.dir + '/received'; Node.mkdirs(d); return d; }
  // mkdirSync throws when the folder is already there
  static mkdirs(d: string): void { if (!fs.accessSync(d)) fs.mkdirSync(d, true); }
  private unique(dir: string, name: string): string {
    let p = dir + '/' + name;
    const dot = name.lastIndexOf('.');
    const stem = dot > 0 ? name.substring(0, dot) : name, ext = dot > 0 ? name.substring(dot) : '';
    for (let i = 1; fs.accessSync(p); i++) p = dir + '/' + stem + ' (' + i + ')' + ext;
    return p;
  }
  private async receiveFile(ch: Channel, h: Record<string, Object>, m: ChatMsg, reply: (ok: boolean, err: string) => Promise<void>): Promise<void> {
    m.kind = 'file'; m.state = 'recv'; m.size = num(h, 'total');
    m.text = Node.safeName(m.text);
    const folder = flag(h, 'folder');
    const files = h['files'] as Record<string, Object>[];
    if (!Array.isArray(files) || files.length === 0) { await reply(false, '文件列表无效'); return; }
    let sum = 0;
    for (const f of files) { const s = num(f, 's'); if (s < 0) { await reply(false, '文件列表无效'); return; } sum += s; }
    if (sum !== m.size || (!folder && files.length !== 1)) { await reply(false, '文件列表无效'); return; }
    const stage = this.recvDir() + '/.recv-' + m.id;
    try { fs.rmdirSync(stage); } catch (e) { }
    Node.mkdirs(stage);
    this.add(m);
    await reply(true, '');
    ch.timeout = 60000;
    try {
      let tick = Date.now();
      for (const f of files) {
        const rel = folder ? str(f, 'p').split(/[\\/]/).map((x: string) => Node.safeName(x)).filter((x: string) => x !== '.' && x !== '..').join('/') : m.text;
        const dest = stage + '/' + rel;
        const slash = dest.lastIndexOf('/');
        Node.mkdirs(dest.substring(0, slash));
        const out = fs.openSync(dest, fs.OpenMode.CREATE | fs.OpenMode.TRUNC | fs.OpenMode.WRITE_ONLY);
        try {
          let left = num(f, 's');
          while (left > 0) {
            const d = await ch.receive();
            if (d.length === 0 || d.length > left) throw new Error('数据长度错误');
            fs.writeSync(out.fd, toBuffer(d));
            left -= d.length; m.done += d.length;
            if (Date.now() - tick > 200) { tick = Date.now(); this.changed(); }
          }
        } finally { fs.closeSync(out); }
      }
      const top = folder ? stage + '/' + (str(files[0], 'p').split(/[\\/]/)[0] ? Node.safeName(str(files[0], 'p').split(/[\\/]/)[0]) : m.text) : stage + '/' + m.text;
      const final = this.unique(this.recvDir(), folder ? Node.safeName(top.substring(top.lastIndexOf('/') + 1)) : m.text);
      fs.renameSync(top, final);
      m.path = final; m.state = 'ok'; m.done = m.size;
      this.append(m); this.changed();
      await reply(true, '');
      if (!folder && this.onFileReceived !== null) { try { this.onFileReceived(m); } catch (e) { } }
    } catch (e) {
      m.state = 'fail'; m.error = '传输中断：' + ((e as Error).message ?? String(e));
      this.append(m); this.changed();
    } finally {
      try { fs.rmdirSync(stage); } catch (e) { }
    }
  }

  // ---- shared clipboard: PCs tell what they copied; text comes along at once ----
  private async serveClip(ch: Channel, h: Record<string, Object>, from: string): Promise<void> {
    const p = this.find(from);
    if (p === undefined) return;
    const n = new ClipNote();
    n.id = str(h, 'id'); n.from = from; n.fromName = p.name; n.kind = str(h, 'kind'); n.text = str(h, 'text');
    n.w = num(h, 'w'); n.h = num(h, 'h'); n.total = num(h, 'total'); n.at = Date.now();
    const items = h['items'] as Record<string, Object>[];
    n.count = Array.isArray(items) ? items.length : 0;
    p.clip = true;
    const ok: Record<string, Object> = { 'ok': n.kind === 'text' || n.kind === 'image' || n.kind === 'files', 'err': '', 'err_en': '' };
    await ch.sendJson(ok);
    if (n.kind === 'text' && n.text.length === 0) return;
    this.clip = n;
    this.changed();
  }
  // The picture another PC copied, as PNG bytes.
  async fetchClipImage(n: ClipNote): Promise<Uint8Array> {
    const p = this.find(n.from);
    if (p === undefined) throw new Error('找不到那台电脑');
    const ch = await Channel.connect(p.ip, p.port, this.key);
    try {
      const h: Record<string, Object> = { 't': 'clipget', 'id': n.id, 'from': this.cfg.id, 'name': this.cfg.name, 'port': PORT, 'to': n.from, 'i': -1, 'off': 0 };
      await ch.sendJson(h);
      const r = await ch.receiveJson();
      if (!flag(r, 'ok')) throw new Error(str(r, 'err') || '那台拒绝了');
      const size = num(r, 'size');
      const parts: Uint8Array[] = [];
      let got = 0;
      ch.timeout = 30000;
      while (got < size) { const d = await ch.receive(); parts.push(d); got += d.length; }
      return concat(parts);
    } finally { ch.close(); }
  }
  // Tells the PCs that share their clipboard what was copied on the tablet (text only).
  shareText(text: string): number {
    let n = 0;
    const id = newId();
    for (const p of this.peers) {
      if (!p.online() || !p.clip) continue;
      n++;
      const h: Record<string, Object> = { 't': 'clip', 'id': id, 'from': this.cfg.id, 'name': this.cfg.name, 'port': PORT, 'to': p.id, 'kind': 'text', 'text': text, 'w': 0, 'h': 0, 'total': 0, 'items': [] as Object[] };
      Channel.connect(p.ip, p.port, this.key).then(async (ch: Channel) => {
        try { await ch.sendJson(h); await ch.receiveJson(); } catch (e) { } finally { ch.close(); }
      }).catch(() => {});
    }
    return n;
  }
}
