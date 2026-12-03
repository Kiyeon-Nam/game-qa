from pathlib import Path

import pytest

from game_qa.oracle import hardcoded
from game_qa.oracle.tests import test_validate

# 판정 결과를 확인하는 test_validate 테스트를 하드코딩 규칙으로 그대로 실행 (입력 검사·저장소 테스트 제외)
CASES = [
    name for name in dir(test_validate)
    if name.startswith("test_r") and name not in {"test_relation_scoped_measurements"}
]


@pytest.mark.parametrize("name", CASES)
def test_same_results_as_shacl(name, monkeypatch):
    monkeypatch.setattr(test_validate, "violations", lambda f, params, store=None: hardcoded.violations(f, params))
    getattr(test_validate, name)()


ROOT = Path(__file__).resolve().parents[2]
GAMES = sorted(p.stem for p in (ROOT / "oracle" / "hardcoded_games").glob("*.json"))


@pytest.mark.parametrize("game", GAMES)
def test_game_config_matches_mapping(game):
    """하드코딩 게임별 설정: 끄는 규칙은 같은 게임 매핑에서 전제가 성립하지 않는 규칙, 파라미터는 매핑과 같음"""
    from game_qa.ontology import mapping
    config = hardcoded.load(ROOT / "oracle" / "hardcoded_games" / f"{game}.json")
    loaded = mapping.load(ROOT / "ontology" / "mappings" / f"{game}.json")
    assert set(config["off"]) == set(mapping.rule_premises()) - mapping.active_rules(loaded)
    assert config["params"] == loaded["params"]


def test_off_rules_not_judged():
    f = test_validate.frame([(1, "Character"), (2, "LooseObject")], measurements=[("overlap_ratio", [1], 0.4), ("overlap_ratio", [2], 0.5)])
    assert hardcoded.violations(f, test_validate.PARAMS, off=("R-004",)) == [("R-005", (2,))]
