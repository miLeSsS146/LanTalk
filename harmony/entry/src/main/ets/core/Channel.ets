// One encrypted TCP connection, byte for byte like Channel in the PC's Core.cs:
// "LTK1" (or "LTJ1" to join) + 32-byte nonce each way, then frames: length | iv | AES-256-CBC | HMAC-SHA256(seq, iv, ct).
import { socket } from '@kit.NetworkKit';
import { Aes, Hmac, random, sessionKeys } from './Crypto';
import { ascii, concat, fromUtf8, readU32, same, toBuffer, u32, u64, utf8 } from './Bytes';

export const MAGIC = ascii('LTK1');
export const JOIN_MAGIC = ascii('LTJ1');
const MAX_FRAME = 8 * 1024 * 1024;

export class BadMac extends Error {}

// Bytes as they arrive, read back in the sizes asked for.
class Inbox {
  private parts: Uint8Array[] = [];
  private have = 0;
  private closed = false;
  private wake: (() => void) | null = null;
  push(b: Uint8Array): void { this.parts.push(b); this.have += b.length; this.poke(); }
  end(): void { this.closed = true; this.poke(); }
  private poke(): void { const w = this.wake; this.wake = null; if (w !== null) w(); }
  async read(n: number, ms: number): Promise<Uint8Array> {
    const until = Date.now() + ms;
    while (this.have < n) {
      if (this.closed) throw new Error('连接已断开');
      const left = until - Date.now();
      if (left <= 0) throw new Error('超时');
      await new Promise<void>((ok: () => void) => {
        const t = setTimeout(() => { this.wake = null; ok(); }, left);
        this.wake = () => { clearTimeout(t); ok(); };
      });
    }
    const r = new Uint8Array(n);
    let at = 0;
    while (at < n) {
      const p = this.parts[0];
      const k = Math.min(p.length, n - at);
      r.set(p.subarray(0, k), at);
      at += k;
      if (k === p.length) this.parts.shift(); else this.parts[0] = p.subarray(k);
    }
    this.have -= n;
    return r;
  }
}

// Either side of a TCP connection.
export interface Wire {
  send(b: Uint8Array): Promise<void>;
  close(): void;
  remote(): string;
}

class ClientWire implements Wire {
  s: socket.TCPSocket;
  ip: string;
  constructor(s: socket.TCPSocket, ip: string) { this.s = s; this.ip = ip; }
  async send(b: Uint8Array): Promise<void> { const o: socket.TCPSendOptions = { data: toBuffer(b) }; await this.s.send(o); }
  close(): void { this.s.close().catch(() => {}); }
  remote(): string { return this.ip; }
}
export class ServerWire implements Wire {
  c: socket.TCPSocketConnection;
  ip: string;
  constructor(c: socket.TCPSocketConnection, ip: string) { this.c = c; this.ip = ip; }
  async send(b: Uint8Array): Promise<void> { const o: socket.TCPSendOptions = { data: toBuffer(b) }; await this.c.send(o); }
  close(): void { this.c.close().catch(() => {}); }
  remote(): string { return this.ip; }
}

export class Channel {
  private wire: Wire;
  private inbox: Inbox;
  private sendEnc: Aes; private sendMac: Hmac; private recvEnc: Aes; private recvMac: Hmac;
  private sendSeq = 0; private recvSeq = 0;
  timeout = 10000;

  private constructor(wire: Wire, inbox: Inbox, keys: Uint8Array[], client: boolean) {
    this.wire = wire; this.inbox = inbox;
    this.sendEnc = new Aes(client ? keys[0] : keys[2]); this.sendMac = new Hmac(client ? keys[1] : keys[3]);
    this.recvEnc = new Aes(client ? keys[2] : keys[0]); this.recvMac = new Hmac(client ? keys[3] : keys[1]);
  }
  remoteIp(): string { return this.wire.remote(); }

  static async connect(ip: string, port: number, key: Uint8Array, magic: Uint8Array = MAGIC): Promise<Channel> {
    const s = socket.constructTCPSocketInstance();
    const inbox = new Inbox();
    s.on('message', (v: socket.SocketMessageInfo) => inbox.push(new Uint8Array(v.message)));
    s.on('close', () => inbox.end());
    s.on('error', () => inbox.end());
    try {
      const opt: socket.TCPConnectOptions = { address: { address: ip, port: port, family: 1 }, timeout: 4000 };
      await s.connect(opt);
      const extra: socket.TCPExtraOptions = { keepAlive: true, OOBInline: false, TCPNoDelay: true, socketTimeout: 0 };
      await s.setExtraOptions(extra).catch(() => {});
      const wire = new ClientWire(s, ip);
      const mine = random(32);
      await wire.send(concat([magic, mine]));
      const theirs = await inbox.read(32, 10000);
      return new Channel(wire, inbox, sessionKeys(key, mine, theirs), true);
    } catch (e) {
      s.close().catch(() => {});
      throw e as Error;
    }
  }
  // keyFor: the key for the magic the other side sent, null to hang up.
  static async accept(c: socket.TCPSocketConnection, keyFor: (magic: Uint8Array) => Uint8Array | null): Promise<Channel> {
    const inbox = new Inbox();
    c.on('message', (v: socket.SocketMessageInfo) => inbox.push(new Uint8Array(v.message)));
    c.on('close', () => inbox.end());
    c.on('error', () => inbox.end());
    let ip = '';
    try { ip = (await c.getRemoteAddress()).address; } catch (e) { }
    const wire = new ServerWire(c, ip);
    const magic = await inbox.read(4, 10000);
    const key = keyFor(magic);
    if (key === null) { wire.close(); throw new Error('bad magic'); }
    const theirs = await inbox.read(32, 10000);
    const mine = random(32);
    await wire.send(mine);
    return new Channel(wire, inbox, sessionKeys(key, theirs, mine), false);
  }

  async send(data: Uint8Array): Promise<void> {
    const iv = random(16);
    const ct = this.sendEnc.encrypt(iv, data);
    const mac = this.sendMac.sum([u64(this.sendSeq++), iv, ct]);
    await this.wire.send(concat([u32(16 + ct.length + 32), iv, ct, mac]));
  }
  async receive(): Promise<Uint8Array> {
    const len = readU32(await this.inbox.read(4, this.timeout), 0);
    if (len < 64 || len > MAX_FRAME) throw new Error('bad frame');
    const f = await this.inbox.read(len, this.timeout);
    const iv = f.subarray(0, 16), ct = f.subarray(16, len - 32), mac = f.subarray(len - 32);
    if (!same(mac, this.recvMac.sum([u64(this.recvSeq++), iv, ct]))) throw new BadMac('配对码不一致');
    return this.recvEnc.decrypt(iv, ct);
  }
  async sendJson(o: Object): Promise<void> { await this.send(utf8(JSON.stringify(o))); }
  async receiveJson(): Promise<Record<string, Object>> { return JSON.parse(fromUtf8(await this.receive())) as Record<string, Object>; }
  close(): void { this.wire.close(); }
}

export function str(d: Record<string, Object>, k: string): string { const v = d[k]; return v === undefined || v === null ? '' : String(v); }
export function num(d: Record<string, Object>, k: string): number { const v = d[k]; return typeof v === 'number' ? v as number : (v === undefined || v === null ? 0 : Number(v)); }
export function flag(d: Record<string, Object>, k: string): boolean { return d[k] === true; }
export { same };
