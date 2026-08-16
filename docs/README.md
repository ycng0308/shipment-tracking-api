# docs

`screenshot.png` belongs here — it is embedded near the top of the root README.

To recreate it: bring the stack up with `docker compose up --build`, run
`./scripts/demo.sh`, then open http://localhost:3000 and search the tracking number
the script prints with the `-LATE` suffix. That shipment shows a full timeline
including an out-of-order scan annotated as not having changed the status, which is
the behaviour worth showing.
