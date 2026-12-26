// A run with no stored files, for specs of a surface that hosts the files list without testing it.
import type { Provider } from '@angular/core';
import { vi } from 'vitest';

import { ArtifactDataService } from '../../core/data/artifact-data.service';

export function provideNoRunFiles(): Provider {
  return {
    provide: ArtifactDataService,
    useValue: {
      listRunArtifacts: vi.fn(() => Promise.resolve({ items: [], next_cursor: null })),
      getDownloadUrl: vi.fn(),
    },
  };
}
