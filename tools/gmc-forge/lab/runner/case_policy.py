"""Fixed reviewed scenario shapes. No generic role count, selector or SQL inputs."""
from __future__ import annotations

from dataclasses import dataclass
import re


@dataclass(frozen=True)
class CasePolicy:
    case: str
    selector: str
    roles: tuple[str,...]
    document_ids: tuple[int,...]
    owner_ids: tuple[int,...]
    positions: tuple[int,...]
    journal_count: int
    position_audit_rows: int
    terminal_marker: str
    peer_pattern: re.Pattern | None
    global_session_pattern: re.Pattern | None = None

    def target(self, role):
        i=self.roles.index(role)
        return {"role":role,"documentId":self.document_ids[i],"positionId":self.positions[i],"ownerId":self.owner_ids[i]}

    def targets(self):
        return [self.target(role) for role in self.roles]


PAIR=CasePolicy(
    "natural-twin-two","GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN_NATURAL",
    ("a","b"),(20066,20066),(10016,10016),(57957,57973),4,4,
    "FORGE_NATURAL_TWIN_PAIR role={role} exact_native_roots=True original_owner=True own2_peer2=True J4=True independent_full_native_postflight_required=True",
    re.compile(r"PASS WPF_PEER twin=True role=([ab]) company_summary=False grouped_work=False linked_rest=False same_root=False session=([0-9a-f]{32}) local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=4\Z"))
# Exact separately reviewed C harness contract (no inheritance of the old TWIN3 selector).
THREE=CasePolicy(
    "natural-twin-three","GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN3_NATURAL",
    ("a","b","c"),(20066,20066,20066),(10016,10016,10016),(57957,57973,58123),6,6,
    "FORGE_NATURAL_TWIN_TRIPLE role={role} exact_native_roots=True original_owner=True own2_each=True J6=True independent_full_native_postflight_required=True",
    re.compile(r"PASS WPF_TRIPLE role=([abc]) session=([0-9a-f]{32}) three_sessions=True peer_commits_before_A_ACK=True local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=6\Z"))


# D: global roles (local Twin/Summary group marker diagnostics are not acceptance).
FIVE=CasePolicy(
    "natural-five-two-docs","GMC_FINANCIAL_ROOT_CONCURRENT_WPF_FIVE_NATURAL",
    ("a","b","c","d","e"),(20066,20066,20066,37,37),(10016,10016,10016,12,12),
    (57957,57973,58123,15866,15867),10,10,
    "FORGE_NATURAL_FIVE role={role} session={session} exact_native_roots=True both_owners=True own2_each=True J10=True independent_full_native_postflight_required=True",
    None,
    re.compile(r"FORGE_NATURAL_FIVE role=([abcde]) session=([0-9a-f]{32}) exact_native_roots=True both_owners=True own2_each=True J10=True independent_full_native_postflight_required=True\Z"))


@dataclass(frozen=True)
class ManagedOpening:
    """One existing KP per role. No implicit owner, position or J0."""
    case: str = "managed-materials-readonly"
    selector: str = "GMC_INPUT_MANAGED_COST_OPENING_READONLY"
    roles: tuple = ("a","b")
    tasks: tuple = ("974","980")
    mode: str = "--runtime-input-burst-check"
    # This is the active exact role-envelope workflow, not the static owner
    # manifest or historic reconciliation schema.
    protocol: str = "gmc-forge.managed-readonly.v2"

    def targets(self):
        return [dict(role=r,taskId=t) for r,t in zip(self.roles,self.tasks)]


OPENING=ManagedOpening()


def case_policy(case):
    if case==OPENING.case:
        return OPENING
    if case==PAIR.case:
        return PAIR
    if case==THREE.case:
        return THREE
    if case==FIVE.case:
        return FIVE
    raise ValueError("UNSUPPORTED_REVIEWED_CASE")
