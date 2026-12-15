# VEXRIN Torrent Performance — Turbo Workstream

## Scope

This work improves BitTorrent performance for content the user is authorized to download. It does not promise that a client can exceed limits imposed by the swarm, network, remote peers, storage or ISP.

Keep MonoTorrent as the production default until an alternative passes the same correctness and performance suite. Do not switch engines based on marketing claims.

## Current implementation (audited)

- One shared MonoTorrent `ClientEngine` serves all torrent downloads.
- Engine settings apply a single global connection ceiling and global download/upload rate limits.
- DHT, PEX, local peer discovery, IPv4/IPv6 listeners, encryption preference, fast-resume and magnet metadata caching are present.
- Per-torrent live data refreshes about once per second.
- Existing integration tests use a local seeder for preview, selected-file downloads, pause/resume, magnet metadata and seeding.
- Existing tests are correctness tests with small local payloads, not sustained throughput benchmarks.

## Performance modes to implement

### Smart Adaptive (default)
- Preserve the configured connection ceiling as a hard upper bound.
- Phase 1 (implemented): apply a conservative processor-count ceiling (128–512) and never raise the configured maximum.
- Phase 2 (not yet implemented): add sampled CPU, memory, disk-latency and active-torrent feedback before changing limits dynamically.
- Do not raise connection counts merely because a torrent is slow; a weak swarm is not a local tuning problem.
- Keep user bandwidth limits authoritative.
- Record the reason for every profile adjustment.

### Turbo (advanced)
- Use the configured maximum connection ceiling without adaptive reduction.
- Expose advanced controls only as explicit user settings; never silently remove bandwidth limits.
- Keep conservative defaults and warn that more connections can increase CPU, memory, disk and router load without increasing throughput.
- Respect private-torrent protocol restrictions and existing resume/file-selection behavior.

## Required telemetry (next phase)

The current profile is a static CPU-aware safety ceiling, not yet a closed-loop controller. Before calling it fully adaptive, collect sampled metrics: aggregate and per-torrent rates, connected peers/seeds, active torrents, connection attempts/failures, CPU, process working set, disk write latency/queue pressure where available, and piece/hash-check activity. Do not upload telemetry.

## Benchmark protocol
1. Use the same authorized test payload and controlled swarm on each engine.
2. Keep machine, storage, network, connection ceiling, rate limits and duration identical.
3. Warm up, then record at least three runs per configuration.
4. Report median sustained MiB/s, time-to-first-byte, CPU, peak working set, disk write latency, peer count and completion/hash-check result.
5. Test one torrent and multiple concurrent torrents separately.
6. Include pause/resume, restart/fast-resume, selected-file download and seeding regression tests.
7. Publish no speedup claim unless results are repeatable and correctness tests pass.

The existing local seeder tests are a correctness baseline only. The benchmark script records machine/runtime metadata and runs those tests; it does not fabricate throughput measurements.

## Alternative engine evaluation

| Candidate | Strengths | Costs / risks | Decision |
|---|---|---|---|
| MonoTorrent 3.x | Native .NET integration, existing persistence and test coverage, no native packaging burden | Validate cache/disk behavior and expose richer telemetry | Keep as baseline and default |
| libtorrent-rasterbar 2.x | Mature C++ engine, async disk I/O and broad protocol support | Native Windows binaries, ABI/runtime packaging, interop lifetime/threading, duplicated state and resume compatibility | Isolated prototype only after baseline metrics |

A prototype must sit behind a narrow engine adapter, preserve persisted torrent state, and pass the same tests. No automatic migration of active torrents or resume data.

## Release gates
- Keep development on `feature/torrent-performance-turbo`; do not change `main`.
- Preserve existing downloads, metadata, resume data, selected files, HTTP downloads, browser integration and YouTube workflows.
- Do not increase default connection limits until benchmark evidence supports it.
- No release until Windows build, tests, installer and multi-torrent regression checks pass.
- Keep MonoTorrent available as a fallback.