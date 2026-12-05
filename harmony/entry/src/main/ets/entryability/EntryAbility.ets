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
    takeShared(this.context, want);
  }
  onNewWant(want: Want, launchParam: AbilityConstant.LaunchParam): void { takeShared(this.context, want); }

  onWindowStageCreate(windowStage: window.WindowStage): void {
    windowStage.loadContent('pages/Index');
  }
  onForeground(): void { Node.get().start(); }
  onBackground(): void { Node.get().stop(); }
}
