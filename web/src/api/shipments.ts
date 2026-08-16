const API_BASE_URL = import.meta.env.VITE_API_BASE_URL ?? 'http://localhost:8080';

export type ShipmentEventType = 'Picked' | 'InTransit' | 'OutForDelivery' | 'Delivered' | 'Exception';

export interface ShipmentEventResponse {
  eventId: string;
  eventType: ShipmentEventType;
  occurredAt: string;
  receivedAt: string;
  applied: boolean;
  description: string | null;
}

export interface ShipmentStatusResponse {
  trackingNumber: string;
  currentStatus: ShipmentEventType;
  updatedAt: string;
  events: ShipmentEventResponse[];
}

export class ShipmentNotFoundError extends Error {
  constructor(trackingNumber: string) {
    super(`No shipment found for tracking number "${trackingNumber}".`);
    this.name = 'ShipmentNotFoundError';
  }
}

export async function getShipmentStatus(trackingNumber: string): Promise<ShipmentStatusResponse> {
  const response = await fetch(`${API_BASE_URL}/api/shipments/${encodeURIComponent(trackingNumber)}`);

  if (response.status === 404) {
    throw new ShipmentNotFoundError(trackingNumber);
  }

  if (!response.ok) {
    throw new Error(`Request failed with status ${response.status}.`);
  }

  return (await response.json()) as ShipmentStatusResponse;
}
