# Existing database S-01 installation plan

> Execute inline in the current session using executing-plans. Owner explicitly requested implementation and installation; no additional plan approval is needed.

**Goal:** Install the reviewed S-01 protocol in the single existing home database and open the ordinary Windows application with a real restricted Windows identity.

**Architecture:** Keep fixture installers and strict runtime admission intact. Add a separate administrative installer that pins endpoint, server, catalog and database GUID, reuses protocol DDL/guards and structural validation, takes the existing exclusive protocol barrier, and rejects partial installs. Correct an invalid permission token with effective USER impersonation coverage. Never run business write acceptance.

**Tech stack:** .NET 10, Microsoft.Data.SqlClient 6.1.7, SQL Server 17, ordinary WPF Release.

**Spec:** Owner request in this session; runtime contract in `docs/S1_RUNTIME_STARTUP_20261218.md`.

## Global constraints

- Original selection: localhost on WIN-PJILKU9M5U1, GmcSmetaPilot_F61_Home_20261211. Owner then explicitly requested finding and using an existing schema32 test database if simpler; selected GmcSmetaPilot_Test_Agreement_Demo_991f4dfd4362, GUID 3d90ffc7-06c3-4bde-8788-bc590838e4be. No second database is created and F61_Home stays unchanged.
- TLS certificate validation stays enabled; no Demo/Pilot/strict/diagnostic app build.
- No estimate data or secrets in output; no business writes or functional acceptance.
- Installation authorized by owner follow-up; no schema28 migration. Seven finite lossless storage changes align the existing schema32 with strict reviewed admission, preserving defaults and original values.

## Review focus

- Wrong server/catalog/GUID and altered transport must fail before DDL.
- Existing or partial protocol and unknown COMMIT must never be repaired or retried automatically.
- A privileged or impersonated identity cannot stand in for the actual runtime identity.
- Protocol installation must retain exact journal generation, guard set and adapter manifest.
- Certificate provisioning may affect the default SQL service, never other database contents; retain prior binding.

## Tasks

- [x] Diagnose TLS locally, provision a verifiable localhost certificate; read exact database metadata.
- [x] RED then GREEN for missing install/storage routes and invalid permission. Separate admin CLI inspect/install/status; strict prospective/actual schema validation; 127/127 targeted regressions.
- [x] Build ordinary Windows app; COPY_ONLY/CHECKSUM backup and VERIFYONLY; install protocol and dedicated runtime principal; verify original values before COMMIT.
- [x] Check actual restricted Windows identity and ordinary WPF startup; desktop shortcut created. Documentation/evidence recorded; commit/push and final committed-build shortcut verification follow.

## Execution record

- Base: 6449032aefe0f395bef886be7868a187cc8e2042; detached isolated worktree, existing checkout preserved.
- Initial verified-TLS SQL connection failed with untrusted certificate chain; no SQL queries executed and no DB changed.
- Existing default instance has no explicit certificate binding; a different GMCF61 instance has its own existing certificate and is out of scope.
- Ruling: execute without a second plan confirmation because the owner explicitly requested making installation and launch work. Keep all original single-database and acceptance restrictions.
- Owner steering: select existing schema32 instead of migrating schema28; add desktop launcher labelled S01. Test-database name contains Demo, but no Demo mode is selected.
- Two confirmed pre-COMMIT rollbacks were inspected, retained and corrected (DEFAULT dependencies, Windows SID resolution). No automatic retry or unknown COMMIT. Third attempt committed, 49 original tables / 2909 rows preserved.
- New restricted Windows account passed effective DB/server/principal checks. Ordinary app rendered the ready shell over verified TLS, operation journal remains empty. Full acceptance remains separate; detailed evidence is in S1_HOME_RUNTIME_SETUP_20261219.md.
- Owner added a manual desktop updater request, then required deleting old closed builds and source snapshots to save SSD space. Added shared pointer/manifest/cleanup rules, read-locked launch pins and a Git archive build of fresh main; no SQL or forced close. Eight filesystem checks and sixteen caption/startup source checks passed. Runtime title is corrected; old KS operation restrictions are not claimed fixed.
