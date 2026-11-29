# PERF-053.03 — Python SQL/client baseline (29.11.2026)

- Hardened patch: `1d841017`; existing Python reference code unchanged. Clean external reference checkout and generator-owned local demo SQL, no office connection.
- Real reference ORM preload/money projection, SQL projections 300/2500/10000/25000, optional document switch. Raw monotonic ns, CPU and SQL cursor count; counts omit driver/pool internals. Query guard rejects SELECT INTO and non-read statements. Metadata/sample connection AUTOCOMMIT prevents a persistent revision lock. ORM sessions retain reference isolation.
- Seven offline tests previously reported PASS on Python 3.13.5, exact source/test blobs `0a3ac7a5` / `50c9ff22`, matrix `301ab22c`. No new run in this integration pass. Actual SQL/GUI/memory/correctness and comparable UI scenarios still pending; status PARTIAL.
- Command: `python tools/local-qa/python_baseline.py --python-checkout <clean-reference-root> --database GmcSmetaPilot_Demo_Python_abcdef012345 --contract 123 --second-contract 124 --runs 100 --dataset seed-v1 --machine-profile pc-local-1 --out <local-evidence-root>`; substitute actual generated demo DB and IDs. Missing fixtures are SKIP/nonzero. No production DB or release changes.

## Process memory 20261129

29.11.2026 — Windows process-memory sampling added to the read-only Python producer. GetProcessMemoryInfo/PROCESS_MEMORY_COUNTERS_EX reads PrivateUsage and WorkingSetSize after each action, outside measured elapsed/CPU/SQL counts. Windows metadata requires both counters; unsupported platforms explicitly omit them, and a failed probe records failure instead of invented zero. Three offline regression methods authored, not run; actual Windows API, GUI, SQL, independent financial parity and matching UI scenarios remain pending. Python reference repo unchanged. No database or release changes. Reservation released.
