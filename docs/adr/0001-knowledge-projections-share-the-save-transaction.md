# Knowledge projections share the save transaction

The knowledge aggregate store persists validated changes, including typed changes to authored relationships.
A separate projection writer uses the same transaction for the read models that each save updates.
This keeps the revision, graph changes, and required outbox records consistent if a write fails.
