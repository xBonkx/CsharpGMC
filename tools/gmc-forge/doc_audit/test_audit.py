"""Disposable Git fixtures for bounded documentation audit (no network or source writes)."""
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import audit as a


class AuditTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(prefix="forge-doc-qa-")
        self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name)
        self.calls=[]
        self.run_git("init","-q")
        for path in a.ACTIVE:
            self.write(path,"# Active scope\n")
        self.write("docs/DEVTOOLS_TODO.md", """# Forge
## Активно
| ID | P | Criterion | Status |
|---|---|---|---|
| DEV-TEST-01 | P0 | A | IN PROGRESS |
| DEV-TEST-01 | P1 | B | NOT STARTED |

[Historical](https://example.invalid/blob/abc/docs/old.md#anchor)

## Historical
| ID | P | Criterion | Status |
|---|---|---|---|
| DEV-TEST-01 | P0 | A | CODE DONE |
""")
        self.write("docs/MASTER_TODO.md", """# Mirror (not authority)
| ID | P | Criterion | Status |
|---|---|---|---|
| DEV-TEST-01 | P0 | A | CODE DONE |
""")
        self.write("docs/ACCEPTANCE_TODO.md", """# Acceptance
[Wrong](docs/Foo.md)
[Correct](Foo.md)
[Valid explicit](Foo.md#exact)
[Unknown heading](Foo.md#heading-slug)
[Space](Some%20Name.md)
[Traversal](../../outside.md)
[Git internals](../.git/config)
[Absolute](C:/outside.md)
[External](https://example.invalid/missing.md)
[Historical vanished task](https://example.invalid/blob/123/docs/OLD-R1.md#missing)
[Encoded escape](%2e%2e/%2e%2e/outside.md)
[Symlink](secret-link.md)
[Fenced example]
\x60\x60\x60md
[Not a link](fenced-missing.md)
\x60\x60\x60
\x60[Not a link](inline-missing.md)\x60
""")
        self.write("docs/Foo.md", '<a id="exact"></a>\n# Real heading\n')
        self.write("docs/Some Name.md","# Space name\n")
        self.write(a.QUEUE, '<a id="s01-queue-r33"></a>\n')
        self.write("docs/S1_START.md", """# Queue
[Valid](S1_REMAINING_STEPS_20261214.md#s01-queue-r33)
[Missing](S1_REMAINING_STEPS_20261214.md#s01-queue-r99)
""")
        self.run_git("add","--",".")
        # A Git symlink object avoids platform-specific symlink privileges. It must not be read.
        oid=self.run_git("hash-object","-w","--stdin",data=b"../../outside-private").decode().strip()
        self.symlink_oid=oid
        self.run_git("update-index","--add","--cacheinfo",f"120000,{oid},docs/secret-link.md")
        self.run_git("commit","-qm","fixture")
        self.sha=self.run_git("rev-parse","HEAD").decode().strip()
        self.git_reader,_,_=a.shared()

    def write(self,path,text):
        p=self.root/path
        p.parent.mkdir(parents=True,exist_ok=True)
        p.write_text(text,encoding="utf-8")

    def run_git(self,*args,data=None):
        proc=subprocess.run(["git","-c","user.name=ForgeQA","-c","user.email=forge@example.invalid",
                             "-c","core.autocrlf=false","-c","commit.gpgsign=false",
                             "-c","core.hooksPath="+str(self.root/"no-hooks"),*args],
                            cwd=self.root,input=data,stdout=subprocess.PIPE,stderr=subprocess.PIPE,check=False)
        self.assertEqual(proc.returncode,0,proc.stderr.decode(errors="replace")[:200])
        return proc.stdout

    def observe(self, repo,*args):
        self.calls.append(args)
        self.assertNotIn("fetch",args)
        self.assertNotIn("ls-remote",args)
        self.assertNotIn("remote",args)
        self.assertNotIn(self.symlink_oid,args)
        self.assertTrue(all(not x.startswith("../") and x!="outside.md" and x!=".git/config"
                            for x in args))
        return self.git_reader(repo,*args)

    def test_exact_master_totals_linked_to_canonical_rows(self):
        text="""## Сводка
**Открыто 4, из них 1 CODE READY и 3 в других статусах.** Current.
| Источник | Всего | UNVERIFIED | PARTIAL | CODE READY | DONE | NOT STARTED | BLOCKED | IN PROGRESS | DUPLICATE | N/A |
|---|---|---|---|---|---|---|---|---|---|---|
| **Всего** | 5 | 0 | 2 | 1 | 0 | 0 | 1 | 0 | 0 | 0 |

| Раздел | P0 открыто | P1 открыто | P2 открыто | Осталось |
|---|---|---|---|---|
| Визуальный паритет | 1 | 0 | 0 | 1 |
| **Всего** | 1 | 2 | 1 | 4 |

## Визуальный паритет
| [QA-01](Foo.md) | P1 | Ready | CODE READY |
## Быстродействие
| [PERF-01](Foo.md) | P0 | Fix | PARTIAL |
## Контекстные меню
| [CTX-01](Foo.md) | P1 | Hold | BLOCKED |
## Функциональные дефекты
| [BUG-01](Foo.md) | P2 | Fix | PARTIAL |
"""
        self.write("docs/MASTER_TODO.md",text)
        self.run_git("add","--","docs/MASTER_TODO.md")
        self.run_git("commit","-qm","summary fixture")
        r=a.audit(self.root, _git=self.observe)
        hits=[i for i in r["issues"] if i["kind"]=="stale_master_total"]
        self.assertEqual(len(hits),3)
        self.assertEqual({i["target"] for i in hits},{"status_total.Всего",
            "priority_section.Визуальный паритет.P0 открыто",
            "priority_section.Визуальный паритет.P1 открыто"})
        self.assertEqual(r["counts"]["master_summary_fields_checked"],21)
        self.assertEqual(r["totalIssues"],6)

    def test_queue_membership_review_uses_committed_canonical_docs(self):
        baseline=a.audit(self.root,_git=self.observe)
        self.assertEqual(baseline["queueCoverage"]["status"],"UNVERIFIED")
        master="""## Визуальный паритет
| [QA-01](Foo.md) | P1 | Ready | CODE READY |
## Быстродействие
| [PERF-01](Foo.md) | P0 | New | PARTIAL |
## Контекстные меню
| [CTX-01](Foo.md) | P1 | Hold | BLOCKED |
## Функциональные дефекты
| [BUG-01](Foo.md) | P2 | Done | DONE |
"""
        groups="""## Очередь совместной приёмки
### 1. Sample (3)
[QA-01](MASTER_TODO.md#L1), [CTX-01](MASTER_TODO.md#L2), [BUG-01](MASTER_TODO.md#L3)
[CTX-99](MASTER_TODO.md#L4)
"""
        self.write(a.MASTER,master)
        self.write("docs/EXECUTION_TODO_20261128.md",groups)
        self.run_git("add","--",a.MASTER,"docs/EXECUTION_TODO_20261128.md")
        self.run_git("commit","-qm","coverage fixture")
        # A dirty worktree cannot hide the committed missing assignment.
        self.write("docs/EXECUTION_TODO_20261128.md",groups+"[PERF-01](MASTER_TODO.md#L5)\n")
        r=a.audit(self.root,_git=self.observe)
        q=r["queueCoverage"]
        self.assertEqual(q["status"],"REVIEW_REQUIRED")
        self.assertEqual(q["counts"],{"groups":1,"open":3,"mappedOpen":2,"unmappedOpen":1,"unknownGroupIds":1,"closedMapped":1})
        self.assertEqual(q["unmappedOpen"],[{"id":"PERF-01","priority":"P0","status":"PARTIAL"}])
        self.assertEqual(q["unknownGroupIds"],["CTX-99"])
        self.assertEqual(q["closedMapped"],["BUG-01"])
        self.assertIn("docs/EXECUTION_TODO_20261128.md",r["dirtyActiveDocs"])
        self.assertEqual(r["totalIssues"],baseline["totalIssues"])
        self.assertFalse(q["executionAllowed"] or q["currentPass"])

    def test_optional_scenario_audit_pinned_and_nonexecuting(self):
        report={"repoSha":self.sha,"counts":{"staleCurrentPointers":1},
                "stalePointers":[],"executionAllowed":False,"currentPass":False}
        with patch.object(a,"scenario_audit",return_value=report) as extra:
            baseline=a.audit(self.root, _git=self.observe)
            self.assertNotIn("scenarioAudit",baseline)
            extra.assert_not_called()
            combined=a.audit(self.root, _git=self.observe,scenarios=True)
            self.assertEqual(combined["scenarioAudit"],report)
            self.assertEqual(combined["issues"],baseline["issues"])
            extra.assert_called_once()
            extra.return_value=dict(report,repoSha="0"*40)
            with self.assertRaisesRegex(ValueError,"HEAD changed"):
                a.audit(self.root,_git=self.observe,scenarios=True)

    def test_forge_queue_shares_duplicate_rule_and_excludes_history(self):
        with self.assertRaisesRegex(ValueError,"duplicate canonical"):
            a.forge_queue(self.root)
        p=self.root/a.FORGE
        data=p.read_text(encoding="utf-8")
        self.assertIn("| DEV-TEST-01 | P1 | B | NOT STARTED |",data)
        self.write(a.FORGE,data.replace("| DEV-TEST-01 | P1 | B | NOT STARTED |","| DEV-TEST-02 | P1 | B | NOT STARTED |"))
        self.run_git("add","--",a.FORGE)
        self.run_git("commit","-qm","unique Forge rows")
        result=a.forge_queue(self.root)
        self.assertEqual([x["id"] for x in result["tasks"]],["DEV-TEST-01","DEV-TEST-02"])
        self.assertEqual(result["counts"],{"IN PROGRESS":1,"NOT STARTED":1})
        self.assertFalse(result["workingTreeAudited"] or result["executionAllowed"] or result["currentPass"])

    def test_exact_findings_and_no_unknown_false_positive(self):
        r=a.audit(self.root, _git=self.observe)
        self.assertEqual(r["repoSha"],self.sha)
        self.assertEqual(r["totalIssues"],3,r)
        self.assertEqual({(x["kind"],x["file"],x["line"]) for x in r["issues"]},
          {("duplicate_primary_task","docs/DEVTOOLS_TODO.md",6),
           ("missing_relative_path","docs/ACCEPTANCE_TODO.md",2),
           ("missing_explicit_queue_anchor","docs/S1_START.md",3)})
        self.assertEqual(r["counts"]["verified_explicit_anchor"],2)
        self.assertEqual(r["counts"]["unverified_fragment"],1)
        self.assertEqual(r["counts"]["nonregular_or_directory"],1)
        self.assertGreaterEqual(r["counts"]["unresolved_target"],2)
        self.assertGreaterEqual(r["counts"]["external_ignored"],3)
        self.assertTrue(r["coverageComplete"])
        self.assertFalse(r["workingTreeAudited"])

    def test_dirty_document_does_not_change_pinned_facts(self):
        self.write("docs/ACCEPTANCE_TODO.md","[Now fixed](Foo.md)\n")
        r=a.audit(self.root)
        self.assertIn("docs/ACCEPTANCE_TODO.md",r["dirtyActiveDocs"])
        self.assertEqual(r["totalIssues"],3)
        self.assertIn("docs/ACCEPTANCE_TODO.md",{x["file"] for x in r["issues"]})

    def test_head_race_refuses(self):
        seen=0
        def git(repo,*args):
            nonlocal seen
            if args==("rev-parse","--verify","HEAD"):
                seen+=1
                if seen==2:
                    return "0"*40+"\n"
            return self.observe(repo,*args)
        with self.assertRaisesRegex(ValueError,"HEAD changed"):
            a.audit(self.root,_git=git)

    def test_output_limits_and_workspace_root(self):
        r=a.audit(self.root,1)
        self.assertEqual(len(r["issues"]),1)
        self.assertEqual(r["totalIssues"],3)
        self.assertTrue(r["truncated"])
        with self.assertRaisesRegex(ValueError,"exact Git checkout root"):
            a.audit(self.root/"docs")
        with self.assertRaisesRegex(ValueError,"limit"):
            a.audit(self.root,0)

    def test_target_lexical_guards(self):
        for literal in ("../../outside.md","%2fetc/passwd","../.git/config","../%2egit/config","\\\\server\\share","/absolute"):
            path,why=a.target("docs/MASTER_TODO.md",literal)
            self.assertIsNone(path,literal)
            self.assertTrue(why,literal)
        self.assertEqual(a.target("docs/MASTER_TODO.md","../AGENTS.md#abc"),(("AGENTS.md","abc"),None))
        self.assertEqual(a.target("docs/MASTER_TODO.md","Some%20Name.md"),(("docs/Some Name.md",""),None))


if __name__=="__main__":
    unittest.main()
