---
title: Resolve a pending media charge
description: "Settle the receipt of a media job after a timeout, without sending the request again."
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

The ceilings of a day start again at midnight UTC. To count a job on the right day, new ones wait during the last two minutes before it.
Keep the clocks of the database and the gateway synchronized.
