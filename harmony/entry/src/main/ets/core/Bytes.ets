// Byte helpers. The PC side writes integers little-endian (BitConverter).
import { util } from '@kit.ArkTS';

const enc = new util.TextEncoder();
const dec = new util.TextDecoder('utf-8', { ignoreBOM: true });

export function utf8(s: string): Uint8Array { return enc.encodeInto(s); }
export function fromUtf8(b: Uint8Array): string { return dec.decodeToString(b, { stream: false }); }
export function ascii(s: string): Uint8Array {
  const b = new Uint8Array(s.length);
  for (let i = 0; i < s.length; i++) b[i] = s.charCodeAt(i) & 0x7f;
  return b;
}
export function concat(parts: Uint8Array[]): Uint8Array {
  let n = 0;
  for (const p of parts) n += p.length;
  const r = new Uint8Array(n);
  let at = 0;
  for (const p of parts) { r.set(p, at); at += p.length; }
  return r;
}
export function u32(v: number): Uint8Array {
  const b = new Uint8Array(4);
  new DataView(b.buffer).setUint32(0, v >>> 0, true);
  return b;
}
export function readU32(b: Uint8Array, at: number): number { return new DataView(b.buffer, b.byteOffset, b.byteLength).getInt32(at, true); }
export function u64(v: number): Uint8Array {
  const b = new Uint8Array(8);
  const d = new DataView(b.buffer);
  d.setUint32(0, v % 4294967296, true);
  d.setUint32(4, Math.floor(v / 4294967296), true);
  return b;
}
export function same(a: Uint8Array, b: Uint8Array): boolean {
  if (a.length !== b.length) return false;
  let d = 0;
  for (let i = 0; i < a.length; i++) d |= a[i] ^ b[i];
  return d === 0;
}
export function toBuffer(b: Uint8Array): ArrayBuffer {
  return b.byteOffset === 0 && b.byteLength === b.buffer.byteLength ? b.buffer : b.slice().buffer;
}
export function hex(b: Uint8Array): string {
  let s = '';
  for (let i = 0; i < b.length; i++) s += (b[i] < 16 ? '0' : '') + b[i].toString(16);
  return s;
}
