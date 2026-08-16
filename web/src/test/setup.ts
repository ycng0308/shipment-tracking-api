import { afterEach } from 'vitest';
import { cleanup } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

// Vitest doesn't auto-register React Testing Library's cleanup the way Jest does
// unless `test.globals` is on — do it explicitly instead of turning globals on
// just for this.
afterEach(cleanup);
