#!/usr/bin/env python3
"""Offline source/seed shape checks only. Reads a verified Git object; never opens SQL."""
from pathlib import Path
import re
import subprocess
import sys

SHA = "16a7119be1ced523618ad228c868c4d26ad763d7"
REPO = sys.argv[1] if len(sys.argv) > 1 else "."

def git(*args):
    return subprocess.check_output(["git", "-C", REPO, *args], text=True, encoding="utf-8")

def src(path):
    return git("show", f"{SHA}:{path}")

counter = 0

def check(ok, label):
    global counter
    if not ok:
        raise AssertionError(label)
    counter += 1
    print(f"PASS {label}")

check(git("rev-parse", f"{SHA}^{{commit}}").strip() == SHA, "exact git object")
base = src("tests/GmcSmeta.Pilot.E2E/PilotSchema.cs")
overlay = src("tests/GmcSmeta.Pilot.E2E/SqlSchema32ReviewChecks.cs")
seed = Path(__file__).with_name("SeedOrdinaryKpPrice.offline.sql").read_text(encoding="utf-8")
db = "src/GmcSmeta.Core/Db/"
app = "src/GmcSmeta.App/"

def tokens(sql):
    sql = re.sub(r"--[^\r\n]*", "", sql)
    return re.findall(r"N?'(?:''|[^'])*'|\[[^]]+\]|[\w@#.$]+|[^\s]", sql)

def group(ts, i):
    assert ts[i] == "(", ts[i]
    result, current, depth = [], [], 0
    for current_index in range(i + 1, len(ts)):
        word = ts[current_index]
        if word == ")" and depth == 0:
            return result + [current], current_index + 1
        if word == "," and depth == 0:
            result.append(current)
            current = []
            continue
        depth += int(word == "(") - int(word == ")")
        current.append(word)
    raise AssertionError(f"missing close for {i}")

schema = {}
bt = tokens(base)
for i in range(len(bt) - 3):
    if [v.lower() for v in bt[i:i + 2]] != ["create", "table"] or not bt[i + 2].startswith("dbo."):
        continue
    cols, _ = group(bt, i + 3)
    schema[bt[i + 2]] = {c[0].strip("[]"): " ".join(c[1:]).upper() for c in cols
                          if c and c[0].upper() not in {"CONSTRAINT", "PRIMARY", "UNIQUE", "CHECK", "FOREIGN"}}
assert re.search(r"agreement_id bigint NULL, annex_number nvarchar\(200\) NOT NULL DEFAULT N''", overlay)
schema["dbo.contracts"].update(agreement_id="BIGINT NULL", discount_percent="FLOAT NOT NULL DEFAULT ( 0 )",
                               annex_number="NVARCHAR ( 200 ) NOT NULL DEFAULT N''")

st = tokens(seed)
inserts = 0
value_tuples = 0
for i in range(len(st) - 3):
    if st[i].upper() != "INSERT" or st[i + 1] not in schema:
        continue
    table = st[i + 1]
    cols, j = group(st, i + 2)
    names = {c[0].strip("[]") for c in cols}
    check(len(cols) == len(names) and all(len(c) == 1 for c in cols) and names <= schema[table].keys(),
          f"known insert columns #{inserts + 1} {table}")
    required = {key for key, definition in schema[table].items()
                if "NOT NULL" in definition and "IDENTITY" not in definition and "DEFAULT" not in definition}
    check(required <= names, f"required columns #{inserts + 1} {table}")
    while st[j].upper() != "VALUES":
        assert st[j] != ";", f"only explicit VALUES expected for {table}"
        j += 1
    while True:
        values, j = group(st, j + 1)
        check(len(values) == len(cols), f"insert/value arity #{value_tuples + 1} {table}")
        value_tuples += 1
        if st[j] != ",":
            assert st[j] == ";", table
            break
    inserts += 1
check(inserts == 9 and value_tuples == 10, "fixture insert shape coverage")
check(re.search(r"@nonce nvarchar\(40\)=NULL, @databaseName sysname=NULL", seed)
      and "IsLocalDB" in seed and "dbo.__pilot_provenance" in seed and "GmcSmetaPilot[_]S01RateRecipe[_]%" in seed
      and "OBJECT_ID(N'dbo.gmc_write_protocol',N'U') IS NOT NULL" in seed
      and "ROLLBACK TRANSACTION;" in seed and "COMMIT TRANSACTION" not in seed, "seed exact provenance; no persistence")
check(not re.search(r"(?mi)^\s*(CREATE|ALTER|DROP|GRANT|DENY|REVOKE)\b", seed), "seed no provisioning or permission changes")
check("NOT NULL" in schema["dbo.positions"]["price"] and "DEFAULT 0" in schema["dbo.positions"]["price"]
      and '("positions","price",8,false)' in src(db + "SqlWriteSchemaReview.cs"), "runtime price is native non-null FLOAT; no SQL NULL case")
check("IX_pilot_positions_system ON dbo.positions(system_id,[order])" in base
      and "position_id bigint NOT NULL UNIQUE REFERENCES dbo.positions(id)" in base
      and "dbo.agreement_migration_links(document_id bigint NOT NULL PRIMARY KEY" in overlay,
      "evidenced fixture keys: position scope, unique procurement, unique migration absence")

original = src(db + "SqlServerRateTransfer.Owned.cs")
command = src(db + "SqlServerRateTransfer.OwnedCommand.cs")
readback = src(db + "SqlServerRateTransfer.OwnedReadback.cs")
legacy = src(db + "SqlServerRateTransfer.cs")
executor = src(db + "SqlWriteExecutor.cs")
registry = src(db + "SqlWriteProtocolAdmission.cs")
states = src(db + "SqlRuntimeOptionalAdapterStatus.cs")
host = src(app + "EstimateView.ScopedDiscount.cs")
owner = src(app + "EstimateView.ScopedRateTransfer.cs")
check("RateTransfer.OwnedCommand" not in registry and 'new("fixture32_kp_rate_transfer", false)' in states
      and "SqlWriteProtocolAdmission.IsFixture32Kind(SqlServerRateTransfer.OwnedCommand.FixtureKind)" in owner,
      "candidate not registered; explicit metadata-only status, not generated slot")
check("CaptureSchema32ReadCursor(conn, tx, ct, displayed)" in original and "requiredObjectId" in original and
      "sourceObject != expectedObject || targetObject != expectedObject" in original and "WITH (HOLDLOCK)" in original,
      "one capture snapshot with same exact owner and write-side hold locks")
check("a.signed=0" in legacy and "allocated.stage_src=src.id" in legacy and "stageDoc.stage_sum IS NULL" in legacy,
      "legacy act and stage dependencies reused")
check("UPDATE p SET price=@price" in command and "INSERT INTO dbo.change_log" in command
      and "UPDATE pr" not in command and "dbo.meta" not in command,
      "one price DML and audit only in typed implementation")
check(command.index("RequireResult(current, ReadCurrent(conn, tx))") < command.index("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)")
      < command.rindex("RequireResult(current, ReadCurrent(conn, tx))"), "exact terminal proof before and after the provisional journal")
check("ApplyAndRecord(conn, tx, intent)" in executor and "prepared.FixtureNonce is null" in executor
      and "SqlWriteProtocolAdmission.IsFixture32Kind(rateTransfer.Kind)" in executor,
      "typed executor seam requires registration and nonce before transport")
check("SqlWriteUndoStep.FromConfirmed(session, Intent, result)" in command and
      "ReconcileOwnedSchema32(connectionString, nonce, prepared.Intent)" in host and
      "loaded.RateTransferReadbackOperation == pending.Receipt.OperationId" in host and
      "written.After.MatchesNative(row.Price)" in readback and "HasNoCustomerFormula(row)" in readback,
      "same-operation reconciliation, authoritative readback and own inverse")
print(f"{counter}/{counter} offline source/fixture checks; no general SQL parser and no database execution.")
