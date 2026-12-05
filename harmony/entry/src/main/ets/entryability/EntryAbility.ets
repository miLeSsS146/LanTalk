import { AbilityConstant, ConfigurationConstant, UIAbility, Want, common, wantAgent } from '@kit.AbilityKit';
import { backgroundTaskManager } from '@kit.BackgroundTasksKit';
import { window } from '@kit.ArkUI';
import { hilog } from '@kit.PerformanceAnalysisKit';
import { Node } from '../core/Node';
import { takeShared } from '../core/Share';

// In the background the system freezes an app within seconds, network included. With "stay online" on,
// LanTalk asks for a continuous task of the multi-device-connection kind, so it keeps talking to the PCs
// (a notification says so). Without it, the PCs keep what they send until it says hello again.
export default class EntryAbility extends UIAbility {
  private kept = false;

  onCreate(want: Want, launchParam: AbilityConstant.LaunchParam): void {
    this.context.getApplicationContext().setColorMode(ConfigurationConstant.ColorMode.COLOR_MODE_LIGHT);
    AppStorage.setOrCreate<common.UIAbilityContext>('context', this.context);
    AppStorage.setOrCreate<EntryAbility>('ability', this);
    Node.get().load(this.context.filesDir);
    this.take(want);
  }
  onNewWant(want: Want, launchParam: AbilityConstant.LaunchParam): void { this.take(want); }
  // A join code can also come in when the app is started (aa start ... --ps join LANTALK-JOIN:...); it still needs Allow on the PC.
  private take(want: Want): void {
    takeShared(this.context, want);
    const j = want.parameters?.['join'];
    if (typeof j === 'string' && j.startsWith('LANTALK-JOIN:')) AppStorage.setOrCreate<string>('joinPayload', j as string);
  }

  onWindowStageCreate(windowStage: window.WindowStage): void {
    windowStage.loadContent('pages/Index');
  }
  onForeground(): void {
    Node.get().start();
    Node.get().wake(); // say hello at once: the PCs send what waited, and the latest copy, as soon as they hear it
    this.letGo().then(() => this.keepOnline()); // the system may have ended the last one; ask anew
  }
  onBackground(): void {
    if (!this.kept) Node.get().stop();
  }
  onDestroy(): void {
    this.letGo();
    Node.get().stop();
  }

  // Starts or ends the continuous task to match the setting; called when it changes too.
  async keepOnline(): Promise<void> {
    const n = Node.get();
    if (!n.joined() || !n.cfg.stayOnline) { await this.letGo(); return; }
    if (this.kept) return;
    try {
      const info: wantAgent.WantAgentInfo = {
        wants: [{ bundleName: this.context.abilityInfo.bundleName, abilityName: 'EntryAbility' }],
        actionType: wantAgent.OperationType.START_ABILITY,
        requestCode: 0,
        actionFlags: [wantAgent.WantAgentFlags.UPDATE_PRESENT_FLAG]
      };
      const agent = await wantAgent.getWantAgent(info);
      await backgroundTaskManager.startBackgroundRunning(this.context, backgroundTaskManager.BackgroundMode.DATA_TRANSFER, agent);
      this.kept = true;
      hilog.info(0x4c54, 'LanTalk', 'continuous task started');
      n.lastError = n.lastError.startsWith('后台保持在线') ? '' : n.lastError;
    } catch (e) {
      n.lastError = '后台保持在线没打开：' + ((e as Error).message ?? String(e));
      hilog.error(0x4c54, 'LanTalk', 'continuous task failed: %{public}s %{public}s', (e as Error).message, JSON.stringify(e));
    }
    n.changed();
  }
  async letGo(): Promise<void> {
    if (!this.kept) return;
    this.kept = false;
    try { await backgroundTaskManager.stopBackgroundRunning(this.context); } catch (e) { }
  }
}
