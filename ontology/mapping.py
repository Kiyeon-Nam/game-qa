"""④ 게임별 매핑 읽기 (ontology/mappings/<게임>.json, game_qa.ontology.mapping)

- premises: 전제 ID → 성립 여부. 규칙이 쓰는 전제(rules.ttl의 gqr:premise)는 모두 선언
- params: 추론·규칙 파라미터
- 판정하는 규칙: 전제가 모두 성립하는 규칙 (전제 없는 규칙은 항상)
"""

import json
from functools import cache
from pathlib import Path

from rdflib import Graph, Namespace

GQR = Namespace("https://github.com/Kiyeon-Nam/game-qa/rules#")
RULES = Path(__file__).resolve().parent / "rules.ttl"
KEYS = {"premises", "params"}


@cache
def rule_premises():
    """규칙 ID → 전제 ID 집합"""
    g = Graph().parse(RULES)
    out = {}
    for shape, rule in g.subject_objects(GQR.rule):
        out.setdefault(str(rule), set()).update(map(str, g.objects(shape, GQR.premise)))
    return {r: frozenset(p) for r, p in out.items()}


def load(path):
    """매핑 파일을 읽고 형식 확인. 전제 선언이 빠지거나 모르는 전제가 있으면 에러"""
    mapping = json.loads(Path(path).read_text(encoding="utf-8"))
    if set(mapping) != KEYS:
        raise ValueError(f"매핑 항목은 {sorted(KEYS)}: {sorted(mapping)}")
    used = set().union(*rule_premises().values())
    declared = set(mapping["premises"])
    if used - declared:
        raise ValueError(f"전제 선언 누락: {', '.join(sorted(used - declared))}")
    if declared - used:
        raise ValueError(f"규칙이 쓰지 않는 전제: {', '.join(sorted(declared - used))}")
    if not all(isinstance(v, bool) for v in mapping["premises"].values()):
        raise ValueError("전제 값은 true 또는 false")
    return mapping


def active_rules(mapping):
    """판정하는 규칙 ID 집합"""
    return {r for r, ps in rule_premises().items() if all(mapping["premises"][p] for p in ps)}
