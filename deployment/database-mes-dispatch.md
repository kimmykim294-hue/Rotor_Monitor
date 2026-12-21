# PostgreSQL MES dispatch

Stop all API instances and workers before upgrading. Back up the database and old receipt directories together. Do not mix versions.

Run legacy-mes-receipts.ps1 with -Directory and -Database for each old API directory (default App_Data/mes-trial-receipts or the old MesArchive__TrialReceiptDirectory). Use the matching PostgreSQL host and user through PGHOST, PGPORT and PGUSER. The default is an audit. Reconcile any pending or acknowledged file without corresponding durable attempt evidence against MES before enabling sends. Keep uncertain files. After backup and review, -RemoveSettled removes only old confirmed matches. Use -WhatIf to preview.

Apply 20261219210000_DatabaseMesDispatch via the normal EF migration process before restarting the API. Existing attempts start at position one. Each new attempt starts at zero. The database conditionally advances a reserved attempt before each HTTP call. The existing WO lease, quota checks and yield verification still apply. An interrupted or uncertain request must be reconciled before retry. The old cleanup trigger is disabled and its inventory is retained for audit. No new local receipt files are created. The dashboard disk metric is for the API content drive.

Check /health/ready and System Jobs. If rollback is required, stop senders, reconcile every unresolved attempt since cutover and preserve the dispatch history before reverting. A downgrade cannot recreate files for new sends. Do not restore a stale database and immediately resume delivery.
