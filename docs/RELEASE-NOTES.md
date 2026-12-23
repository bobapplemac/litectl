## r6 · Sync history, portable backups and easier browsing

- See the latest full sync, expected schedule and models needing attention on the Models tab. Review changes and failures from the last 30 runs in Sync history.
- Back up a profile to a single JSON file with `litectl backup FILE.json`. Preview a restore with `litectl restore FILE.json --dry-run` before running `litectl restore FILE.json`. Protect the plaintext backup like your management key. Restore leaves scheduling off.
- Return to Models and Catalog with your filters and sort order saved. See when catalog data is stale and press F5 to copy a model path in terminals supporting OSC 52.
- Review available release notes in Settings before updating.

Existing cron jobs continue to run. Resave the schedule once to distinguish scheduled runs from manual syncs in history.
