import { configDefaults, defineConfig, mergeConfig } from 'vitest/config';

import baseConfig from '../../vitest.config.base.mts';

// The proofs that need real containers run only with `--mode containers`
// (`test:containers`), so that a loaded or Docker-less host does not fail the unit run.
export default defineConfig(({ mode }) =>
  mergeConfig(baseConfig, {
    test: {
      name: '@evidgate/agent',
      exclude:
        mode === 'containers'
          ? configDefaults.exclude
          : [...configDefaults.exclude, 'src/**/*Proof.test.ts'],
    },
  }),
);
