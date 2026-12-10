// Pen server: lets a PC draw in whatever app is in front (Huawei Notes) as if with a stylus.
// Started with `aa test -b io.github.milesss146.lantalk -m entry_test -s unittest /ets/testrunner/PenRunner`.
// Listens on 127.0.0.1 only; the PC reaches it through `hdc fport`. One JSON command per line, one reply line.
// Every command must carry the token given with `-s token <random>`, so other apps on the tablet can't use it.
import { TestRunner, abilityDelegatorRegistry } from '@kit.TestKit';
import { Driver, PointerMatrix } from '@kit.TestKit';
import { socket } from '@kit.NetworkKit';
import { util } from '@kit.ArkTS';
import { BusinessError, pasteboard } from '@kit.BasicServicesKit';

const PORT = 18765;

interface Cmd {
  op: string;
  token?: string;
  text?: string;
  keys?: number[];
  pts?: number[];
  x?: number;
  y?: number;
  speed?: number;
  pressure?: number;
}

export default class PenRunner implements TestRunner {
  onPrepare(): void {
  }

  async onRun(): Promise<void> {
    const delegator = abilityDelegatorRegistry.getAbilityDelegator();
    const params = abilityDelegatorRegistry.getArguments().parameters;
    const token = String(params['-s token'] ?? params['token'] ?? '');
    if (token.length < 16) {
      delegator.finishTest('pen server needs -s token <at least 16 characters>', 1);
      return;
    }
    const driver = Driver.create();
    const server = socket.constructTCPSocketServerInstance();
    let busy: Promise<void> = Promise.resolve();
    const dec = new util.TextDecoder('utf-8');
    const enc = new util.TextEncoder();

    const run = async (c: Cmd): Promise<string> => {
      if (c.token !== token) return 'err bad token';
      const speed = c.speed ?? 4000;
      if (c.op === 'ping') return 'ok pen';
      if (c.op === 'clip') {
        await pasteboard.getSystemPasteboard().setData(pasteboard.createData(pasteboard.MIMETYPE_TEXT_PLAIN, c.text ?? ''));
        return 'ok';
      }
      if (c.op === 'keys') {
        const k = c.keys ?? [];
        if (k.length === 1) await driver.triggerKey(k[0]);
        else if (k.length === 2) await driver.triggerCombineKeys(k[0], k[1]);
        else if (k.length === 3) await driver.triggerCombineKeys(k[0], k[1], k[2]);
        else return 'err keys takes 1 to 3 key codes';
        return 'ok';
      }
      if (c.op === 'quit') { delegator.finishTest('pen server stopped', 0); return 'ok'; }
      if (c.op === 'click') { await driver.click(c.x ?? 0, c.y ?? 0); return 'ok'; }
      if (c.op === 'penClick') { await driver.penClick({ x: c.x ?? 0, y: c.y ?? 0 }); return 'ok'; }
      if (c.op === 'pen' || c.op === 'touch') {
        const p = c.pts ?? [];
        const n = Math.floor(p.length / 2);
        if (n < 2) return 'err need 2 points';
        const m = PointerMatrix.create(1, n);
        for (let i = 0; i < n; i++) m.setPoint(0, i, { x: Math.round(p[2 * i]), y: Math.round(p[2 * i + 1]) });
        if (c.op === 'pen') await driver.injectPenPointerAction(m, speed, c.pressure ?? 0.6);
        else await driver.injectMultiPointerAction(m, speed);
        return 'ok';
      }
      return 'err unknown op ' + c.op;
    };

    server.on('connect', (client: socket.TCPSocketConnection) => {
      let buf = '';
      client.on('message', (msg: socket.SocketMessageInfo) => {
        buf += dec.decodeToString(new Uint8Array(msg.message), { stream: true });
        let i = buf.indexOf('\n');
        while (i >= 0) {
          const line = buf.substring(0, i).trim();
          buf = buf.substring(i + 1);
          i = buf.indexOf('\n');
          if (line.length === 0) continue;
          busy = busy.then(async () => {
            let reply = '';
            try { reply = await run(JSON.parse(line) as Cmd); } catch (e) {
              const be = e as BusinessError;
              reply = 'err ' + be.code + ' ' + be.message;
            }
            try { await client.send({ data: enc.encodeInto(reply + '\n').buffer as ArrayBuffer }); } catch (e) { }
          });
        }
      });
    });
    await server.listen({ address: '127.0.0.1', port: PORT, family: 1 });
    delegator.printSync('pen server listening on 127.0.0.1:' + PORT);
    // Never finishes on its own: it waits for {"op":"quit"} or for aa test to be stopped.
  }
}
