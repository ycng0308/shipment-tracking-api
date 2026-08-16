import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import App from './App';
import { getShipmentStatus, ShipmentNotFoundError, type ShipmentStatusResponse } from './api/shipments';

vi.mock('./api/shipments', async (importOriginal) => {
  const actual = await importOriginal<typeof import('./api/shipments')>();
  return {
    ...actual,
    getShipmentStatus: vi.fn(),
  };
});

const mockedGetShipmentStatus = vi.mocked(getShipmentStatus);

const sampleStatus: ShipmentStatusResponse = {
  trackingNumber: 'TRK-1001',
  currentStatus: 'InTransit',
  updatedAt: '2026-08-16T10:00:00Z',
  events: [
    {
      eventId: '11111111-1111-1111-1111-111111111111',
      eventType: 'Picked',
      occurredAt: '2026-08-15T09:00:00Z',
      receivedAt: '2026-08-15T09:00:01Z',
      applied: true,
      description: null,
    },
    {
      eventId: '22222222-2222-2222-2222-222222222222',
      eventType: 'InTransit',
      occurredAt: '2026-08-16T09:00:00Z',
      receivedAt: '2026-08-16T09:00:01Z',
      applied: true,
      description: null,
    },
  ],
};

beforeEach(() => {
  mockedGetShipmentStatus.mockReset();
});

describe('App', () => {
  it('shows the timeline after a successful search', async () => {
    mockedGetShipmentStatus.mockResolvedValueOnce(sampleStatus);
    const user = userEvent.setup();
    const { container } = render(<App />);

    await user.type(screen.getByLabelText(/tracking number/i), 'TRK-1001');
    await user.click(screen.getByRole('button', { name: /track/i }));

    expect(await screen.findByText('TRK-1001')).toBeInTheDocument();
    expect(container.querySelector('.status-badge')).toHaveTextContent('In transit');
    expect(mockedGetShipmentStatus).toHaveBeenCalledWith('TRK-1001');
  });

  it('shows a not-found message when the shipment does not exist', async () => {
    mockedGetShipmentStatus.mockRejectedValueOnce(new ShipmentNotFoundError('TRK-9999'));
    const user = userEvent.setup();
    render(<App />);

    await user.type(screen.getByLabelText(/tracking number/i), 'TRK-9999');
    await user.click(screen.getByRole('button', { name: /track/i }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/no shipment found/i);
  });

  it('shows a generic error message for unexpected failures', async () => {
    mockedGetShipmentStatus.mockRejectedValueOnce(new Error('network down'));
    const user = userEvent.setup();
    render(<App />);

    await user.type(screen.getByLabelText(/tracking number/i), 'TRK-1001');
    await user.click(screen.getByRole('button', { name: /track/i }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/something went wrong/i);
  });

  it('does not allow submitting an empty tracking number', () => {
    render(<App />);

    expect(screen.getByRole('button', { name: /track/i })).toBeDisabled();
    expect(mockedGetShipmentStatus).not.toHaveBeenCalled();
  });
});
