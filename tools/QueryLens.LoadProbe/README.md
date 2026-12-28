# QL-3: collector load probe

Run only against the disposable local SQL Server lab. This tool creates read-only query load,
not application data. It changes plan-cache contents and can consume substantial CPU; never point it
at a production instance. Host and database are fixed to `localhost` / `PerformanceLab`, and the
`dbo.LabMetadata` seed marker is required. It does not clear caches or enable tracing on the server.

With the .NET 10 SDK, from the repository root:

```bash
# Supply the local sa password through the environment, not a command-line argument.
export QUERYLENS_TEST_PASSWORD
export QUERYLENS_TEST_PORT=14333
dotnet run --project tools/QueryLens.LoadProbe -c Release -- \
  --disposable-lab benchmarks/results/my-run.json
```

Four concurrent connections repeatedly aggregate bounded ranges from `dbo.OrderLines` with MAXDOP 1.
There are 128 fixed SQL variants total. After ten seconds of load warmup, the tool measures:

- **live**: the actual diagnostics service's permission check, active sessions, grants, waits and transactions;
- **counters-baseline**: first full cache-counter reading plus server time and waits;
- **counters-incremental**: subsequent counter readings since the previous server timestamp;
- **plan-cache**: the actual ranked workload collector.

Live and plan-cache calls bypass the application cache so their SQL cost is measured. Masking is on.
The three repeated collectors rotate order over eight rounds. There is a three-minute timeout;
Ctrl+C cancels the load. Connections are disposed and worker tasks drained before exit.
Existing report files are not overwritten.

## Measurement meaning

`DurationMs` is client wall time including SQL execution, network, mapping and masking, but excluding
the observer queries. `CpuMs`, `LogicalReads` and `PhysicalReads` are before/after deltas from
`sys.dm_exec_sessions` for the dedicated collector SPID, read on another connection. Thus the query
storm and observer's CPU/reads do not get attributed to the collector. CPU has millisecond resolution;
zero logical reads on memory-backed DMVs does **not** mean zero cost.

The observer still adds load to the server. Warmup warms the storm, not every collector/JIT path.
The first full counter reading is reported separately. This measures collector invocations, not each
individual statement within the live group, and not client-process CPU or SQLite recording overhead.
Forced sampling runs faster than normal UI polling. This is a small local benchmark, not a production
capacity estimate or proof of saturation. No SQL text, credentials or connection strings are saved.

## Recorded baseline

These figures summarise 25 measurements from SQL Server
16.0.4335.5 in the local Docker/Colima lab, .NET 10.0.9. The storm completed 862 queries in 20.2 seconds
(42.6/s), with no worker or collector failures.

| Collector | Samples | Mean wall ms | Mean SQL CPU ms | Mean logical reads |
|---|---:|---:|---:|---:|
| Live | 8 | 163.6 | 27.8 | 0 |
| Counter baseline | 1 | 2368.0 | 726.0 | 1276 |
| Incremental counters | 8 | 233.0 | 44.4 | 775.3 |
| Plan cache | 8 | 183.6 | 44.6 | 1099 |

Physical reads were zero in this run. A report also holds per-sample results, row counts and p95 wall
durations; reports stay on your computer and are ignored by Git. Eight observations are too few for robust tail-latency claims. Results are environment-specific.

## QL-4: shared live sample

The recorder now calls `GetLiveAsync(false, ..., maximumAge: 10 seconds)`. It shares the screen's
connection-scoped cache and serialization gate instead of forcing another collection. Whichever
consumer arrives first produces the sample; the other reuses it while sufficiently fresh. If no screen
is collecting, the recorder still fetches a fresh sample. The stricter of the screen interval and
recorder age bound applies; manual forced refresh still bypasses the cache.

`ServiceTests.Screen_and_recorder_share_one_live_read_in_either_order` tests both arrival orders,
actual history persistence, one set of live SQL calls, serialization, and expiration at ten seconds
with a sixty-second screen interval. Counter reads remain independent; this change does not eliminate
all recorder SQL or combine counter and live wait-stat reads. No before/after throughput improvement
is claimed from this benchmark.
