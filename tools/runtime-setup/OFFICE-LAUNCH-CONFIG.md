# Ordinary Office shortcut: provision the S-01 launch binding

For an already installed, explicitly approved **local test database** only, the
administrator can export the existing runtime binding for the ordinary launcher.
Use the same approved-target JSON as `GmcSmeta.RuntimeSetup --status` (including
ConnectionString, Server, Database and DatabaseGuid). Run on the approved SQL
machine under the Windows administrator account; the output directory must
already exist, be local, and contain no `runtime-launch.json` or reparse points.

```powershell
$office = Join-Path $env:LOCALAPPDATA 'GMC-Smeta-Office'
# Use the install root of the intended Windows user, not another admin profile.
& '<built RuntimeSetup exe>' --export-launch-config '<approved target json>' (Join-Path $office 'runtime-launch.json')
```

This mode reads the exact installed deployment/epoch/contract and manifest in a
read-only Snapshot transaction, verifies the server/database/GUID using the
existing target guard and verified TLS, and atomically creates the config once.
It never installs/migrates, changes SQL rights, writes business/journal rows,
exports passwords, starts the application, or replaces an existing config.
The ordinary launcher still must pass actual application startup admission.
For a separate Windows user, supply that user's actual installation root as the
explicit output; integrated authentication uses the account running the app.

The local test installer is deliberately restricted to approved local pilot
databases. **Do not distribute its localhost connection string to remote PCs.**
For actual office deployment, the authorized database administrator must supply
a separately approved already-installed runtime binding with the exact server
certificate/endpoint and database in a password-free verified connection string,
exact deployment and epoch from the existing pinned deployment process, and
integer contract generation (`1` or `2`). The format is the existing
`ConnectionString`, `Deployment`, `Epoch` (both GUIDs lowercase N format) and
`ContractVersion` JSON. Provision that file once in each intended ordinary
installation root using local ACLs; never infer or autodetect a production
target, silently downgrade to legacy, or distribute administrator credentials.
A remote rollout and any database changes are a separate authorization and
acceptance step. Contract version 2 does not by itself prove durable GUID write
readiness.

Acceptance on an authorized disposable test copy: export once, verify a second
export refuses and leaves the original bytes intact, then open the ordinary
shortcut with the exported config and verify the actual process, SQL session,
visible document, and read/write/Undo behavior. Missing or corrupt binding is
not a successful S-01 launch.

## Existing installations: one-time launcher transition

The published v1.35.31 managed updater activates the selected archive before
attempting its tiny bootstrap update. Its older runtime probe can also select
x64 FX incorrectly on an x86-only installation. The new package/launcher checks
and read-only packaged startup do not prove this old-to-new network update.
A same-version local package cannot exercise the older binary's upgrade, and
its offline install option is fresh-install-only. Do not silently substitute
an altered old launcher or update an actual office installation during QA.

For the separately authorized rollout, use one pilot PC first. Keep its normal
shortcut and back up the existing tiny launcher and installed-version pointer.
Arrange a controlled full (SC) managed-host transition before relying on
compact updates; a one-time tiny EXE replacement alone retains the old managed
host and does not fix its old update ordering/probe. Verify the new host,
bootstrap PE version/source hash, compatible .NET Desktop 10 x64, the explicit
runtime binding and actual workspace launch; only then verify the next compact
update through the unchanged shortcut. Without compatible x64 Desktop runtime,
retain the full package. Do not claim this pilot or release has been performed
merely because local package checks passed.
