// Arrow, Home and End keys over the step buttons.

import { FocusKeyManager, type FocusableOption } from '@angular/cdk/a11y';
import { type ElementRef, type Signal, effect } from '@angular/core';

/** Must be called in an injection context. Answers the manager of the buttons on screen. */
export function stepKeyManager(
  buttons: Signal<readonly ElementRef<HTMLButtonElement>[]>,
): () => FocusKeyManager<FocusableOption> | undefined {
  let current: FocusKeyManager<FocusableOption> | undefined;
  effect((onCleanup) => {
    const manager = new FocusKeyManager<FocusableOption>(
      buttons().map(({ nativeElement }) => ({ focus: () => nativeElement.focus() })),
    )
      .withHorizontalOrientation('ltr')
      .withVerticalOrientation()
      .withHomeAndEnd()
      .withWrap();
    current = manager;
    onCleanup(() => manager.destroy());
  });
  return () => current;
}
