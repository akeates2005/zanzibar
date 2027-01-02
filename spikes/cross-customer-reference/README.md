# Spike: a reference between teams can cross customers

A `shipping/parcel` of customer `c2` is paid from a `billing/wallet` of customer `c1`. The parcel's `view` includes
`payer->spend`, so `c1`'s administrator, and anyone who may spend from that wallet, can view `c2`'s parcel.

```bash
spikes/cross-customer-reference/run.sh     # exit 0 and REPRODUCED means the problem is still there
```

- `validation.yaml` holds the case and its controls: a parcel with no payer, and one paid by its own customer.
- `run.sh` also writes the reference to a live engine (ports 50071 and 9093), because the point is that SpiceDB accepts it.

The types are cut down from the ones a team would write, and are not part of `authz/`. The decision (same customer at write)
is in `DECISIONS.md`, "Multi-team service design", and the work is `NEXT-STEPS.md` step 5. Once the write gateway exists, its
own tests must show this reference being refused. This spike will still reproduce, because it writes straight to the engine.
