// What other apps hand to LanTalk through the system Share menu, and copying picked files into the app's folder.
import { Want, common } from '@kit.AbilityKit';
import { systemShare } from '@kit.ShareKit';
import { fileIo as fs } from '@kit.CoreFileKit';
import { uniformTypeDescriptor as utd } from '@kit.ArkData';

export class SharedItem {
  uri: string = '';   // a file
  text: string = '';  // or text
  name: string = '';
}

export function nameOf(uri: string): string {
  let s = uri;
  const q = s.indexOf('?'); if (q >= 0) s = s.substring(0, q);
  s = s.substring(s.lastIndexOf('/') + 1);
  try { s = decodeURIComponent(s); } catch (e) { }
  return s || 'file';
}

export function takeShared(ctx: common.UIAbilityContext, want: Want): void {
  if (want.action !== 'ohos.want.action.sendData') return;
  systemShare.getSharedData(want).then((d: systemShare.SharedData) => {
    const items: SharedItem[] = [];
    for (const r of d.getRecords()) {
      const it = new SharedItem();
      if (r.uri !== undefined && r.uri.length > 0) { it.uri = r.uri; it.name = nameOf(r.uri); }
      else if (r.content !== undefined) { it.text = r.content; }
      else continue;
      items.push(it);
    }
    if (items.length > 0) AppStorage.setOrCreate<SharedItem[]>('shared', items);
  }).catch(() => { });
}

// Copies a file the user picked (or shared) into the app's outbox, so it can still be sent after a restart.
export function intoOutbox(dir: string, uri: string, name: string): string {
  const box = dir + '/outbox/' + Date.now().toString(36) + Math.floor(Math.random() * 1e6).toString(36);
  if (!fs.accessSync(box)) fs.mkdirSync(box, true);
  const dest = box + '/' + name;
  const src = fs.openSync(uri, fs.OpenMode.READ_ONLY);
  try { fs.copyFileSync(src.fd, dest); } finally { fs.closeSync(src); }
  return dest;
}

export function isImage(name: string): boolean { return /\.(jpe?g|png|gif|webp|bmp|heic|heif)$/i.test(name); }
export function mimeOf(name: string): string {
  const ext = name.substring(name.lastIndexOf('.') + 1).toLowerCase();
  try { return utd.getTypeDescriptor(utd.getUniformDataTypeByFilenameExtension('.' + ext)).mimeTypes[0] ?? '*/*'; } catch (e) { return '*/*'; }
}
