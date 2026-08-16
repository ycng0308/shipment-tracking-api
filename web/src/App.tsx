import { useState } from 'react';
import './App.css';
import { getShipmentStatus, ShipmentNotFoundError, type ShipmentStatusResponse } from './api/shipments';
import { TrackingSearch } from './components/TrackingSearch';
import { ShipmentTimeline } from './components/ShipmentTimeline';

type RequestState =
  | { status: 'idle' }
  | { status: 'loading' }
  | { status: 'success'; data: ShipmentStatusResponse }
  | { status: 'error'; message: string };

function App() {
  const [request, setRequest] = useState<RequestState>({ status: 'idle' });

  async function handleSearch(trackingNumber: string) {
    setRequest({ status: 'loading' });

    try {
      const data = await getShipmentStatus(trackingNumber);
      setRequest({ status: 'success', data });
    } catch (error) {
      const message =
        error instanceof ShipmentNotFoundError
          ? error.message
          : 'Something went wrong while looking up that shipment. Please try again.';
      setRequest({ status: 'error', message });
    }
  }

  return (
    <main className="app">
      <h1>Shipment Tracking</h1>
      <TrackingSearch onSearch={handleSearch} disabled={request.status === 'loading'} />

      {request.status === 'error' && (
        <p role="alert" className="app__error">
          {request.message}
        </p>
      )}

      {request.status === 'success' && <ShipmentTimeline status={request.data} />}
    </main>
  );
}

export default App;
