import { useState, type FormEvent } from 'react';

interface TrackingSearchProps {
  onSearch: (trackingNumber: string) => void;
  disabled: boolean;
}

export function TrackingSearch({ onSearch, disabled }: TrackingSearchProps) {
  const [value, setValue] = useState('');

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const trimmed = value.trim();
    if (trimmed.length > 0) {
      onSearch(trimmed);
    }
  }

  return (
    <form className="tracking-search" onSubmit={handleSubmit}>
      <label htmlFor="tracking-number">Tracking number</label>
      <div className="tracking-search__row">
        <input
          id="tracking-number"
          name="tracking-number"
          type="text"
          value={value}
          onChange={(event) => setValue(event.target.value)}
          placeholder="e.g. TRK-1001"
          autoComplete="off"
        />
        <button type="submit" disabled={disabled || value.trim().length === 0}>
          {disabled ? 'Searching…' : 'Track'}
        </button>
      </div>
    </form>
  );
}
