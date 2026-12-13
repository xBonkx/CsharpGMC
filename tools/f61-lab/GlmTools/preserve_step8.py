"""Preserve verified lab Step8 source, tools and handoff. No SQL, hosts or Git operations."""
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
from datetime import datetime, timezone

root = Path(__file__).resolve().parents[1]
out = root / "Results/GLM/Step8"
new = ["src/GmcSmeta.App/EstimateView.Materials.cs",
       "src/GmcSmeta.Core/Db/SqlServerCostSummary.MaterialsSnapshot.cs",
       "tests/GmcSmeta.Core.Tests/MaterialsSnapshotProjectionTests.cs",
       "tests/GmcSmeta.Core.Tests/MaterialsSnapshotProjectionSourceTests.cs"]
old = json.loads((root / "Results/GLM/Step4/Cumulative/manifest.json").read_text(encoding="utf-8-sig"))
all_files = sorted({s["path"] for s in old["sources"]} | set(new))
for folder, name, overlay, files in [
    (out, "step8", root / "Results/GLM/Step4/Cumulative/files", new),
    (out / "Cumulative", "step1-plus-step3-plus-step4-plus-step8", "none", all_files)]:
    subprocess.run([sys.executable, "-I", str(root / "GlmTools/pack_step.py"), str(folder), name,
        str(root / "Source/Baseline"), str(overlay), str(root / "Source/GLM"), *files,
        "--dll", "App=" + str(root / "Builds/GlmStep8/GMC-Smeta-Next.dll"),
        "--dll", "Core=" + str(root / "Builds/GlmStep8/GmcSmeta.Core.dll")], check=True, cwd=root)

tool_files = ["Run-RetainedF61.ps1", "LAB_CONSTRAINTS.json", "Test-GlmTargeted.ps1",
              "Probe/Program.cs", "Probe/RetainedFixture.cs", "Probe/MaterialsCacheProbe.cs",
              "Probe/StartupProbe.cs", "Probe/Probe.csproj", "Manual/RetainedSeed.sql",
              "GlmTools/analyze_retained_materials.py", "GlmTools/preserve_step8.py"]
manifest = []
for relative in tool_files:
    source = root / relative
    if not source.exists():
        if relative == "Probe/Probe.csproj":
            source = next((root / "Probe").glob("*.csproj"))
            relative = source.relative_to(root).as_posix()
        else:
            raise FileNotFoundError(source)
    target = out / "reproduction-tools" / relative
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, target)
    manifest.append(dict(Path=relative, Sha256=hashlib.sha256(source.read_bytes()).hexdigest().upper()))
(out / "reproduction-tools/manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")

notice = """> **Актуально после Step8:** hosts не менять, базы не удалять; LAB_CONSTRAINTS.json имеет приоритет над прежними cleanup-инструкциями. Живые проверки только Run-RetainedF61.ps1, fixture сохранён намеренно. Source/GLM = Step4+Step8. 269 адресных тестов и live parity PASS. ABBA–ABBA по4 процесса: этап Материалов 1168,8→943,4 мс (−19,3%), полный путь 4357,0→4067,0 (−6,7%); максимум UI-gap кандидата903,7 мс, BUG-F61 PARTIAL. Данные и замеры: [Step8/RESULT](Results/GLM/Step8/RESULT.md), команды: [Step8/INSTRUCTION](Results/GLM/Step8/INSTRUCTION.md). Старые разделы ниже — история; не запускать Test-GlmClean/старые автоочистители. Git/релиза не было.

"""
for name in ["HANDOFF_FOR_CODEX.md", "README.md", "GLM_RESULT.md", "GLM_PLAN.md"]:
    path = root / name
    text = path.read_text(encoding="utf-8-sig")
    first, rest = text.split("\n", 1)
    if notice not in text:
        path.write_text(first + "\n\n" + notice + rest.lstrip("\n"), encoding="utf-8")

short = "\n> Лабораторный Step8: Source/GLM = Step4+Step8, 269 targeted PASS, live DTO parity PASS; Materials median −19,3% на4 процессах/вариант. BUG-F61 PARTIAL, UI-gap до904 мс; полный релизный прогон отложен. Hosts не менять, базы не удалять. Подробности: {link}. Git не использовался по указанию владельца.\n"
for name, link in [("CURRENT_TASK.md", "[Step8](../../Results/GLM/Step8/RESULT.md)"),
                   ("docs/MASTER_TODO.md", "[Step8](../../../Results/GLM/Step8/RESULT.md)"),
                   ("docs/CHANGELOG.md", "[Step8](../../../Results/GLM/Step8/RESULT.md)")]:
    path = root / "Source/GLM" / name
    text = path.read_text(encoding="utf-8-sig")
    if "Лабораторный Step8:" not in text:
        first, rest = text.split("\n", 1)
        path.write_text(first + "\n" + short.format(link=link) + "\n" + rest, encoding="utf-8")

state_path = root / "HANDOFF_STATE.json"
state = json.loads(state_path.read_text(encoding="utf-8-sig"))
assert state["Status"] == "READY" and not state["ActiveChecks"]
state["UpdatedUtc"] = datetime.now(timezone.utc).isoformat()
state["LabWorkingCopies"][0] = "Source/GLM (Baseline + steps 1 + 3 + 4a + 8, built and measured; partial)"
state["LabBenchmarkVariants"] = list(dict.fromkeys(state["LabBenchmarkVariants"] + ["Benchmarks/GlmStep8"]))
state["LabStepStatus"]["Step8_PublishedMaterialsSnapshot"] = "269 targeted PASS; live DTO parity PASS; 4 processes/variant Materials median -19.3%, full path -6.7%; partial improvement saved, no cleanup/hosts operations"
state["RetainedFixture"] = dict(Database="GmcSmetaPilot_E2E_2b7822cc95f6", Metadata="Manual/retained-fixture.json",
    Retained=True, Cleaned=False, Runner="Run-RetainedF61.ps1", Results="Results/GLM/Step8/RESULT.md")
state["MemoryExperiment"]["CurrentPressureMeasured"] = False
state["MemoryExperiment"]["Step8Caveat"] = "Night block: earlier user-reported pressure may persist; no current server telemetry; do not infer RAM cause from latency"
state["HostsTouchedInLatestBlock"] = False
state["DatabaseDeletionInLatestBlock"] = False
state["LastFixtureCleanedIsHistorical"] = True
state_path.write_text(json.dumps(state, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
print("Preserved Step8 and cumulative checkpoint; handoff READY; retained database must remain.")
