---
title: Resolve a pending media charge
description: "Settle media and assistant receipts after a timeout without resubmitting the request."
---

Cancellation discards the candidate immediately. The provider might still be finishing a request.
Wait for its receipt. When the receipt is lost, Ayrport blocks further paid media requests from the same
person until an operator resolves the charge. Never replay the request. No image or prompt is needed.

1. Use the reference on the job or the pending-charge message. In the affected installation, find
   outstanding receipts whose two-minute dispatch lease has expired.

   ```sql
   SELECT "Id", "CreatedAt", "CostMicros"
   FROM "MediaCharges"
   WHERE "Unconfirmed" AND "Until" < clock_timestamp()
   ORDER BY "CreatedAt";
   ```

2. Match that exact UUID to a **final** gateway receipt. Check the installation, time and reserved
   maximum. Enter the actual cost in whole millionths of a US dollar. Enter zero only for a confirmed
   uncharged request. An absent receipt, a timeout and a cancellation do not establish zero cost.
   Leave ambiguous charges pending. If a gateway exceeded its cap, disable it and investigate.

3. From the repository root, connect to the installation database using an authorized operator role
   and a configured PostgreSQL service. Substitute the verified values.

   ```sh
   psql -X 'service=ayrport' -v ON_ERROR_STOP=1 \
     -v job_id="$JOB_ID" -v cost_micros="$CONFIRMED_COST_MICROS" \
     -f backend/scripts/reconcile-media-charge.sql
   ```

4. Repeat the read-only query to verify the ID has cleared. The script takes the spending lock and
   row lock, checks the lease and amount, then settles just the ledger. Repeating the same settlement
   while the row exists is harmless. A different amount or missing ID fails. The job stays canceled or
   uncertain. Only a newly approved request can start another job.

The regular cleanup removes job metadata after 30 days, including for unresolved charges. The sole
retention exception is the outstanding ledger entry. It keeps the ID, date, amount, lease, status and
hashes needed to prevent duplicate spending and identify the requester's hold. Cleanup clears the
workspace hash after 30 days. Account deletion clears the person hash. No prompt, image, title or raw
identity is kept in the ledger. A settled entry older than 30 days leaves at the next cleanup sweep.

## Assistant receipts

The assistant reserves the per-run maximum before calling the [broker](../tools/agent/README.md).
The operator's price cap is independent of token usage. The API retains the maximum until the
proxy confirms an actual amount. Loss of a response consumes the token reservation too.
Both budgets count costs in millionths of a US dollar and roll over at midnight UTC.
To avoid charging the wrong day, new assistant dispatches pause in the final minute of the day.
Media requests pause for two minutes. Keep database and proxy clocks synchronized.

Find the same opaque idempotency key on the proxy and on the local ledger.

```sql
SELECT left("Receipt",32)::uuid AS run_id, "Started", "CostMicros"
FROM "ProviderReservations"
WHERE "Unconfirmed" AND "Started" < clock_timestamp() - interval '1 minute'
ORDER BY "Started";
```

Use only a matching final proxy receipt with a confirmed amount, including for zero.
Leave any ambiguous entry reserved. Suspend the provider if the receipt exceeds its cap.
This script has no access to source text or provider credentials. It cannot replay the call.

```sh
psql -X 'service=ayrport' -v run_id="$RUN_ID" -v cost_micros="$CONFIRMED_COST_MICROS" \
  -f backend/scripts/reconcile-assistant-charge.sql
```

Repeat the read-only query to confirm settlement. Repeating the same settlement is safe.
A different amount, ambiguous ID or unexpired grant fails. Token usage remains unchanged.
