import { common, Want, wantConstant } from '@kit.AbilityKit';
import { scanBarcode, scanCore } from '@kit.ScanKit';
import { photoAccessHelper } from '@kit.MediaLibraryKit';
import { picker, fileUri, fileIo as fs } from '@kit.CoreFileKit';
import { cameraPicker, camera } from '@kit.CameraKit';
import { pasteboard } from '@kit.BasicServicesKit';
import { image } from '@kit.ImageKit';
import { promptAction } from '@kit.ArkUI';
import { AI, ALL, ChatMsg, ClipNote, Node, Peer, VERSION } from '../core/Node';
import { SharedItem, intoOutbox, isImage, mimeOf, nameOf } from '../core/Share';
import { C } from '../core/Look';
import EntryAbility from '../entryability/EntryAbility';

class Conv {
  id: string = '';
  title: string = '';
  sub: string = '';
  icon: Resource = $r('app.media.ic_prompt');
  tile: string = '';        // clay | olive | '' (a PC)
  online: boolean = false;
  unread: number = 0;
}

function hhmm(t: number): string {
  const d = new Date(t), n = new Date();
  const p = (x: number): string => (x < 10 ? '0' : '') + x;
  const time = p(d.getHours()) + ':' + p(d.getMinutes());
  return d.toDateString() === n.toDateString() ? time : (d.getMonth() + 1) + '月' + d.getDate() + '日 ' + time;
}
function size(n: number): string {
  if (n < 1024) return n + ' B';
  if (n < 1048576) return (n / 1024).toFixed(1) + ' KB';
  if (n < 1073741824) return (n / 1048576).toFixed(1) + ' MB';
  return (n / 1073741824).toFixed(2) + ' GB';
}

@Entry
@Component
struct Index {
  private node: Node = Node.get();
  private ctx: common.UIAbilityContext = AppStorage.get<common.UIAbilityContext>('context') as common.UIAbilityContext;
  @State tick: number = 0;
  @State joined: boolean = Node.get().joined();
  @State current: string = AI;
  @State draft: string = '';
  @State unread: Map<string, number> = new Map<string, number>();
  @State clipNote: ClipNote | null = null;      // mirrors node.clip, so the banner redraws
  @State netError: string = '';
  @StorageLink('shared') shared: SharedItem[] = [];
  @StorageLink('joinPayload') @Watch('onJoinPayload') joinPayload: string = '';
  @State shareTo: string = '';
  @State shareNote: string = '';
  // join screen
  @State joinName: string = 'MatePad';
  @State joinAddr: string = '';
  @State joinCode: string = '';
  @State joinBusy: boolean = false;
  @State joinMsg: string = '';
  @State manualOpen: boolean = false;
  @State settingsOpen: boolean = false;
  @State newName: string = '';
  @State stayOnline: boolean = Node.get().cfg.stayOnline;
  @State autoClip: boolean = Node.get().cfg.autoClip;
  @State putId: string = '';                     // the PC copy that is on the tablet's clipboard now
  private autoTried: string = '';                // tried once on its own; after that the button is there
  // A floating window is about 400 wide: one column, conversations behind a picker.
  @State narrow: boolean = false;
  @State pickerOpen: boolean = false;
  private seenCount: Map<string, number> = new Map<string, number>();
  private scroller: Scroller = new Scroller();
  private listener = (): void => { this.refresh(); };

  aboutToAppear(): void {
    this.node.onChange(this.listener);
    // a note a PC made (.hinote) goes straight into Huawei Notes, which imports it as a new note
    this.node.onFileReceived = (m: ChatMsg): void => { if (/\.hinote$/i.test(m.text)) this.open(m); };
    if (this.node.cfg.name.length > 0) this.joinName = this.node.cfg.name;
    if (this.joinPayload.length > 0) setTimeout((): void => { this.onJoinPayload(); }, 300);
    this.refresh();
  }
  onJoinPayload(): void {
    if (this.joinPayload.length === 0 || this.joined) return;
    const p = this.joinPayload;
    AppStorage.setOrCreate<string>('joinPayload', '');
    this.doJoin(p);
  }
  aboutToDisappear(): void { this.node.offChange(this.listener); }

  refresh(): void {
    // unread: messages that arrived in other conversations since they were last open
    const all = [ALL, AI].concat(this.node.peers.map((p: Peer) => p.id));
    const u = new Map<string, number>();
    for (const c of all) {
      const n = this.node.list(c).filter((m: ChatMsg) => m.from !== this.node.cfg.id).length;
      if (c === this.current || !this.seenCount.has(c)) this.seenCount.set(c, n);
      const d = n - (this.seenCount.get(c) ?? n);
      if (d > 0) u.set(c, d);
    }
    this.unread = u;
    this.clipNote = this.node.clip;
    const n = this.node.clip;
    if (n !== null && this.node.cfg.autoClip && n.kind !== 'files' && n.id !== this.putId && n.id !== this.autoTried) {
      this.autoTried = n.id;
      this.clipToTablet(n, true);
    }
    this.netError = this.node.lastError;
    this.tick++;
  }

  convs(t: number): Conv[] {
    const r: Conv[] = [];
    const ai = new Conv(); ai.id = AI; ai.title = 'Claude 协作'; ai.icon = $r('app.media.ic_prompt'); ai.tile = 'clay'; r.push(ai);
    const all = new Conv(); all.id = ALL; all.title = '所有电脑'; all.icon = $r('app.media.ic_group'); all.tile = 'olive'; r.push(all);
    const ps = this.node.peers.slice().sort((a: Peer, b: Peer) => a.name.localeCompare(b.name));
    for (const p of ps) {
      const c = new Conv(); c.id = p.id; c.title = p.name; c.online = p.online(); c.sub = c.online ? '在线' : '离线';
      const kind = ['tower', 'mini', 'laptop', 'tablet'].indexOf(p.device) >= 0 ? p.device : 'tower';
      c.icon = $r('app.media.dev_' + kind + (c.online ? '' : '_off'));
      r.push(c);
    }
    for (const c of r) c.unread = this.unread.get(c.id) ?? 0;
    return r;
  }
  cur(t: number): Conv { return this.convs(t).find((c: Conv) => c.id === this.current) ?? this.convs(t)[0]; }
  msgs(t: number): ChatMsg[] { return this.node.list(this.current).slice(-200); }
  pick(id: string): void {
    this.current = id; this.pickerOpen = false; this.seenCount.set(id, this.node.list(id).filter((m: ChatMsg) => m.from !== this.node.cfg.id).length);
    this.refresh();
    setTimeout((): void => { this.scroller.scrollEdge(Edge.Bottom); }, 50);
  }

  toast(s: string): void { promptAction.showToast({ message: s, duration: 2500 }); }

  // ---- join ----
  async doJoin(payload: string): Promise<void> {
    const name = this.joinName.trim();
    if (name.length === 0) { this.joinMsg = '请先填平板的名字'; return; }
    this.joinBusy = true; this.joinMsg = '已连上电脑，请在电脑上点“允许”…';
    const r = await this.node.join(payload, name);
    this.joinBusy = false;
    if (!r.ok) { this.joinMsg = r.error; return; }
    this.joinMsg = '';
    this.joined = true;
    await this.node.start();
    const ab = AppStorage.get<EntryAbility>('ability');
    if (ab !== undefined) ab.keepOnline();
    this.toast('已加入，' + r.pcName + ' 同意了');
  }
  scan(): void {
    const opt: scanBarcode.ScanOptions = { scanTypes: [scanCore.ScanType.QR_CODE], enableMultiMode: false, enableAlbum: true };
    scanBarcode.startScanForResult(this.ctx, opt).then((r: scanBarcode.ScanResult) => { this.doJoin(r.originalValue); }).catch(() => { });
  }
  manualJoin(): void {
    const code = this.joinCode.replace(/[\s-]/g, '').toUpperCase();
    const m = this.joinAddr.trim().match(/^(\d+\.\d+\.\d+\.\d+)(?::(\d+))?$/);
    if (m === null) { this.joinMsg = '电脑地址的样子是 192.168.1.56'; return; }
    if (code.length !== 8) { this.joinMsg = '一次性码是 8 位，例如 K7QM-3XPA'; return; }
    this.doJoin('LANTALK-JOIN:1:' + code + ':' + (m[2] ?? '47820') + ':' + m[1]);
  }

  // ---- sending ----
  send(): void {
    if (this.draft.trim().length === 0) return;
    try { this.node.sendText(this.current, this.draft); this.draft = ''; this.pick(this.current); } catch (e) { this.toast((e as Error).message); }
  }
  sendUris(conv: string, uris: string[]): void {
    for (const u of uris) {
      try { const name = nameOf(u); this.node.sendFile(conv, intoOutbox(this.node.dir, u, name), name); }
      catch (e) { this.toast('发不了：' + (e as Error).message); }
    }
    this.pick(conv);
  }
  pickPhotos(): void {
    const o = new photoAccessHelper.PhotoSelectOptions();
    o.MIMEType = photoAccessHelper.PhotoViewMIMETypes.IMAGE_VIDEO_TYPE; o.maxSelectNumber = 20;
    new photoAccessHelper.PhotoViewPicker().select(o).then((r: photoAccessHelper.PhotoSelectResult) => { this.sendUris(this.current, r.photoUris); }).catch(() => { });
  }
  pickFiles(): void {
    const o = new picker.DocumentSelectOptions(); o.maxSelectNumber = 20;
    new picker.DocumentViewPicker(this.ctx).select(o).then((uris: string[]) => { this.sendUris(this.current, uris); }).catch(() => { });
  }
  takePhoto(): void {
    const p: cameraPicker.PickerProfile = { cameraPosition: camera.CameraPosition.CAMERA_POSITION_BACK };
    cameraPicker.pick(this.ctx, [cameraPicker.PickerMediaType.PHOTO], p).then((r: cameraPicker.PickerResult) => {
      if (r.resultCode === 0 && r.resultUri.length > 0) this.sendUris(this.current, [r.resultUri]);
    }).catch(() => { });
  }
  pasteFromTablet(): void {
    const pb = pasteboard.getSystemPasteboard();
    pb.getData().then((d: pasteboard.PasteData) => {
      const t = d.getPrimaryText() ?? '';
      if (t.length === 0) { this.toast('平板剪贴板里没有文字'); return; }
      const n = this.node.shareText(t);
      if (n === 0) { this.draft = this.draft + t; this.toast('没有电脑开着共享剪贴板，已放进输入框'); }
      else this.toast('已发到 ' + n + ' 台电脑的剪贴板');
    }).catch(() => { this.toast('读不到平板剪贴板'); });
  }

  // ---- what arrives ----
  // auto: done by itself when the copy arrives; it says nothing unless it fails, the card shows it.
  clipToTablet(n: ClipNote, auto: boolean = false): void {
    const pb = pasteboard.getSystemPasteboard();
    if (n.kind === 'text') {
      pb.setData(pasteboard.createData(pasteboard.MIMETYPE_TEXT_PLAIN, n.text)).then(() => { this.putId = n.id; })
        .catch((e: Error) => { this.toast('放不进平板剪贴板：' + e.message); });
    } else if (n.kind === 'image') {
      if (!auto) this.toast('正在取图片…');
      this.node.fetchClipImage(n).then(async (png: Uint8Array) => {
        const pm = await image.createImageSource(png.buffer.slice(png.byteOffset, png.byteOffset + png.byteLength)).createPixelMap();
        await pb.setData(pasteboard.createData(pasteboard.MIMETYPE_PIXELMAP, pm));
        this.putId = n.id;
      }).catch((e: Error) => { this.toast('图片取不到：' + e.message); });
    }
  }
  open(m: ChatMsg): void {
    const w: Want = { action: 'ohos.want.action.viewData', uri: fileUri.getUriFromPath(m.path), type: mimeOf(m.text), flags: wantConstant.Flags.FLAG_AUTH_READ_URI_PERMISSION };
    if (/\.hinote$/i.test(m.text)) {  // the system does not offer Notes for these by type: ask it by name
      w.bundleName = 'com.huawei.hmos.hinote'; w.abilityName = 'HiNotePcMainAbility'; w.type = 'openharmony.hinote';
    }
    this.ctx.startAbility(w).catch(() => { this.toast('平板上没有能打开这种文件的应用'); });
  }
  saveOut(m: ChatMsg): void {
    const o = new picker.DocumentSaveOptions(); o.newFileNames = [m.text];
    new picker.DocumentViewPicker(this.ctx).save(o).then((uris: string[]) => {
      if (uris.length === 0) return;
      const dst = fs.openSync(uris[0], fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
      try { fs.copyFileSync(m.path, dst.fd); } finally { fs.closeSync(dst); }
      this.toast('已存好');
    }).catch(() => { });
  }

  // ---- views ----
  build() {
    Stack() {
      if (this.joined) {
        if (this.narrow) { this.NarrowView() } else { this.MainView() }
      } else { this.JoinView() }
      if (this.joined && this.shared.length > 0) { this.ShareSheet() }
      if (this.joined && this.settingsOpen) { this.Settings() }
    }.width('100%').height('100%').backgroundColor(C.back)
    .onAreaChange((o: Area, n: Area) => { this.narrow = (n.width as number) < 600; })
  }

  onlineCount(t: number): number { return this.node.peers.filter((p: Peer) => p.online()).length; }
  ago(t: number): string {
    const s = (Date.now() - t) / 1000;
    if (s < 60) return '刚刚';
    if (s < 3600) return Math.floor(s / 60) + ' 分钟前';
    return hhmm(t);
  }
  othersUnread(t: number): number {
    let n = 0;
    this.unread.forEach((v: number, k: string) => { if (k !== this.current) n += v; });
    return n;
  }

  // ---- floating window ----
  @Builder NarrowView() {
    Column() {
      Row({ space: 10 }) {
        Column() {
          Text('LanTalk').fontSize(19).fontColor(C.text)
          Text(this.onlineCount(this.tick) > 0 ? this.onlineCount(this.tick) + ' 台电脑在线' : Date.now() - this.node.wokeAt < 6000 ? '正在连电脑…' : '没有电脑在线').fontSize(12)
            .fontColor(this.onlineCount(this.tick) > 0 ? C.online : C.dim)
        }.alignItems(HorizontalAlign.Start).layoutWeight(1)
        Button() { Image($r('app.media.ic_settings')).width(20).height(20) }.type(ButtonType.Normal).width(44).height(44).borderRadius(12)
          .backgroundColor(Color.Transparent).onClick(() => { this.newName = this.node.cfg.name; this.settingsOpen = true; })
      }.height(56).width('100%').padding({ left: 18, right: 10 })
      if (this.netError.length > 0) {
        Text(this.netError).fontSize(13).fontColor(C.bad).lineHeight(20).width('100%').padding({ left: 18, right: 18, bottom: 6 })
      }
      if (this.clipNote !== null) { this.ClipCard(this.clipNote as ClipNote) }
      Row({ space: 12 }) {
        PasteButton({ icon: PasteIconStyle.LINES, text: PasteDescription.PASTE, buttonType: ButtonType.Normal })
          .backgroundColor(C.side).fontColor(C.text).iconColor(C.text).fontSize(16).fontWeight(FontWeight.Bold).height(44).borderRadius(12)
          .padding({ left: 16, right: 16 })
          .onClick((e: ClickEvent, r: PasteButtonOnClickResult) => { if (r === PasteButtonOnClickResult.SUCCESS) this.pasteFromTablet(); })
        Text('把平板上复制的文字发到电脑的剪贴板').fontSize(13).lineHeight(18).fontColor(C.dim).layoutWeight(1)
      }.width('100%').padding({ left: 14, right: 14 }).margin({ top: 10 })
      Divider().color(C.line).margin({ left: 14, right: 14, top: 14 })
      this.ConvPicker()
      if (this.pickerOpen) {
        List() {
          ForEach(this.convs(this.tick), (c: Conv) => { ListItem() { this.SideRow(c) } },
            (c: Conv) => 'p' + c.id + c.title + c.online + c.unread + (c.id === this.current))
        }.layoutWeight(1).width('100%').scrollBar(BarState.Off)
      } else {
        List({ scroller: this.scroller, space: 10, initialIndex: Math.max(0, this.msgs(this.tick).length - 1) }) {
          ForEach(this.msgs(this.tick), (m: ChatMsg) => { ListItem() { this.Bubble(m) } }, (m: ChatMsg) => 'n' + m.id + m.state + m.done)
        }.layoutWeight(1).width('100%').padding({ left: 14, right: 14, top: 6, bottom: 6 })
        this.SlimComposer()
      }
    }.width('100%').height('100%')
  }
  @Builder ClipCard(n: ClipNote) {
    Column({ space: 8 }) {
      Row({ space: 8 }) {
        Image($r('app.media.ic_clip_clay')).width(16).height(16)
        Text('电脑剪贴板 · ' + n.fromName + ' · ' + this.ago(n.at)).fontSize(13).fontColor(C.dim).layoutWeight(1)
          .maxLines(1).textOverflow({ overflow: TextOverflow.Ellipsis })
        Button() { Image($r('app.media.ic_close')).width(14).height(14) }.type(ButtonType.Circle).width(32).height(32)
          .backgroundColor(Color.Transparent).onClick(() => { this.node.clip = null; this.refresh(); })
      }.width('100%')
      if (n.kind === 'text') {
        Text(n.text).fontSize(16).lineHeight(24).fontColor(C.text).maxLines(3).textOverflow({ overflow: TextOverflow.Ellipsis }).width('100%')
      } else {
        Text(n.kind === 'image' ? '一张图片' : n.count + ' 个文件，请在电脑上发送').fontSize(15).fontColor(C.soft)
      }
      if (n.kind !== 'files' && this.putId === n.id) {
        Row({ space: 6 }) {
          Image($r('app.media.ic_check_olive')).width(14).height(14).margin({ top: 3 })
          Text('已放到平板剪贴板。把窗口甩回屏幕边上，去笔记里长按粘贴。').fontSize(13).lineHeight(20).fontColor(C.online).layoutWeight(1)
        }.alignItems(VerticalAlign.Top).width('100%')
      } else if (n.kind !== 'files') {
        Button('放到平板剪贴板').type(ButtonType.Normal).height(40).borderRadius(10).backgroundColor(C.side).fontColor(C.text).fontSize(15)
          .border({ width: 1, color: C.line }).onClick(() => this.clipToTablet(n))
      }
    }.alignItems(HorizontalAlign.Start).margin({ left: 14, right: 14, top: 4 }).padding({ left: 16, right: 8, top: 10, bottom: 14 })
    .backgroundColor(Color.White).borderRadius(16).border({ width: 1, color: C.line })
  }
  @Builder ConvPicker() {
    Row({ space: 10 }) {
      Column() { Image(this.cur(this.tick).icon).width(16).height(16) }.width(28).height(28).borderRadius(8).justifyContent(FlexAlign.Center)
        .backgroundColor(this.cur(this.tick).tile === 'clay' ? C.clay : this.cur(this.tick).tile === 'olive' ? C.olive : Color.White)
        .border({ width: this.cur(this.tick).tile === '' ? 1 : 0, color: C.line })
      Text(this.cur(this.tick).title).fontSize(16).fontWeight(FontWeight.Bold).fontColor(C.text).maxLines(1)
        .textOverflow({ overflow: TextOverflow.Ellipsis }).constraintSize({ maxWidth: 220 })
      Image($r('app.media.ic_chevron')).width(14).height(14).rotate({ angle: this.pickerOpen ? 180 : 0 })
      Blank()
      if (!this.pickerOpen && this.othersUnread(this.tick) > 0) {
        Text(this.othersUnread(this.tick) > 99 ? '99+' : this.othersUnread(this.tick).toString()).fontSize(12).fontColor(Color.White)
          .backgroundColor(C.accentDown).borderRadius(10).height(20).constraintSize({ minWidth: 22 }).padding({ left: 6, right: 6 }).textAlign(TextAlign.Center)
      }
    }.height(44).padding({ left: 10, right: 10 }).margin({ left: 8, right: 8, top: 8 }).borderRadius(12).width('auto').alignSelf(ItemAlign.Start)
    .onClick(() => { this.pickerOpen = !this.pickerOpen; })
  }
  @Builder SlimComposer() {
    Row({ space: 4 }) {
      TextInput({ placeholder: '发消息', text: this.draft }).fontSize(15).backgroundColor(Color.Transparent).layoutWeight(1).height(40)
        .padding({ left: 4, right: 4 }).onChange((v: string) => { this.draft = v; }).onSubmit(() => this.send())
      Button() { Image($r('app.media.ic_photo')).width(20).height(20) }.type(ButtonType.Normal).width(40).height(40).borderRadius(10)
        .backgroundColor(Color.Transparent).onClick(() => this.pickPhotos())
      Button() { Image($r('app.media.ic_file')).width(20).height(20) }.type(ButtonType.Normal).width(40).height(40).borderRadius(10)
        .backgroundColor(Color.Transparent).onClick(() => this.pickFiles())
      Button() { Image($r('app.media.ic_send')).width(16).height(16) }.type(ButtonType.Normal).width(44).height(40).borderRadius(10)
        .backgroundColor(C.accent).enabled(this.draft.trim().length > 0).opacity(this.draft.trim().length > 0 ? 1 : 0.5).onClick(() => this.send())
    }.margin({ left: 12, right: 12, top: 6, bottom: 12 }).padding({ left: 10, right: 6, top: 6, bottom: 6 })
    .backgroundColor(Color.White).borderRadius(16).border({ width: 1, color: C.line })
  }

  @Builder JoinView() {
    Row() {
      Column({ space: 26 }) {
        Column({ space: 10 }) {
          Text('加入 LanTalk').fontSize(36).fontColor(C.text).fontWeight(FontWeight.Regular)
          Text('平板加入后，和其他电脑一样：能在频道里聊天、给每台电脑发消息和文件、共享剪贴板。').fontSize(16).fontColor(C.soft).lineHeight(26)
        }.alignItems(HorizontalAlign.Start)
        Column({ space: 8 }) {
          Text('这台平板在列表里叫').fontSize(14).fontColor(C.dim)
          TextInput({ text: this.joinName }).height(52).backgroundColor(Color.White).borderRadius(12).border({ width: 1, color: C.sand })
            .onChange((v: string) => { this.joinName = v; })
        }.alignItems(HorizontalAlign.Start).width('100%')
        Button() {
          Row({ space: 10 }) {
            Image($r('app.media.ic_scan_white')).width(24).height(24)
            Text('扫电脑上的二维码').fontSize(18).fontColor(Color.White)
          }
        }.type(ButtonType.Normal).borderRadius(14).height(60).width('100%').backgroundColor(C.accent).enabled(!this.joinBusy)
        .onClick(() => this.scan())
        Text(this.manualOpen ? '收起手动输入' : '扫不了？手动输入').fontSize(16).fontColor(C.accentText).height(44)
          .onClick(() => { this.manualOpen = !this.manualOpen; })
        if (this.manualOpen) {
          Row({ space: 12 }) {
            Column({ space: 6 }) {
              Text('电脑地址').fontSize(14).fontColor(C.dim)
              TextInput({ placeholder: '192.168.1.56', text: this.joinAddr }).height(52).backgroundColor(Color.White).borderRadius(12).border({ width: 1, color: C.sand })
                .type(InputType.Normal).onChange((v: string) => { this.joinAddr = v; })
            }.layoutWeight(3).alignItems(HorizontalAlign.Start)
            Column({ space: 6 }) {
              Text('一次性码').fontSize(14).fontColor(C.dim)
              TextInput({ placeholder: 'K7QM-3XPA', text: this.joinCode }).height(52).backgroundColor(Color.White).borderRadius(12).border({ width: 1, color: C.sand })
                .onChange((v: string) => { this.joinCode = v; })
            }.layoutWeight(2).alignItems(HorizontalAlign.Start)
          }.width('100%')
          Button('连接').type(ButtonType.Normal).borderRadius(12).height(52).width('100%').backgroundColor(C.side).fontColor(C.text)
            .border({ width: 1, color: C.sand }).enabled(!this.joinBusy).onClick(() => this.manualJoin())
        }
        if (this.joinBusy || this.joinMsg.length > 0) {
          Row({ space: 10 }) {
            if (this.joinBusy) { LoadingProgress().width(24).height(24).color(C.accent) }
            Text(this.joinMsg).fontSize(15).fontColor(this.joinBusy ? C.soft : C.bad).lineHeight(22).layoutWeight(1)
          }.width('100%')
        }
      }.layoutWeight(1).padding(this.narrow ? { left: 20, right: 20, top: 28, bottom: 20 } : { left: 80, right: 64, top: 72, bottom: 48 }).alignItems(HorizontalAlign.Start)
      if (!this.narrow) {
      Column({ space: 30 }) {
        Text('怎么连').fontSize(14).fontColor(C.dim)
        this.Step('1', '在任意一台电脑上', '打开 LanTalk → 设置 → 连接平板，屏幕上会出现二维码。')
        this.Step('2', '在平板上扫码', '平板和电脑要连同一个 Wi‑Fi。码 5 分钟内有效，只能用一次。')
        this.Step('3', '在电脑上点“允许”', '电脑同意后，把配对码加密传给平板。之后所有电脑都认得它。')
        Blank()
        Text('只知道电脑地址的人进不来：没有电脑上显示的码，也没人点“允许”。').fontSize(14).fontColor(C.soft).lineHeight(22)
          .padding({ left: 16, right: 16, top: 14, bottom: 14 }).borderRadius(12).backgroundColor(C.note).width('100%')
      }.width(470).height('100%').backgroundColor(C.side).padding({ left: 48, right: 48, top: 72, bottom: 48 })
      .alignItems(HorizontalAlign.Start).border({ width: { left: 1 }, color: C.line })
      }
    }.width('100%').height('100%').alignItems(VerticalAlign.Top)
  }
  @Builder Step(n: string, head: string, body: string) {
    Row({ space: 16 }) {
      Text(n).fontSize(16).fontWeight(FontWeight.Bold).fontColor(C.back).width(36).height(36).borderRadius(18).backgroundColor(C.text).textAlign(TextAlign.Center)
      Column({ space: 2 }) {
        Text(head).fontSize(16).fontWeight(FontWeight.Bold).fontColor(C.text)
        Text(body).fontSize(16).fontColor(C.soft).lineHeight(26)
      }.alignItems(HorizontalAlign.Start).layoutWeight(1)
    }.alignItems(VerticalAlign.Top)
  }

  @Builder MainView() {
    Row() {
      this.Side()
      this.Chat()
    }.width('100%').height('100%')
  }

  @Builder Side() {
    Column() {
      Row({ space: 8 }) {
        Column() {
          Text('LanTalk').fontSize(24).fontColor(C.text)
          Text('本机：' + this.node.cfg.name).fontSize(13).fontColor(C.dim).maxLines(1).textOverflow({ overflow: TextOverflow.Ellipsis })
        }.alignItems(HorizontalAlign.Start).layoutWeight(1)
        Button() { Image($r('app.media.ic_settings')).width(22).height(22) }.type(ButtonType.Circle).width(48).height(48)
          .backgroundColor(Color.Transparent).onClick(() => { this.newName = this.node.cfg.name; this.settingsOpen = true; })
      }.height(84).width('100%').padding({ left: 24, right: 16 }).border({ width: { bottom: 1 }, color: C.line })
      List() {
        ListItem() { this.Caption('频道') }
        ForEach(this.convs(this.tick).slice(0, 2), (c: Conv) => { ListItem() { this.SideRow(c) } }, (c: Conv) => c.id + c.unread + (c.id === this.current))
        ListItem() { this.Caption('电脑') }
        ForEach(this.convs(this.tick).slice(2), (c: Conv) => { ListItem() { this.SideRow(c) } }, (c: Conv) => c.id + c.title + c.online + c.unread + (c.id === this.current))
      }.layoutWeight(1).width('100%').scrollBar(BarState.Off)
      if (this.netError.length > 0) {
        Text(this.netError).fontSize(13).fontColor(C.bad).lineHeight(20).margin({ left: 16, right: 16, bottom: 8 })
      }
      Text(this.stayOnline ? '切到后台后还会在线几分钟；再久就离线，回到 LanTalk 时自动收齐，电脑上刚复制的也会提示。' : '切到后台会断开，回到 LanTalk 时自动收齐，电脑上刚复制的也会提示。').fontSize(13).fontColor(C.soft).lineHeight(20)
        .padding({ left: 14, right: 14, top: 12, bottom: 12 }).borderRadius(12).backgroundColor(C.note).margin({ left: 16, right: 16, bottom: 16 })
    }.width(300).height('100%').backgroundColor(C.side).border({ width: { right: 1 }, color: C.line })
  }
  @Builder Caption(s: string) {
    Text(s).fontSize(13).fontColor(C.dim).height(44).padding({ left: 24, bottom: 8 }).align(Alignment.BottomStart).width('100%')
  }
  @Builder SideRow(c: Conv) {
    Row({ space: 14 }) {
      Stack({ alignContent: Alignment.BottomEnd }) {
        Column() { Image(c.icon).width(26).height(26) }
          .width(42).height(42).borderRadius(12).justifyContent(FlexAlign.Center)
          .backgroundColor(c.tile === 'clay' ? C.clay : c.tile === 'olive' ? C.olive : (c.online ? Color.White : Color.Transparent))
          .border({ width: c.tile === '' ? 1 : 0, color: c.online ? C.line : C.sand })
        if (c.tile === '' && c.online) {
          Column().width(10).height(10).borderRadius(5).backgroundColor(C.olive).border({ width: 2, color: c.id === this.current ? C.sel : C.side }).translate({ x: 4, y: 4 })
        }
      }
      Column() {
        Text(c.title).fontSize(16).fontColor(C.text).fontWeight(c.unread > 0 ? FontWeight.Bold : FontWeight.Normal).maxLines(1).textOverflow({ overflow: TextOverflow.Ellipsis })
        if (c.sub.length > 0) { Text(c.sub).fontSize(13).fontColor(c.online ? C.online : C.dim) }
      }.alignItems(HorizontalAlign.Start).layoutWeight(1)
      if (c.unread > 0) {
        Text(c.unread > 99 ? '99+' : c.unread.toString()).fontSize(13).fontColor(Color.White).backgroundColor(C.accentDown)
          .borderRadius(12).height(24).constraintSize({ minWidth: 28 }).padding({ left: 8, right: 8 }).textAlign(TextAlign.Center)
      }
    }.height(64).padding({ left: 12, right: 12 }).borderRadius(14).margin({ left: 12, right: 12, top: 2, bottom: 2 })
    .backgroundColor(c.id === this.current ? C.sel : Color.Transparent)
    .onClick(() => this.pick(c.id))
  }

  @Builder Chat() {
    Column() {
      Row() {
        Column() {
          Text(this.cur(this.tick).title).fontSize(24).fontColor(C.text)
          Text(this.current === AI ? '频道 · 各台电脑上的 AI 一起干活' : this.current === ALL ? '频道 · 所有电脑' : this.cur(this.tick).sub)
            .fontSize(13).fontColor(C.dim)
        }.alignItems(HorizontalAlign.Start).layoutWeight(1)
      }.height(84).width('100%').padding({ left: 28, right: 28 }).border({ width: { bottom: 1 }, color: C.line })
      if (this.clipNote !== null) { this.ClipBanner(this.clipNote as ClipNote) }
      List({ scroller: this.scroller, space: 16, initialIndex: Math.max(0, this.msgs(this.tick).length - 1) }) {
        ForEach(this.msgs(this.tick), (m: ChatMsg) => { ListItem() { this.Bubble(m) } }, (m: ChatMsg) => m.id + m.state + m.done)
      }.layoutWeight(1).width('100%').padding({ left: 28, right: 28, top: 18, bottom: 18 })
      this.Composer()
    }.layoutWeight(1).height('100%')
  }

  @Builder ClipBanner(n: ClipNote) {
    Row({ space: 14 }) {
      Image($r('app.media.ic_clip_clay')).width(22).height(22)
      Text() {
        Span(n.fromName + ' 刚复制了' + (n.kind === 'text' ? '：' : n.kind === 'image' ? '一张图片' : ' ' + n.count + ' 个文件')).fontColor(C.dim)
        if (n.kind === 'text') { Span(n.text.replace(/\s+/g, ' ')).fontColor(C.text) }
      }.fontSize(16).maxLines(1).textOverflow({ overflow: TextOverflow.Ellipsis }).layoutWeight(1)
      if (n.kind !== 'files' && this.putId === n.id) {
        Row({ space: 6 }) {
          Image($r('app.media.ic_check_olive')).width(16).height(16)
          Text('已放到平板剪贴板').fontSize(14).fontColor(C.online)
        }
      } else if (n.kind !== 'files') {
        Button('放到平板剪贴板').type(ButtonType.Normal).height(44).borderRadius(10).backgroundColor(C.side).fontColor(C.text)
          .border({ width: 1, color: C.line }).onClick(() => this.clipToTablet(n))
      } else {
        Text('文件请在电脑上发送').fontSize(14).fontColor(C.dim)
      }
      Button() { Image($r('app.media.ic_close')).width(16).height(16) }.type(ButtonType.Circle).width(44).height(44).backgroundColor(Color.Transparent)
        .onClick(() => { this.node.clip = null; this.refresh(); })
    }.margin({ left: 28, right: 28, top: 14 }).padding({ left: 16, right: 10, top: 10, bottom: 10 })
    .backgroundColor(Color.White).borderRadius(14).border({ width: 1, color: C.line })
  }

  @Builder Bubble(m: ChatMsg) {
    Column({ space: 4 }) {
      Text(m.from === this.node.cfg.id ? hhmm(m.time) + this.stateText(m) : (m.fromName + (m.agent.length > 0 ? ' · ' + m.agent : '') + '　' + hhmm(m.time)))
        .fontSize(this.narrow ? 12 : 13).fontColor(m.state === 'fail' ? C.bad : C.dim)
      if (m.kind === 'text') {
        Text(m.text).fontSize(this.narrow ? 15 : 16).lineHeight(this.narrow ? 22 : 24).fontColor(C.text).copyOption(CopyOptions.LocalDevice)
          .padding(this.narrow ? { left: 12, right: 12, top: 8, bottom: 8 } : { left: 16, right: 16, top: 12, bottom: 12 }).borderRadius(this.narrow ? 12 : 14)
          .backgroundColor(m.from === this.node.cfg.id ? C.mine : (m.agent.length > 0 ? C.agentFill : C.side))
          .border({ width: m.from === this.node.cfg.id ? 0 : 1, color: m.agent.length > 0 ? C.agentLine : C.line })
          .constraintSize({ maxWidth: this.narrow ? '88%' : '72%' })
      } else {
        this.FileBubble(m)
      }
    }.width('100%').alignItems(m.from === this.node.cfg.id ? HorizontalAlign.End : HorizontalAlign.Start)
  }
  stateText(m: ChatMsg): string {
    if (m.state === 'queued') return ' · 等对方上线';
    if (m.state === 'sending') return m.kind === 'file' ? ' · 发送中' : ' · 发送中';
    if (m.state === 'fail') return ' · 没发出去：' + m.error;
    if (m.state === 'cancel') return ' · 已取消';
    return '';
  }
  @Builder FileBubble(m: ChatMsg) {
    Column({ space: 10 }) {
      Row({ space: 12 }) {
        this.FileBody(m)
        if (!this.narrow) { this.FileActs(m) }
      }
      if (this.narrow && this.hasActs(m)) { this.FileActs(m) }
    }.alignItems(HorizontalAlign.Start).padding(10).borderRadius(14).backgroundColor(m.from === this.node.cfg.id ? C.mine : C.side)
    .border({ width: m.from === this.node.cfg.id ? 0 : 1, color: C.line })
  }
  hasActs(m: ChatMsg): boolean {
    return (m.state === 'ok' && m.from !== this.node.cfg.id) || (m.state === 'fail' && m.from === this.node.cfg.id);
  }
  @Builder FileBody(m: ChatMsg) {
    Row({ space: 12 }) {
      if (isImage(m.text) && m.path.length > 0 && (m.state === 'ok' || m.from === this.node.cfg.id)) {
        Image(fileUri.getUriFromPath(m.path)).width(64).height(64).borderRadius(10).objectFit(ImageFit.Cover)
      } else {
        Image($r('app.media.ic_file')).width(30).height(30)
      }
      Column({ space: 6 }) {
        Text(m.text).fontSize(16).fontColor(C.text).maxLines(1).textOverflow({ overflow: TextOverflow.Ellipsis })
        if (m.state === 'sending' || m.state === 'recv') {
          Progress({ value: m.done, total: Math.max(1, m.size), type: ProgressType.Linear }).color(C.accent).width(this.narrow ? 180 : 220)
          Text((m.state === 'recv' ? '接收中 ' : '发送中 ') + size(m.done) + ' / ' + size(m.size)).fontSize(13).fontColor(C.dim)
        } else {
          Text(size(m.size) + (m.state === 'ok' ? (m.from === this.node.cfg.id ? ' · 已送达' : ' · 已收到') : m.state === 'fail' ? ' · 失败：' + m.error : ' · 等对方上线')).fontSize(13).fontColor(C.dim)
        }
      }.alignItems(HorizontalAlign.Start).constraintSize({ maxWidth: this.narrow ? 220 : 300 })
    }
  }
  @Builder FileActs(m: ChatMsg) {
    Row({ space: 8 }) {
      if (m.state === 'ok' && m.from !== this.node.cfg.id) {
        Button('打开').type(ButtonType.Normal).height(44).borderRadius(10).backgroundColor(Color.White).fontColor(C.text).border({ width: 1, color: C.sand }).onClick(() => this.open(m))
        Button('存到“文件”').type(ButtonType.Normal).height(44).borderRadius(10).backgroundColor(Color.White).fontColor(C.text).border({ width: 1, color: C.sand }).onClick(() => this.saveOut(m))
      }
      if (m.state === 'fail' && m.from === this.node.cfg.id) {
        Button('重发').type(ButtonType.Normal).height(44).borderRadius(10).backgroundColor(Color.White).fontColor(C.text).border({ width: 1, color: C.sand }).onClick(() => { this.node.retry(m); })
      }
    }
  }

  @Builder Tool(icon: Resource, label: string, act: () => void) {
    Button() {
      Row({ space: 8 }) { Image(icon).width(22).height(22); Text(label).fontSize(16).fontColor(C.soft) }
    }.type(ButtonType.Normal).height(44).padding({ left: 12, right: 12 }).borderRadius(12).backgroundColor(Color.Transparent).onClick(act)
  }
  @Builder Composer() {
    Column({ space: 6 }) {
      TextArea({ placeholder: '发消息到 ' + this.cur(this.tick).title, text: this.draft }).fontSize(16).backgroundColor(Color.Transparent)
        .constraintSize({ minHeight: 44, maxHeight: 160 }).padding({ left: 4, right: 4 })
        .onChange((v: string) => { this.draft = v; })
      Row({ space: 4 }) {
        this.Tool($r('app.media.ic_photo'), '照片', () => this.pickPhotos())
        this.Tool($r('app.media.ic_file'), '文件', () => this.pickFiles())
        this.Tool($r('app.media.ic_camera'), '拍照', () => this.takePhoto())
        PasteButton({ icon: PasteIconStyle.LINES, text: PasteDescription.PASTE, buttonType: ButtonType.Normal })
          .backgroundColor(C.side).fontColor(C.text).iconColor(C.text).fontSize(16).height(44).borderRadius(12).padding({ left: 12, right: 12 })
          .onClick((e: ClickEvent, r: PasteButtonOnClickResult) => { if (r === PasteButtonOnClickResult.SUCCESS) this.pasteFromTablet(); })
        Blank()
        Button() { Image($r('app.media.ic_send')).width(20).height(20) }.type(ButtonType.Normal).width(52).height(46).borderRadius(12)
          .backgroundColor(C.accent).enabled(this.draft.trim().length > 0).opacity(this.draft.trim().length > 0 ? 1 : 0.5).onClick(() => this.send())
      }.width('100%')
    }.margin({ left: 24, right: 24, top: 8, bottom: 22 }).padding({ left: 14, right: 14, top: 12, bottom: 10 })
    .backgroundColor(Color.White).borderRadius(18).border({ width: 1, color: C.line })
  }

  @Builder Settings() {
    Column() {
      Scroll() {
      Column({ space: 18 }) {
        Text('设置').fontSize(24).fontColor(C.text)
        Column({ space: 8 }) {
          Text('这台平板在列表里叫').fontSize(14).fontColor(C.dim)
          Row({ space: 12 }) {
            TextInput({ text: this.newName }).height(52).backgroundColor(Color.White).borderRadius(12).border({ width: 1, color: C.sand })
              .layoutWeight(1).onChange((v: string) => { this.newName = v; })
            Button('改名').type(ButtonType.Normal).height(52).borderRadius(12).backgroundColor(C.accent).fontColor(Color.White)
              .enabled(this.newName.trim().length > 0).onClick(() => { this.node.rename(this.newName); this.settingsOpen = false; this.toast('已改名'); })
          }.width('100%')
        }.alignItems(HorizontalAlign.Start).width('100%')
        Row({ space: 12 }) {
          Column({ space: 4 }) {
            Text('电脑复制后自动放到平板剪贴板').fontSize(16).fontColor(C.text)
            Text('开着时，电脑上一复制，平板剪贴板里就有，在别的应用里直接粘贴。关掉的话，要点聊天上方的“放到平板剪贴板”。').fontSize(13).fontColor(C.dim).lineHeight(20)
          }.alignItems(HorizontalAlign.Start).layoutWeight(1)
          Toggle({ type: ToggleType.Switch, isOn: this.autoClip }).selectedColor(C.accent)
            .onChange((on: boolean) => { this.autoClip = on; this.node.cfg.autoClip = on; this.node.save(); })
        }.width('100%').alignItems(VerticalAlign.Top)
        Row({ space: 12 }) {
          Column({ space: 4 }) {
            Text('切到后台后多在线一会儿').fontSize(16).fontColor(C.text)
            Text('切到别的应用或缩到屏幕边上后，鸿蒙大约再给十分钟网络，之后让它休息；通知栏会有一条 LanTalk 的提示。休息时电脑发的东西会等着，一点开就到。').fontSize(13).fontColor(C.dim).lineHeight(20)
          }.alignItems(HorizontalAlign.Start).layoutWeight(1)
          Toggle({ type: ToggleType.Switch, isOn: this.stayOnline }).selectedColor(C.accent)
            .onChange((on: boolean) => {
              this.stayOnline = on; this.node.cfg.stayOnline = on; this.node.save();
              const a = AppStorage.get<EntryAbility>('ability');
              if (a !== undefined) a.keepOnline();
            })
        }.width('100%')
        Text('边用笔记等应用边拿电脑剪贴板：从屏幕左边或右边向里滑，滑出侧边栏后把 LanTalk 拖出来变成悬浮窗，再按住顶上的小横条甩到屏幕边上缩起来。要用时点一下边上的灰条，一两秒后电脑刚复制的东西就在平板剪贴板里了，再甩回去。悬浮窗一直开着就一直在线。')
          .fontSize(14).lineHeight(22).fontColor(C.soft).padding({ left: 14, right: 14, top: 12, bottom: 12 }).borderRadius(12).backgroundColor(C.note).width('100%')
        Text('本机地址 ' + this.node.localIp() + ' · 端口 47820 · LanTalk 平板版 ' + VERSION).fontSize(14).fontColor(C.dim)
        Column({ space: 8 }) {
          Button('重新加入（换一组电脑，或电脑换了配对码）').type(ButtonType.Normal).height(52).width('100%').borderRadius(12)
            .backgroundColor(C.side).fontColor(C.text).border({ width: 1, color: C.sand })
            .onClick(() => { this.settingsOpen = false; this.node.leave(); this.joined = false; const a = AppStorage.get<EntryAbility>('ability'); if (a !== undefined) a.letGo(); })
          Text('聊天记录和收到的文件留在平板上。').fontSize(13).fontColor(C.dim)
        }.alignItems(HorizontalAlign.Start).width('100%')
        Button('关闭').type(ButtonType.Normal).height(48).width(120).borderRadius(12).backgroundColor(Color.Transparent).fontColor(C.accentText)
          .onClick(() => { this.settingsOpen = false; })
      }.width('100%').padding(this.narrow ? 20 : 28).alignItems(HorizontalAlign.Start)
      }.width(this.narrow ? '94%' : 560).constraintSize({ maxHeight: '94%' }).backgroundColor(C.back).borderRadius(24)
      .scrollBar(BarState.Off).onClick(() => { })
    }.width('100%').height('100%').backgroundColor('#99000000').justifyContent(FlexAlign.Center)
    .onClick(() => { this.settingsOpen = false; })
  }

  // ---- what another app shared ----
  @Builder ShareSheet() {
    Column() {
      Blank()
      Column({ space: 16 }) {
        Row() {
          Text('发到 LanTalk').fontSize(22).fontColor(C.text).layoutWeight(1)
          Text(this.shared.length + (this.shared.every((s: SharedItem) => isImage(s.name)) ? ' 张照片' : ' 项')).fontSize(14).fontColor(C.dim)
        }.width('100%')
        Text('发给谁').fontSize(14).fontColor(C.dim)
        List({ space: 4 }) {
          ForEach(this.convs(this.tick).slice(2).concat(this.convs(this.tick).slice(0, 2)), (c: Conv) => {
            ListItem() {
              Row({ space: 14 }) {
                Column() { Image(c.icon).width(24).height(24) }.width(40).height(40).borderRadius(11).justifyContent(FlexAlign.Center)
                  .backgroundColor(c.tile === 'clay' ? C.clay : c.tile === 'olive' ? C.olive : Color.White).border({ width: c.tile === '' ? 1 : 0, color: C.line })
                Column() {
                  Text(c.title).fontSize(16).fontColor(C.text)
                  Text(c.tile !== '' ? '频道' : c.online ? '在线' : '离线 · 它上线后再送到').fontSize(13).fontColor(c.online ? C.online : C.dim)
                }.alignItems(HorizontalAlign.Start).layoutWeight(1)
                Radio({ value: c.id, group: 'shareTo' }).checked(this.shareTo === c.id).onChange((on: boolean) => { if (on) this.shareTo = c.id; })
              }.height(60).padding({ left: 14, right: 14 }).borderRadius(14)
              .backgroundColor(this.shareTo === c.id ? Color.White : Color.Transparent).onClick(() => { this.shareTo = c.id; })
            }
          }, (c: Conv) => c.id + (this.shareTo === c.id) + c.online)
        }.constraintSize({ maxHeight: 330 })
        TextInput({ placeholder: '附一句话（可不填）', text: this.shareNote }).height(52).backgroundColor(Color.White).borderRadius(12)
          .border({ width: 1, color: C.sand }).onChange((v: string) => { this.shareNote = v; })
        Row({ space: 12 }) {
          Button('取消').type(ButtonType.Normal).height(56).borderRadius(14).backgroundColor(C.side).fontColor(C.text).layoutWeight(1)
            .onClick(() => { AppStorage.setOrCreate<SharedItem[]>('shared', []); })
          Button(this.shareTo.length > 0 ? '发送到 ' + (this.convs(this.tick).find((c: Conv) => c.id === this.shareTo)?.title ?? '') : '先选发给谁')
            .type(ButtonType.Normal).height(56).borderRadius(14).backgroundColor(C.accent).fontColor(Color.White).fontSize(18).layoutWeight(2)
            .enabled(this.shareTo.length > 0).onClick(() => this.sendShared())
        }.width('100%')
      }.width(this.narrow ? '100%' : 640).padding(this.narrow ? { left: 16, right: 16, top: 18, bottom: 18 } : { left: 28, right: 28, top: 22, bottom: 26 }).backgroundColor(C.back).borderRadius({ topLeft: 28, topRight: 28 })
    }.width('100%').height('100%').backgroundColor('#99000000')
  }
  sendShared(): void {
    const to = this.shareTo, items = this.shared;
    AppStorage.setOrCreate<SharedItem[]>('shared', []);
    try {
      if (this.shareNote.trim().length > 0) this.node.sendText(to, this.shareNote.trim());
      for (const it of items) if (it.text.length > 0) this.node.sendText(to, it.text);
    } catch (e) { this.toast((e as Error).message); }
    this.sendUris(to, items.filter((it: SharedItem) => it.uri.length > 0).map((it: SharedItem) => it.uri));
    this.shareNote = '';
  }
}
