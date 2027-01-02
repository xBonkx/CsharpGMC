"""Synthetic metadata tests; no SQL, launcher, real lease or acceptance."""
import copy
import unittest
from managed_target_policy import (
    DB_GUID, DB_ID, CATALOG, SERVER, PC2_CLIENT, SCHEMA, SCHEMA_SHARED, MECHANISM,
    Refused, owner_for_target, validate_review_only, compare_terminal
)
H=lambda c:c*64
S=lambda c:c*40
U=lambda c:c*32

def fixture(mode="read_only", unknown=False):
    target=dict(serverMachine=SERVER,serverInstance="default",database=CATALOG,
        databaseId=DB_ID,databaseGuid=DB_GUID,clientMachine=SERVER,endpoint="localhost",
        contractVersion=1,deployment=U("d"),epoch="11111111-2222-3333-4444-555555555555",
        profileSha256=H("a"),approvedTargetSha256=H("b"),principalSha256=H("c"))
    build=dict(productSha=S("d"),toolingSha=S("e"),executableSha256=H("f"),
        assemblySha256=H("1"),qualifiedProcessId=12345,peerQualifiedProcessId=None,warmRuntime=True)
    run=U("2")
    lease=dict(forgeClaimId=run,standLeaseId=run,runId=run,mechanism=MECHANISM,owner="pc1",
        repoSha=build["toolingSha"],targetGuid=DB_GUID,exclusive=True,scopeConfirmed=True)
    synthetic=mode!="read_only"
    marker="7bc08eaabec64a79a727449c1369312e"
    owner=dict(namespace="gmc-managed-qa" if synthetic else "existing-read-only",kind="ordinary_kp",
        fixtureId=marker if synthetic else None,ownerMarker="GMC-QA-MANAGED-"+marker if synthetic else None,
        objectId=10,documentIds=[20],systemIds=[25],positionIds=[30,31],synthetic=synthetic)
    baseline=dict(journalCount=295,ctVersion=295,trackingBegin=0,journalTableObjectId=1070626857,
        complete=True,priorJournalPrefixSha256=H("5"),owner=owner,ownerNamespaceProofSha256=H("a"),
        ownerFingerprintSha256=H("6"),targetRowsSha256=H("7"),collateralSha256=H("8"))
    ops=[] if not synthetic else [dict(role="wpf",kind="numeric",inverseOf=None,scopeSha256=H("b")),
                                  dict(role="wpf",kind="numeric",inverseOf=0,scopeSha256=H("b"))]
    evidence=dict(approvedTargetSha256=H("b"),nativeBeforeSha256=H("9"),buildReviewSha256=H("a"),
        leaseProofSha256=H("b"),registryProofSha256=H("c"))
    m=dict(schema=SCHEMA,taskId="A1042",runId=run,approval=dict(managedSingleDatabase=True,reviewed=False),
        target=target,build=build,lease=lease,baseline=baseline,scenario=dict(mode=mode,operations=ops,
        expectedCtDelta=len(ops),requiresUnknownAckRecovery=unknown),evidence=evidence,
        casePayload=dict(schema="gmc-forge.managed-group-owner.v1" if synthetic else "gmc-forge.managed-readonly-owner.v1",
                         basename="owner.json",sha256=H("a")))
    o={k:copy.deepcopy(m[k]) for k in ("target","build","lease","baseline","evidence","casePayload")}
    o["runtime"]=dict(identityGuidIndependentlyVerified=True,verifiedTls=True,missingPermissionCount=0,
        principalSha256=H("c"),guardReady=True,actualWpfQualified=True,peerWpfQualified=False,unmanagedSessionCount=0)
    o["registry"]=dict(complete=True,markerAbsent=True,thisRunRecorded=False,unresolvedOnTarget=False,
                      authenticatedOwner="pc1",exactRepoPin=build["toolingSha"])
    return m,o

def terminal(m):
    b=m["baseline"]; s=m["scenario"]; ops=s["operations"]; receipts=[]
    for i,op in enumerate(ops):
        receipts.append(dict(operationId=U(format(i+1,"x")),sessionId=U("a"),role=op["role"],kind=op["kind"],
            outcome="confirmed",receiptSha256=H(format(i+1,"x")),notificationSha256=H(format(i+2,"x")),
            scopeExact=True,scopeSha256=op["scopeSha256"],journalOrdinal=b["journalCount"]+i+1,ctVersion=b["ctVersion"]+i+1,
            inverseOfOperationId=None if op["inverseOf"] is None else receipts[op["inverseOf"]]["operationId"]))
    return dict(target=copy.deepcopy(m["target"]),runId=m["runId"],journalCount=b["journalCount"]+len(ops),
        ctVersion=b["ctVersion"]+s["expectedCtDelta"],trackingBegin=b["trackingBegin"],journalTableObjectId=b["journalTableObjectId"],
        complete=True,uncertain=False,unknownAckRecoveryObserved=s["requiresUnknownAckRecovery"],
        unknownAckRecoveryProofSha256=H("f") if s["requiresUnknownAckRecovery"] else None,
        unmanagedSessionCount=0,markerConsumed=True,markerSha256=H("b"),standLeaseId=m["lease"]["standLeaseId"],
        leaseExclusiveHeld=True,terminalProofSha256=H("a"),receipts=receipts,
        **{k:b[k] for k in ("priorJournalPrefixSha256","ownerFingerprintSha256","targetRowsSha256","collateralSha256")})

def bind_pc2(m,o,endpoint="tcp:192.168.101.13,1433"):
    m["target"].update(clientMachine=PC2_CLIENT,endpoint=endpoint)
    m["lease"]["owner"]="pc2"
    for k in ("target","lease"):
        o[k]=copy.deepcopy(m[k])
    o["registry"]["authenticatedOwner"]="pc2"
    if "sharedCohort" in m:
        cohort=m["sharedCohort"]
        cohort["authenticatedOwner"]="pc2"
        for row in cohort["participants"]:row["owner"]="pc2"
        o["sharedCohort"]=copy.deepcopy(cohort)

def shared_fixture(owner="pc1",endpoint=None):
    m,o=fixture()
    m["schema"]=SCHEMA_SHARED;m["lease"]["exclusive"]=False
    m["build"]["peerQualifiedProcessId"]=12346
    def participant(claim,task,pid,doc,sid):
        return dict(claimId=claim,taskId=task,owner="pc1",processId=pid,processStartUtcTicks=100+pid,
                    executableSha256=m["build"]["executableSha256"],profileSha256=m["target"]["profileSha256"],
                    principalSha256=m["target"]["principalSha256"],documentIds=[doc],
                    readMechanisms=sorted([MECHANISM,"qa-testhome-193-doc"+str(doc)]),writeMechanisms=[],
                    nativeSessions=[dict(sessionId=sid,loginUtcTicks=1000+sid)])
    m["sharedCohort"]=dict(snapshotDigest=H("d"),registryProofSha256=m["evidence"]["registryProofSha256"],
        complete=True,authenticatedOwner="pc1",exactRepoPin=m["build"]["toolingSha"],noTargetWriter=True,
        participants=[participant(m["runId"],m["taskId"],12345,20,90),participant(U("3"),"A1147",12346,21,91)])
    for k in ("lease","build","sharedCohort"):o[k]=copy.deepcopy(m[k])
    o["runtime"]["peerWpfQualified"]=True
    if owner=="pc2":
        bind_pc2(m,o,endpoint if endpoint is not None else "tcp:192.168.101.13,1433")
    elif owner!="pc1" or endpoint is not None:
        raise ValueError("fixture requires one exact reviewed client")
    return m,o


def shared_terminal(m):
    t=terminal(m);t["leaseExclusiveHeld"]=False;t["leaseContinuousHeld"]=True
    t["sharedCohort"]=copy.deepcopy(m["sharedCohort"])
    return t


class PolicyTests(unittest.TestCase):
    def assert_status(self,r,status):
        self.assertEqual(r["status"],status,r)
        self.assertIs(r["executionAllowed"],False)
        self.assertIs(r["currentPass"],False)
    def test_exact_nonzero_readonly(self):
        m,o=fixture()
        self.assert_status(validate_review_only(m,o),"READY_FOR_REVIEW")
        self.assertEqual(validate_review_only(m,o)["journalStart"],295)
        self.assert_status(compare_terminal(m,o,terminal(m)),"TERMINAL_METADATA_MATCHED")
    def test_reversible(self):
        m,o=fixture("mutating_reversible")
        self.assert_status(validate_review_only(m,o),"READY_FOR_REVIEW")
        self.assert_status(compare_terminal(m,o,terminal(m)),"TERMINAL_METADATA_MATCHED")
    def test_shared_local_readonly_cohort_is_metadata_only(self):
        m,o=shared_fixture()
        admission=validate_review_only(m,o);self.assert_status(admission,"READY_FOR_REVIEW")
        self.assertEqual(admission["leaseMode"],"shared_read_only")
        self.assertEqual(admission["backgroundConcurrency"],2)
        self.assertEqual(admission["timingMode"],"concurrent_not_solo_baseline")
        self.assertIs(admission["nativeBackendApproved"],False)
        t=shared_terminal(m);self.assert_status(compare_terminal(m,o,t),"TERMINAL_METADATA_MATCHED")
        t["sharedCohort"]["snapshotDigest"]=H("9");t["sharedCohort"]["registryProofSha256"]=H("8")
        self.assert_status(compare_terminal(m,o,t),"TERMINAL_METADATA_MATCHED")
        m["sharedCohort"]["participants"][1]["documentIds"]=[20]
        m["sharedCohort"]["participants"][1]["readMechanisms"]=sorted([MECHANISM,"qa-testhome-193-doc20"])
        o["sharedCohort"]=copy.deepcopy(m["sharedCohort"])
        self.assert_status(validate_review_only(m,o),"READY_FOR_REVIEW")

    def test_shared_rejects_unqualified_writer_stale_or_incomplete_roster(self):
        for k,value in (("complete",False),("noTargetWriter",False),("authenticatedOwner","pc2"),
                        ("exactRepoPin",S("f")),("snapshotDigest","bad"),("registryProofSha256",H("d"))):
            m,o=shared_fixture();m["sharedCohort"][k]=value;o["sharedCohort"]=copy.deepcopy(m["sharedCohort"])
            self.assert_status(validate_review_only(m,o),"HOLD")
        for k,value in (("claimId",U("2")),("taskId","A1042"),("processId",12345),("processStartUtcTicks",0),
                        ("writeMechanisms",[MECHANISM]),("readMechanisms",[MECHANISM]),("documentIds",[21,21]),
                        ("owner","pc2"),("executableSha256",H("9")),("profileSha256",H("9")),("principalSha256",H("9")),
                        ("nativeSessions",[dict(sessionId=90,loginUtcTicks=1091)])):
            with self.subTest(field=k):
                m,o=shared_fixture();m["sharedCohort"]["participants"][1][k]=value;o["sharedCohort"]=copy.deepcopy(m["sharedCohort"])
                self.assert_status(validate_review_only(m,o),"HOLD")
        m,o=shared_fixture();m["sharedCohort"]["participants"][0]["documentIds"]=[99]
        m["sharedCohort"]["participants"][0]["readMechanisms"]=sorted([MECHANISM,"qa-testhome-193-doc99"])
        o["sharedCohort"]=copy.deepcopy(m["sharedCohort"]);self.assert_status(validate_review_only(m,o),"HOLD")
        m,o=shared_fixture();o["sharedCohort"]["participants"][0]["nativeSessions"][0]["loginUtcTicks"]+=1
        self.assert_status(validate_review_only(m,o),"HOLD")
        m,o=shared_fixture();o["runtime"]["unmanagedSessionCount"]=1
        self.assert_status(validate_review_only(m,o),"HOLD")
        m,o=shared_fixture();o["registry"]["unresolvedOnTarget"]=True
        self.assert_status(validate_review_only(m,o),"HOLD")
        m,o=fixture("mutating_reversible");m["schema"]=SCHEMA_SHARED
        m["lease"]["exclusive"]=False;o["lease"]=copy.deepcopy(m["lease"])
        m["sharedCohort"],o["sharedCohort"]={},{}
        self.assert_status(validate_review_only(m,o),"HOLD")

    def test_shared_terminal_keeps_exact_owner_session_and_zero_journal(self):
        for k,value in (("leaseContinuousHeld",False),("leaseExclusiveHeld",True),("journalCount",296),("ctVersion",296),
                        ("receipts",[{}]),("uncertain",True),("markerConsumed",False),("targetRowsSha256",H("9")),
                        ("priorJournalPrefixSha256",H("9")),("unmanagedSessionCount",1)):
            m,o=shared_fixture();t=shared_terminal(m);t[k]=value
            self.assert_status(compare_terminal(m,o,t),"HOLD")
        m,o=shared_fixture();t=shared_terminal(m)
        t["sharedCohort"]["participants"][1]["nativeSessions"][0]["loginUtcTicks"]+=1
        self.assert_status(compare_terminal(m,o,t),"HOLD")
        m,o=shared_fixture();t=shared_terminal(m);t["sharedCohort"]["noTargetWriter"]=False
        self.assert_status(compare_terminal(m,o,t),"HOLD")
        m,o=shared_fixture();t=shared_terminal(m);del t["sharedCohort"]
        self.assert_status(compare_terminal(m,o,t),"HOLD")

    def test_metadata_never_authorizes(self):
        m,o=fixture();m["approval"]["reviewed"]=True
        self.assert_status(validate_review_only(m,o),"READY_FOR_REVIEW")
    def test_wrong_target_matching_observation(self):
        for k,v in (("database","Other"),("databaseId",194),("databaseId",193.0),("databaseGuid","11111111-1111-1111-1111-111111111111"),
                    ("serverMachine","OTHER-PC"),("serverInstance","SQLEXPRESS"),("contractVersion",2),("epoch","bad")):
            with self.subTest(k=k):
                m,o=fixture();m["target"][k]=v;o["target"]=copy.deepcopy(m["target"])
                self.assert_status(validate_review_only(m,o),"HOLD")
    def test_exact_client_and_endpoint(self):
        local=fixture()[0]["target"]
        for endpoint in ("localhost","tcp:localhost,1433"):
            self.assertEqual(owner_for_target(dict(local,endpoint=endpoint)),"pc1")
        for endpoint in ("tcp:192.168.101.13,1433","tcp:"+SERVER+",1433"):
            m,o=fixture();bind_pc2(m,o,endpoint)
            self.assertEqual(owner_for_target(m["target"]),"pc2")
            self.assert_status(validate_review_only(m,o),"READY_FOR_REVIEW")
            self.assert_status(compare_terminal(m,o,terminal(m)),"TERMINAL_METADATA_MATCHED")
        for client,endpoint in ((SERVER,"tcp:192.168.101.13,1433"),
                                (PC2_CLIENT,"localhost"),(PC2_CLIENT,"tcp:localhost,1433"),
                                ("PC2","tcp:192.168.101.13,1433"),
                                ("FOREIGN-PC","tcp:192.168.101.13,1433"),
                                (PC2_CLIENT.lower(),"tcp:192.168.101.13,1433"),
                                (PC2_CLIENT,"tcp:192.168.101.12,1433"),
                                (PC2_CLIENT,"tcp:192.168.101.13,1444"),
                                (PC2_CLIENT,"tcp:"+SERVER+",1433;TrustServerCertificate=True")):
            with self.subTest(client=client,endpoint=endpoint):
                m,o=fixture();bind_pc2(m,o,endpoint)
                m["target"]["clientMachine"]=client;o["target"]=copy.deepcopy(m["target"])
                with self.assertRaises(Refused):owner_for_target(m["target"])
                self.assert_status(validate_review_only(m,o),"HOLD")
        m,o=fixture();bind_pc2(m,o)
        m["lease"]["owner"]="pc1";o["lease"]=copy.deepcopy(m["lease"])
        self.assert_status(validate_review_only(m,o),"HOLD")
        m,o=fixture();bind_pc2(m,o);o["registry"]["authenticatedOwner"]="pc1"
        self.assert_status(validate_review_only(m,o),"HOLD")
        m,o=fixture("mutating_reversible");bind_pc2(m,o)
        self.assertEqual(validate_review_only(m,o)["reason"],"REMOTE_READ_ONLY_REQUIRED")
        self.assert_status(validate_review_only(m,o),"HOLD")

    def test_shared_pc2_readonly_and_terminal_are_metadata_only(self):
        for endpoint in ("tcp:192.168.101.13,1433","tcp:"+SERVER+",1433"):
            m,o=shared_fixture(owner="pc2",endpoint=endpoint)
            result=validate_review_only(m,o)
            self.assert_status(result,"READY_FOR_REVIEW")
            self.assertEqual(result["leaseMode"],"shared_read_only")
            self.assertIs(result["nativeBackendApproved"],False)
            self.assert_status(compare_terminal(m,o,shared_terminal(m)),"TERMINAL_METADATA_MATCHED")

    def test_shared_pc2_rejects_mixed_owner_target_and_processes(self):
        for part,key,value in (
            ("target","clientMachine","FOREIGN-PC"),
            ("target","endpoint","localhost"),
            ("lease","owner","pc1"),
            ("registry","authenticatedOwner","pc1"),
            ("sharedCohort","authenticatedOwner","pc1"),
            ("participant","owner","pc1"),
            ("participant","processId",12345),
            ("participant","processId",65432),
            ("participant","principalSha256",H("d")),
            ("participant","profileSha256",H("d")),
            ("participant","writeMechanisms",[MECHANISM]),
            ("participant","nativeSessions",[dict(sessionId=90,loginUtcTicks=1091)])):
            with self.subTest(part=part,key=key):
                m,o=shared_fixture(owner="pc2")
                if part=="registry":
                    o[part][key]=value
                elif part=="participant":
                    m["sharedCohort"]["participants"][1][key]=value
                    o["sharedCohort"]=copy.deepcopy(m["sharedCohort"])
                else:
                    m[part][key]=value;o[part]=copy.deepcopy(m[part])
                self.assert_status(validate_review_only(m,o),"HOLD")
        m,o=shared_fixture(owner="pc2")
        t=shared_terminal(m);t["sharedCohort"]["participants"][1]["owner"]="pc1"
        self.assert_status(compare_terminal(m,o,t),"HOLD")
    def test_stale_and_extra_credentials(self):
        for part,k,v in (("target","deployment",U("f")),("baseline","journalCount",296),("baseline","ctVersion",295.0),
                         ("build","qualifiedProcessId",1),("evidence","nativeBeforeSha256",H("d")),("casePayload","sha256",H("f"))):
            with self.subTest(part=part,k=k):
                m,o=fixture();o[part][k]=v;self.assert_status(validate_review_only(m,o),"HOLD")
        for extra in ("connectionString","password","freshDisposableCopy"):
            m,o=fixture();m["target"][extra]="x";o["target"]=copy.deepcopy(m["target"])
            self.assert_status(validate_review_only(m,o),"HOLD")
    def test_runtime_registry_and_lease(self):
        for k,v in (("identityGuidIndependentlyVerified",False),("verifiedTls",False),("missingPermissionCount",1),("actualWpfQualified",False),
                    ("guardReady",False),("unmanagedSessionCount",1),("principalSha256",H("f"))):
            m,o=fixture();o["runtime"][k]=v;self.assert_status(validate_review_only(m,o),"HOLD")
        for k,v in (("complete",False),("markerAbsent",False),("thisRunRecorded",True),("unresolvedOnTarget",True),
                    ("authenticatedOwner","pc2"),("exactRepoPin",S("f"))):
            m,o=fixture();o["registry"][k]=v;self.assert_status(validate_review_only(m,o),"HOLD")
        for k,v in (("exclusive",False),("runId",U("f")),("standLeaseId",U("f")),("mechanism","unrelated")):
            m,o=fixture();m["lease"][k]=v;o["lease"]=copy.deepcopy(m["lease"])
            self.assert_status(validate_review_only(m,o),"HOLD")
    def test_owner_payload_and_inverse(self):
        for k,v in (("complete",False),("trackingBegin",296),("journalTableObjectId",0)):
            m,o=fixture();m["baseline"][k]=v;o["baseline"]=copy.deepcopy(m["baseline"])
            self.assert_status(validate_review_only(m,o),"HOLD")
        for k,v in (("positionIds",[30,30]),("ownerMarker","WRONG"),("namespace","existing-read-only")):
            m,o=fixture("mutating_reversible");m["baseline"]["owner"][k]=v;o["baseline"]=copy.deepcopy(m["baseline"])
            self.assert_status(validate_review_only(m,o),"HOLD")
        for name in ("../owner.json","CON.json","LPT1.json","a"*97+".json"):
            m,o=fixture();m["casePayload"]["basename"]=name;o["casePayload"]=copy.deepcopy(m["casePayload"])
            self.assert_status(validate_review_only(m,o),"HOLD")
        for k,v in (("role","peer"),("scopeSha256",H("f")),("inverseOf",None)):
            m,o=fixture("mutating_reversible");m["scenario"]["operations"][1][k]=v
            self.assert_status(validate_review_only(m,o),"HOLD")
    def test_optional_actual_peer_shape(self):
        m,o=fixture();m["build"]["peerQualifiedProcessId"]=12346;o["build"]=copy.deepcopy(m["build"])
        self.assert_status(validate_review_only(m,o),"HOLD")
        o["runtime"]["peerWpfQualified"]=True
        self.assert_status(validate_review_only(m,o),"READY_FOR_REVIEW")
        m["build"]["peerQualifiedProcessId"]=12345;o["build"]=copy.deepcopy(m["build"])
        self.assert_status(validate_review_only(m,o),"HOLD")
    def test_terminal_hold(self):
        for k,v in (("uncertain",True),("complete",False),("journalCount",296),("ctVersion",296),("trackingBegin",True),
                    ("priorJournalPrefixSha256",H("f")),("targetRowsSha256",H("f")),("collateralSha256",H("f")),
                    ("unmanagedSessionCount",1),("markerConsumed",False),("leaseExclusiveHeld",False)):
            m,o=fixture("mutating_reversible");t=terminal(m);t[k]=v
            self.assert_status(compare_terminal(m,o,t),"HOLD")
        for k,v in (("outcome","unknown"),("scopeExact",False),("receiptSha256","bad"),("inverseOfOperationId",None),
                    ("sessionId",U("f")),("operationId",U("1")),("scopeSha256",H("f")),("journalOrdinal",295),
                    ("ctVersion",295),("notificationSha256",H("2"))):
            m,o=fixture("mutating_reversible");t=terminal(m);t["receipts"][1][k]=v
            self.assert_status(compare_terminal(m,o,t),"HOLD")
    def test_unknown_ack_not_inferred(self):
        m,o=fixture("mutating_reversible",unknown=True);t=terminal(m);t["unknownAckRecoveryObserved"]=False
        self.assert_status(compare_terminal(m,o,t),"HOLD")
    def test_distinct_peer_and_own_restore(self):
        m,o=fixture("mutating_reversible")
        m["scenario"]["operations"]=[dict(role="peer",kind="reserve",inverseOf=None,scopeSha256=H("a")),
            dict(role="wpf",kind="smr",inverseOf=None,scopeSha256=H("b")),
            dict(role="wpf",kind="smr",inverseOf=1,scopeSha256=H("b")),
            dict(role="peer",kind="reserve",inverseOf=0,scopeSha256=H("a"))]
        m["scenario"]["expectedCtDelta"]=4
        t=terminal(m)
        for r in t["receipts"]:r["sessionId"]=U("a" if r["role"]=="peer" else "b")
        self.assert_status(compare_terminal(m,o,t),"TERMINAL_METADATA_MATCHED")
        t["receipts"][2]["sessionId"]=U("a")
        self.assert_status(compare_terminal(m,o,t),"HOLD")

if __name__=="__main__":
    unittest.main()
