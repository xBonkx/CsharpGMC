"""Fixed reviewed scenario shapes. No generic role count, selector or SQL inputs."""
from __future__ import annotations

from dataclasses import dataclass
import re


@dataclass(frozen=True)
class CasePolicy:
    case: str
    selector: str
    roles: tuple[str,...]
    document_id: int
    positions: tuple[int,...]
    journal_count: int
    position_audit_rows: int
    terminal_marker: str
    peer_pattern: re.Pattern


PAIR=CasePolicy(
    "natural-twin-two","GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN_NATURAL",
    ("a","b"),20066,(57957,57973),4,4,
    "FORGE_NATURAL_TWIN_PAIR role={role} exact_native_roots=True original_owner=True own2_peer2=True J4=True independent_full_native_postflight_required=True",
    re.compile(r"PASS WPF_PEER twin=True role=([ab]) company_summary=False grouped_work=False linked_rest=False same_root=False session=([0-9a-f]{32}) local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=4\Z"))
# Exact separately reviewed C harness contract (no inheritance of the old TWIN3 selector).
THREE=CasePolicy(
    "natural-twin-three","GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN3_NATURAL",
    ("a","b","c"),20066,(57957,57973,58123),6,6,
    "FORGE_NATURAL_TWIN_TRIPLE role={role} exact_native_roots=True original_owner=True own2_each=True J6=True independent_full_native_postflight_required=True",
    re.compile(r"PASS WPF_TRIPLE role=([abc]) session=([0-9a-f]{32}) three_sessions=True peer_commits_before_A_ACK=True local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=6\Z"))


def case_policy(case):
    if case==PAIR.case:
        return PAIR
    if case==THREE.case:
        return THREE
    raise ValueError("UNSUPPORTED_REVIEWED_CASE")
