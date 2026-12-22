# Roadmap

This roadmap is intentionally practical: it separates near-term maintenance from larger product and architecture work.

## Short Term - Done

Completed through 2026-09-15.

- [x] **Done - Release automation:** Build and tagged-release workflows run tests, create self-contained Windows artifacts, launch the executable, generate SHA256 checksums, upload artifacts, and re-download release assets for checksum verification. See [build.yml](.github/workflows/build.yml) and [release.yml](.github/workflows/release.yml).
- [x] **Done - Dependency maintenance:** Direct NuGet dependencies are current, Dependabot checks NuGet and GitHub Actions weekly, and CI rejects known direct or transitive NuGet vulnerabilities. See [dependabot.yml](.github/dependabot.yml) and [Test-NuGetSecurity.ps1](build/Test-NuGetSecurity.ps1).
- [x] **Done - Parser and URL edge cases:** Automated fixtures cover single-file, multi-file, missing metadata, damaged piece hashes, truncated strings, and unterminated integers; tracker tests cover announce events, scrape rewriting, query preservation, and malformed hashes. See [RatioForge.Tests](Source/RatioForge.Tests).
- [x] **Done - Reproducible releases:** Versioning, local verification, packaging, tagging, GitHub asset checks, and rollback are documented in [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md).
- [x] **Done - Legacy website decision:** The PHP website is retained as an undeployed historical archive; README, changelog, `version.txt`, and GitHub Releases are canonical. See [ADR 0001](docs/decisions/0001-archive-legacy-website.md).
- [x] **Done early - Cross-platform desktop:** The primary Avalonia application and portable .NET 10 core run on Windows, Linux, and macOS, with CI packaging for `win-x64`, `linux-x64`, `osx-x64`, and `osx-arm64`.
- [x] **Done - Safe diagnostics:** Activity and persistent logs redact tracker credentials; users can open the log, copy a filtered diagnostic report, or clear activity from the desktop interface.
- [x] **Done - Session controls:** Manual updates immediately announce current transfer statistics, while reset clears counters and regenerates identity without reloading the torrent.
- [x] **Done - Input feedback:** Randomization ranges are restricted to whole KiB/s values and invalid minimum/maximum combinations are shown before saving.
- [x] **Done - UI regression tests:** Portable Avalonia headless coverage verifies empty startup counters, session-action defaults, appearance modes, validation feedback, and update dialogs.
- [x] **Done - Session lifecycle parity:** Active sessions keep a stable identity, report live completion/ratio/time, send completion and stop lifecycle events, and support automatic stop thresholds.
- [x] **Done - Legacy completion accounting:** Initial completion controls the tracker `left` value independently from bytes downloaded during the active session.

## Medium Term - 1.2.x - Done

Completed in 1.2.0 on 2026-09-15.

- [x] **Done - Structured announce history:** The session table contains time, event, redacted tracker, protocol, latency, status, interval, and result.
- [x] **Done - Network diagnostics:** Pre-session checks cover DNS, IPv4, IPv6, TCP, TLS, explicit proxy endpoints and routed requests, and UDP tracker handshakes with readable results.
- [x] **Done - `announce-list` management:** Tracker tiers are parsed in order, failed candidates fall back automatically, and the active tracker is displayed.
- [x] **Done - UDP tracker support:** The engine implements BEP 15 connection and announce exchanges over IPv4 and IPv6 with protocol-specific tests.
- [x] **Done - Session profiles:** Named configurations persist client, rates, port, proxy, local address, interval, and randomization settings without proxy passwords.
- [x] **Done - Improved updates:** Update checks select the current OS/architecture archive, display release notes, and verify size and SHA256 before opening the download.

Additional 1.2.x maintenance:

- Add a dedicated .NET CLI project if command-line automation is needed.
- Completed in 1.2.1: announce filters and privacy-filtered CSV/JSON exports.
- Completed in 1.2.1: manual tracker selection and immediate retry.
- Completed in 1.2.1: security policy, structured issue forms, and expanded redaction tests.
- Completed in 1.2.1: data-driven modern client profiles with application-data overrides.
- Completed in 1.2.1: upstream compatibility audit and applicable announce/identity safety fixes.
- Completed in 1.2.2: differential announce tests against deterministic historical HTTP(S) parameter output.
- Completed in 1.2.2: versioned import/export for session and data-driven client profiles.
- Completed in 1.2.2: per-attempt history details and one-click copying of anonymized announce requests.
- Completed in 1.2.2: anonymized real-world-shaped torrents and complex `announce-list` regression fixtures.
- Completed in 1.2.2: stricter Lite size budgets plus release startup, peak-memory, size, and reduction metrics.
- Completed in 1.2.3: Linux tracker-selector reentrancy crash fixed with Avalonia regression coverage ([issue #16](https://github.com/tsautier/RatioForge/issues/16)).
- Completed in 1.2.4: legacy WinForms project removed; asynchronous UI handlers report failures instead of crashing, and session shutdown is idempotent.
- Completed in 1.2.5: tracker timeouts fail over to the next candidate; session accounting and failover live in `RatioForge.Core` with local-tracker tests; nullable analysis is enforced; CI reports code coverage.
- Completed in 1.2.6: bencoded input is bounded in depth and size, UDP tracker passkeys are redacted, and the `completed` event is retried until accepted.
- Completed in 1.2.7: every built-in client profile is data-driven, and complete desktop sessions are tested against local HTTP and UDP trackers.
- Completed in 1.2.8: profile headers and HTTP versions are sent to trackers, and the settings window is covered by automated tests.
- Completed in 1.2.9: network diagnostics are bounded in time, report every failure, and are covered by automated tests.
- Completed in 1.2.10: verified updates that cannot be opened are reported as downloaded.
- Completed in 1.2.0: structured announce history covers tracker communication and readable diagnostics cover common network and proxy failures.
- Continue improving error handling as new tracker and malformed torrent cases are reported.
- Completed early: sample torrent fixtures now cover parser and tracker behavior; continue extending them when regressions are found.
- Completed in 1.2.2: CI enforces measured startup, peak-memory, and stricter size budgets for compressed self-contained and framework-dependent Lite single-file releases.
- Add a signed release path if code-signing certificates become available.
- Package a signed and notarized macOS `.app` bundle when Apple signing credentials become available.

## Long Term

- Completed early: the tracker engine and torrent parser now live in the reusable `RatioForge.Core` library.
- Completed early: the Avalonia UI refresh preserves the lightweight tracker-session workflow across desktop platforms.
- Completed in 1.2.1: documented data-driven profile system for torrent client emulation data.
- Build a dedicated .NET CLI executable if command-line workflows become part of the product.
- Extend automated compatibility testing beyond the current Windows, Ubuntu, macOS Intel, and macOS Apple Silicon runners.
- Completed in 1.2.1: security and disclosure policy for tracker, proxy, and release-distribution issues.
