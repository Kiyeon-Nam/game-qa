import json

import pytest

from game_qa.ontology import mapping

ROOT = mapping.RULES.parent


def write(tmp_path, data):
    path = tmp_path / "game.json"
    path.write_text(json.dumps(data), encoding="utf-8")
    return path


def test_corgi_mapping_turns_off_rules_of_unmet_premise():
    """Corgi는 지형이 개체 앞에 그려져 P-03 불성립: R-004·R-005만 판정하지 않음"""
    game = mapping.load(ROOT / "mappings" / "corgi.json")
    assert set(mapping.rule_premises()) - mapping.active_rules(game) == {"R-004", "R-005"}


def test_rules_without_premise_always_active():
    game = {"premises": {p: False for p in set().union(*mapping.rule_premises().values())}, "params": {}}
    assert mapping.active_rules(game) == {r for r, ps in mapping.rule_premises().items() if not ps}


@pytest.mark.parametrize(
    "premises",
    [
        {"P-01": True, "P-02": True},  # 선언 누락
        {"P-01": True, "P-02": True, "P-03": True, "P-99": True},  # 규칙이 쓰지 않는 전제
        {"P-01": True, "P-02": True, "P-03": "yes"},  # 참·거짓이 아님
    ],
)
def test_invalid_premises_rejected(tmp_path, premises):
    with pytest.raises(ValueError):
        mapping.load(write(tmp_path, {"premises": premises, "params": {}}))


def test_unknown_key_rejected(tmp_path):
    with pytest.raises(ValueError):
        mapping.load(write(tmp_path, {"premises": {"P-01": True, "P-02": True, "P-03": True}, "params": {}, "rules": []}))
