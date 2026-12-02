"""판정 파이프라인 ⑥: 추론 결과를 검증해 판정 리포트(schemas/report.schema.json) 생성

실행: python -m game_qa.oracle.report <게임별 매핑.json> <출력 폴더> <추론 결과.json ...>
- 게임별 매핑(ontology/mappings/): 파라미터, 전제가 성립하는 규칙만 판정
"""

import json
import sys
from pathlib import Path

from game_qa.ontology import mapping
from game_qa.oracle.validate import violations


def to_report(result, params, active=None):
    """active: 판정할 규칙 ID 집합. None이면 전부"""
    frame = {"source": result["frame"]["source"], "index": result["frame"]["index"]}
    return {"frame": frame, "violations": [{"rule": rule, "targets": list(targets)} for rule, targets in violations(result, params, active=active)]}


def main(mapping_path, out_dir, *result_paths):
    game = mapping.load(mapping_path)
    params, active = game["params"], mapping.active_rules(game)
    out = Path(out_dir)
    out.mkdir(parents=True, exist_ok=True)
    for path in map(Path, result_paths):
        report = to_report(json.loads(path.read_text(encoding="utf-8")), params, active)
        (out / path.name).write_text(json.dumps(report, ensure_ascii=False), encoding="utf-8")


if __name__ == "__main__":
    if len(sys.argv) < 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
