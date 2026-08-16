#!/usr/bin/env bash
#
# Walks through the four behaviours this project exists to demonstrate.
# Run it against a fresh `docker compose up --build` — it needs no other setup.
#
#   ./scripts/demo.sh
#
set -euo pipefail

API="${API_BASE_URL:-http://localhost:8080}"

for cmd in curl jq; do
  if ! command -v "$cmd" >/dev/null 2>&1; then
    echo "This script needs '$cmd' on your PATH." >&2
    exit 1
  fi
done

bold() { printf '\n\033[1m%s\033[0m\n' "$1"; }
note() { printf '  %s\n' "$1"; }

# $RANDOM is only 15 bits, so these aren't cryptographically random — they just
# need to be unique within a run, which is all an idempotency key demo requires.
new_uuid() {
  printf '%04x%04x-%04x-4%03x-%04x-%04x%04x%04x' \
    "$RANDOM" "$RANDOM" "$RANDOM" "$((RANDOM & 0x0fff))" \
    "$((RANDOM & 0x3fff | 0x8000))" "$RANDOM" "$RANDOM" "$RANDOM"
}

# A UTC timestamp N hours from now, GNU date with a BSD/macOS fallback.
ts() {
  date -u -d "+${1} hour" +%Y-%m-%dT%H:%M:%SZ 2>/dev/null \
    || date -u -v "+${1}H" +%Y-%m-%dT%H:%M:%SZ
}

post_event() {
  local event_id="$1" tracking="$2" type="$3" occurred="$4"
  curl -sS -X POST "$API/api/shipments/events" \
    -H 'Content-Type: application/json' \
    -d "$(jq -nc \
      --arg id "$event_id" --arg tn "$tracking" --arg t "$type" --arg o "$occurred" \
      '{eventId:$id, trackingNumber:$tn, eventType:$t, occurredAt:$o, description:null}')"
}

get_status() {
  curl -sS "$API/api/shipments/$1"
}

wait_for_api() {
  printf 'Waiting for the API at %s ' "$API"
  for _ in $(seq 1 60); do
    if curl -sSf "$API/health" >/dev/null 2>&1; then
      printf ' ready.\n'
      return 0
    fi
    printf '.'
    sleep 2
  done
  printf '\n'
  echo "API never became healthy. Is 'docker compose up' running?" >&2
  exit 1
}

wait_for_api

RUN_ID="$(date +%s)"

# ----------------------------------------------------------------------------
bold "1. A normal scan sequence"
note "Each event out-ranks the last, so each one moves the status forward."

TN="TRK-${RUN_ID}-NORMAL"
i=0
for stage in Picked InTransit OutForDelivery Delivered; do
  result="$(post_event "$(new_uuid)" "$TN" "$stage" "$(ts "$i")")"
  note "$(printf '%-16s -> status now %s (applied=%s)' \
    "$stage" "$(jq -r .currentStatus <<<"$result")" "$(jq -r .applied <<<"$result")")"
  i=$((i + 1))
done

# ----------------------------------------------------------------------------
bold "2. The same event ID, sent three times"
note "The event id is the idempotency key: a client that times out can safely retry."

TN="TRK-${RUN_ID}-DUPES"
DUPE_ID="$(new_uuid)"
NOW="$(ts 0)"

for attempt in 1 2 3; do
  result="$(post_event "$DUPE_ID" "$TN" Picked "$NOW")"
  note "$(printf 'attempt %d -> duplicate=%-5s applied=%s' \
    "$attempt" "$(jq -r .duplicate <<<"$result")" "$(jq -r .applied <<<"$result")")"
done

stored="$(get_status "$TN" | jq '.events | length')"
note "Events actually stored for this shipment: $stored (sent 3 requests)"

# ----------------------------------------------------------------------------
bold "3. A late-arriving, out-of-order event"
note "An 'out for delivery' scan that reaches us AFTER 'delivered' was already recorded."
note "It belongs in the history, but it must not drag the status backwards."

TN="TRK-${RUN_ID}-LATE"
post_event "$(new_uuid)" "$TN" Picked "$(ts 0)" >/dev/null
post_event "$(new_uuid)" "$TN" InTransit "$(ts 1)" >/dev/null
post_event "$(new_uuid)" "$TN" Delivered "$(ts 3)" >/dev/null
note "Status before the late event: $(get_status "$TN" | jq -r .currentStatus)"

# occurredAt sits between InTransit and Delivered, but it reaches the API last.
late="$(post_event "$(new_uuid)" "$TN" OutForDelivery "$(ts 2)")"
note "Late OutForDelivery -> applied=$(jq -r .applied <<<"$late"), status=$(jq -r .currentStatus <<<"$late")"
note "It IS in the history, sorted into the position it actually occurred:"
get_status "$TN" | jq -r '.events[] | "    \(.occurredAt)  \(.eventType) (applied=\(.applied))"'

# ----------------------------------------------------------------------------
bold "4. An exception overrides a delivered shipment"
note "An exception isn't a step in the sequence — it's a real-world problem that"
note "takes precedence wherever the shipment had got to."

TN="TRK-${RUN_ID}-EXCEPTION"
post_event "$(new_uuid)" "$TN" Picked "$(ts 0)" >/dev/null
post_event "$(new_uuid)" "$TN" Delivered "$(ts 1)" >/dev/null
note "Status before the exception: $(get_status "$TN" | jq -r .currentStatus)"

exc="$(post_event "$(new_uuid)" "$TN" Exception "$(ts 2)")"
note "Exception -> applied=$(jq -r .applied <<<"$exc"), status=$(jq -r .currentStatus <<<"$exc")"

# A rank-2 event can't out-rank the rank-4 (Delivered) the shipment already reached,
# even though the visible status is now Exception rather than Delivered.
back="$(post_event "$(new_uuid)" "$TN" InTransit "$(ts 3)")"
note "A later InTransit -> applied=$(jq -r .applied <<<"$back"), status=$(jq -r .currentStatus <<<"$back")"

bold "Done."
note "Tracking numbers from this run are prefixed TRK-${RUN_ID}- — try one in the UI at http://localhost:3000"
