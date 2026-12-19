# First and repeated opening of document tabs (S-01), 19.12.2026

Used for [docs/S1_TAB_OPEN_LATENCY_20261219.md](../../docs/S1_TAB_OPEN_LATENCY_20261219.md). Read-only for the
database: the scripts only select tree items and tab buttons and only read `sys.dm_exec_requests`.

1. Start one app instance (the S01 shortcut, or a test launcher with `-RecordStartupEvidence` for the app's own
   phase traces) and note its process id.
2. In the background: `powershell -NoProfile -ExecutionPolicy Bypass -File Measure-SqlRequests.ps1 -OutFile requests.tsv -Seconds 110`
   (needs a login with `VIEW SERVER STATE`; `-Login` defaults to `%COMPUTERNAME%\GmcSmetaS01`, `-Server` to `localhost`).
3. In the foreground: `powershell -NoProfile -ExecutionPolicy Bypass -File Measure-TabLatency.ps1 -AppPid <pid> -OutDir <dir> -Rounds 3 -Scenario contract`
   (or `-Scenario kp`). Each click is preceded by 3 s of quiet time; results go to `tabs-<scenario>.jsonl`.
4. Cut by one clock: `qpc` in `tabs-*.jsonl` and in `requests.tsv`, and `MonotonicTicks` in the app's
   `performance-*.csv`, are the same `Stopwatch.GetTimestamp()` ticks (10 MHz on the home stand), so
   windows after a click are `click + ms * 10000`.
5. CPU profile (optional): dotnet-trace cannot attach to the app from another Windows account. Start it from a
   wrapper that already runs as the runtime login, the same way the S01 shortcut launcher does:
   `dotnet-trace collect --process-id <pid> --duration 00:05:00 --format speedscope --output trace`.
   Read the trace with `tools/f61-lab/GlmTools/TraceSlices` (`timeline`, `slice`, `callers`); the speedscope
   export is not enough, it attributes idle time to the last stack.

Caveats:

- Under the profiler the runtime is suspended about 540 times per second to walk stacks. Take «before/after»
  numbers only from runs without a trace.
- A request that appears in consecutive polls with the same key is one execution; when sessions interleave,
  the count of statements is unreliable (group by session first).
- `Measure-TabLatency.ps1` carries tree names of the demo test database; adjust them for another data set.
