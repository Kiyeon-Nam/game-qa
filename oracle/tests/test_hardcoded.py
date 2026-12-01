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
