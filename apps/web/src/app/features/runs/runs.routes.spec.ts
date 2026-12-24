// Filing from an automated attempt ships with its phase: until then only the review routes provide
// the action, and reaching the phase without wiring it here fails this.
import { ATTEMPT_ACTION } from '../../shared/ui/run/attempts/attempt-action';
import { isPhaseActive } from '../../shell/nav/product-phase';
import { routes } from './runs.routes';

describe('runs routes', () => {
  it('provide the attempt action exactly when its phase is active', () => {
    const provided = routes.some((route) =>
      (route.providers ?? []).some(
        (provider) => 'provide' in provider && provider.provide === ATTEMPT_ACTION,
      ),
    );

    expect(provided).toBe(isPhaseActive('G2'));
  });
});
