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
For the explicitly approved actual office target, after S-01 has been installed
and verified, `--office-client-access-status <approved-office.json>` checks the
exact server, database GUID, deployment, epoch, contract generation and mapped
Windows principal/SID. `--prepare-office-client-access <approved-office.json>`
requires the separately approved operation and verified backup; it creates or
repairs only the existing S-01 access module and the exact approved membership.
It refuses conflicting objects, extra members, explicit DENY, unknown COMMIT and
unverified runtime installations. `--export-office-launch-config <approved-office.json> <absolute local runtime-launch.json>`
then exports a password-free verified binding once, without overwriting.
The ordinary application can request missing approved role grants at startup;
it never promotes the employee to administrator or installs the protocol.

A remote rollout and any database changes are a separate authorization and
acceptance step. Contract version 2 does not by itself prove durable GUID write
readiness.

Acceptance on an authorized disposable test copy: export once, verify a second
export refuses and leaves the original bytes intact, then open the ordinary
shortcut with the exported config and verify the actual process, SQL session,
visible document, and read/write/Undo behavior. Missing or corrupt binding is
not a successful S-01 launch.

## Startup permissions for S-01

Before rollout, have the database administrator prepare the installed S-01
database once and enrol the approved Windows group. Each client still needs
a working Windows login, a database user or mapped group, CONNECT, verified
TLS and the normal launch configuration. No administrator secret goes to a PC.

On an approved isolated local pilot, close clients and use the exact installed
deployment and epoch (lowercase GUIDs in N format) from the approved binding.

```powershell
& '<built RuntimeSetup exe>' --prepare-client-access '<approved target json>' '<deployment>' '<epoch>'
```

The command uses the existing local target, backup, verification and installation
checks. It creates an **empty** database role and a procedure bound to that
installation. Existing objects of the same names cause refusal. After
`CLIENT_ACCESS_READY_EMPTY_ROLE`, enrol the existing database principal for
the approved group in that same database, for example

```sql
ALTER ROLE [gmc_s01_client] ADD MEMBER [DOMAIN\ApprovedS01Editors];
```

Use the real mapped database principal. Only enrol users authorised to edit
all protected application data. Removing membership revokes the role path.
An ordinary REVOKE of a required role permission is repaired at next launch.
Explicit DENY is preserved. After a restore to a different generation, review
the binding and module before re-enabling access. The pilot installer retains
its production guard. Office deployment requires the approved server rollout
of the same module and group assignment before the client update.

Test both runtime generations on isolated LocalDB with a new disposable
`GmcSqlConcur_<8 lowercase hex digits>` instance. Set `GMC_ACCESS_TEST_LOCALDB`
to its instance name and run
`dotnet test tests/GmcSmeta.Core.Tests --filter FullyQualifiedName~RuntimeClientAccessTests`.
The tests create and drop their own randomly named synthetic databases.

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

## One-time approved office protocol installation

Before publishing the first S-01 office update, validate the exact final
candidate's financial evidence from two isolated copies using the actual
historical reader and the final compiled reader. Never reuse a previous
candidate's report as proof of the final code.

```powershell
& '<built RuntimeSetup exe>' --office-protocol-validate-evidence '<approved office cutover json>'
& '<built RuntimeSetup exe>' --office-protocol-status '<approved office cutover json>'
# Only after explicit cutover approval and all legacy sessions closed permanently:
& '<built RuntimeSetup exe>' --office-protocol-apply '<approved office cutover json>'
```

The first command validates local evidence only (no SQL). The status command
reads the exact approved target. Apply requires the verified frozen original
fingerprint, explicit approval, exact Windows administrator and approved SID,
a fresh verified rollback backup, the retained exclusive administrative
session without forced client eviction, and one transaction for installation,
reviewed capabilities and role access. It refuses incompatible data or
ambiguous identities; it never retries an unknown COMMIT. The existing
database name remains unchanged. The same role is used for ordinary employees;
no server-administrator grant is made. Eleven reviewed existing optional
capabilities are prepared; shipment add/remove are not activated by this
operation. Copy Undo readiness is separately reported. Application launch,
employee access and updater acceptance remain separate from installation.
