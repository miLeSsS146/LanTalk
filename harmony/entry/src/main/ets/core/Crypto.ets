// The same keys and checks as Crypto and Channel in the PC's Core.cs.
import { cryptoFramework } from '@kit.CryptoArchitectureKit';
import { ascii, concat, utf8 } from './Bytes';

export const ALPHABET = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789'; // no I O 0 1

export function random(n: number): Uint8Array {
  return cryptoFramework.createRandom().generateRandomSync(n).data;
}
export function newId(): string {
  const b = random(16);
  let s = '';
  for (let i = 0; i < b.length; i++) s += (b[i] < 16 ? '0' : '') + b[i].toString(16);
  return s;
}
export function isId(s: string): boolean { return /^[0-9a-f]{32}$/.test(s); }

function pbkdf2(password: string, salt: string): Uint8Array {
  const kdf = cryptoFramework.createKdf('PBKDF2|SHA256');
  const spec: cryptoFramework.PBKDF2Spec = { algName: 'PBKDF2', password: utf8(password), salt: ascii(salt), iterations: 100000, keySize: 32 };
  return kdf.generateSecretSync(spec).data;
}
// The network's pairing code (XXXX-XXXX-XXXX-XXXX) -> the key every channel is made from.
export function master(code: string): Uint8Array { return pbkdf2(code, 'LanTalk-v1-pairing'); }
// The one-time code a PC shows for a tablet to join.
export function joinKey(code: string): Uint8Array { return pbkdf2(code.replace(/-/g, '').toUpperCase(), 'LanTalk-v1-join'); }

export function normalizeCode(s: string): string | null {
  let b = '';
  for (const ch of s.toUpperCase()) {
    if (ch === '-' || ch.trim() === '') continue;
    if (ALPHABET.indexOf(ch) < 0) return null;
    if (b.length > 0 && b.length % 5 === 4) b += '-';
    b += ch;
  }
  return b.length === 19 ? b : null;
}

export class Hmac {
  private key: cryptoFramework.SymKey;
  constructor(key: Uint8Array) { this.key = cryptoFramework.createSymKeyGenerator('HMAC').convertKeySync({ data: key }); }
  sum(parts: Uint8Array[]): Uint8Array {
    // a fresh Mac each time: after doFinal the same object doesn't start over
    const spec: cryptoFramework.HmacSpec = { algName: 'HMAC', mdName: 'SHA256' };
    const mac = cryptoFramework.createMac(spec);
    mac.initSync(this.key);
    for (const p of parts) if (p.length > 0) mac.updateSync({ data: p });
    return mac.doFinalSync().data;
  }
}
export function hmac(key: Uint8Array, parts: Uint8Array[]): Uint8Array { return new Hmac(key).sum(parts); }
export function discoveryKey(m: Uint8Array): Uint8Array { return hmac(m, [ascii('discovery')]); }

export class Aes {
  private key: cryptoFramework.SymKey;
  constructor(key: Uint8Array) { this.key = cryptoFramework.createSymKeyGenerator('AES256').convertKeySync({ data: key }); }
  private run(mode: cryptoFramework.CryptoMode, iv: Uint8Array, data: Uint8Array): Uint8Array {
    const c = cryptoFramework.createCipher('AES256|CBC|PKCS7');
    const p: cryptoFramework.IvParamsSpec = { algName: 'IvParamsSpec', iv: { data: iv } };
    c.initSync(mode, this.key, p);
    return c.doFinalSync({ data: data }).data;
  }
  encrypt(iv: Uint8Array, data: Uint8Array): Uint8Array { return this.run(cryptoFramework.CryptoMode.ENCRYPT_MODE, iv, data); }
  decrypt(iv: Uint8Array, data: Uint8Array): Uint8Array { return this.run(cryptoFramework.CryptoMode.DECRYPT_MODE, iv, data); }
}

export function sessionKeys(m: Uint8Array, clientNonce: Uint8Array, serverNonce: Uint8Array): Uint8Array[] {
  const k = (label: string): Uint8Array => hmac(m, [ascii(label), clientNonce, serverNonce]);
  return [k('c2s-enc'), k('c2s-mac'), k('s2c-enc'), k('s2c-mac')];
}
export { concat };
