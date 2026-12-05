import { AbilityConstant, ConfigurationConstant, UIAbility, Want, common } from '@kit.AbilityKit';
import { window } from '@kit.ArkUI';
import { Node } from '../core/Node';
import { takeShared } from '../core/Share';

// The node only runs while LanTalk is in front: in the background the system stops it anyway,
// and the PCs keep what they send until it says hello again.
export default class EntryAbility extends UIAbility {
  onCreate(want: Want, launchParam: AbilityConstant.LaunchParam): void {
    this.context.getApplicationContext().setColorMode(ConfigurationConstant.ColorMode.COLOR_MODE_LIGHT);
    AppStorage.setOrCreate<common.UIAbilityContext>('context', this.context);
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
  onForeground(): void { Node.get().start(); }
  onBackground(): void { Node.get().stop(); }
}
