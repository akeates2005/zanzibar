import { screen } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import type { components } from '../../api/schema';
import { renderWithProviders } from '../../test/render';

import { SystemPage } from './SystemPage';

type Status = components['schemas']['OutboxDto'];

let status: Status | undefined;

vi.mock('../../api/queries', () => ({
  useMe: () => ({ isPending: false, isError: false, data: { platformPermissions: { admin: true } } }),
  useSystemStatus: () => ({ isPending: status === undefined, isError: false, data: status }),
}));
vi.mock('../../api/commands', () => ({
  reconcile: vi.fn(),
  resetSystem: vi.fn(),
  useCommand: () => ({ isPending: false, mutate: vi.fn() }),
}));

const running = (startupMode: Status['startupMode']): Status => ({
  outbox: { pending: 0, failed: 0, oldestPendingAt: null, failures: [] },
  reconciliation: null,
  ready: true,
  startupCount: 1,
  startupMode,
});

describe('SystemPage', () => {
  beforeEach(() => {
    status = undefined;
  });

  it('offers the reset in demo mode', () => {
    status = running('Demo');
    renderWithProviders(<SystemPage />);
    expect(screen.getByRole('button', { name: 'Reset data' })).toBeInTheDocument();
  });

  it('offers no reset on a system that keeps its data', () => {
    status = running('Preserve');
    renderWithProviders(<SystemPage />);
    expect(screen.getByTestId('outbox')).toBeInTheDocument();
    expect(screen.queryByText('Reset data')).not.toBeInTheDocument();
  });

  it('offers no reset before the mode is known', () => {
    renderWithProviders(<SystemPage />);
    expect(screen.queryByText('Reset data')).not.toBeInTheDocument();
  });

  it.each(['Demo', 'Preserve'] as const)('says in %s mode that repair does not restore grants or memberships', (mode) => {
    status = running(mode);
    renderWithProviders(<SystemPage />);
    expect(screen.getByTestId('reconciliation')).toHaveTextContent('Repair does not restore grants or group memberships.');
  });
});
