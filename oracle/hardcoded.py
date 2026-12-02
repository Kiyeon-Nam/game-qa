"""하드코딩 규칙: 온톨로지 효과 검증(#109)의 비교 대상

- 온톨로지(개념 계층·SHACL) 없이 규칙 9개를 라벨링 클래스 이름에 직접 작성한 조건문
- 입력·출력은 validate.violations와 같음: 추론 결과, 파라미터 → (규칙 ID, 대상 id 목록) 정렬 목록
- 대상 순서: validate.py와 같이 첫 대상 뒤는 id 순
- 게임별 설정(oracle/hardcoded_games/<게임>.json): off(판정하지 않는 규칙 ID), params(파라미터)

실행: python -m game_qa.oracle.hardcoded <게임별 설정.json> <출력 폴더> <추론 결과.json ...>
"""

import json
import sys
from pathlib import Path

from game_qa.oracle.graph import SCREEN

ENTITY = ("Character", "LooseObject", "Equipment", "GroundedObject")


def _order(first, rest):
    return (first, *sorted(rest, key=lambda x: (isinstance(x, str), x if isinstance(x, int) else 0)))


def load(path):
    """게임별 설정 읽기"""
    config = json.loads(Path(path).read_text(encoding="utf-8"))
    if set(config) != {"off", "params"}:
        raise ValueError(f"설정 항목은 off, params: {sorted(config)}")
    return config


def violations(result, params, off=()):
    """off: 판정하지 않는 규칙 ID"""
    p = params
    cls = {x["id"]: x["class"] for x in result["instances"]}
    of = lambda *names: sorted(i for i, c in cls.items() if c in names)
    rel = {}
    for r in result["relations"]:
        rel.setdefault(r["type"], set()).add((r["subject"], r["object"]))
    m = {}
    for x in result["measurements"]:
        m[(x["name"], *x["args"])] = x["value"]
    found = set()

    # 체력바와 개체 사이 거리 (체력바 id → {개체 id: 거리})
    dist = {i: {e: m[("distance", i, e)] for e in of(*ENTITY) if ("distance", i, e) in m} for i in of("HealthBar")}

    def nearest_two(i):
        """가장 가까운 개체 e1과 그다음 개체 e2. 거리가 같으면 id 순"""
        ranked = sorted(dist[i].items(), key=lambda kv: (kv[1], kv[0]))
        return ranked[0] if ranked else None, ranked[1] if len(ranked) > 1 else None

    def between_two(i):
        """체력바가 두 개체 사이에 떠 있음 (R-003 조건 1)"""
        first, second = nearest_two(i)
        if first is None or second is None or first[1] <= p["attach_distance"]:
            return None
        return (first[0], second[0]) if first[1] / second[1] >= p["midpoint_ratio"] else None

    for i in of("HealthBar"):
        # R-001 대상 없는 체력바
        near = any(d <= p["search_radius"] for d in dist[i].values())
        at_edge = (i, SCREEN) in rel.get("touches", ())
        hidden = m.get(("foreground_coverage", i), 0.0) >= p["foreground_cover_min"]
        if not near and not at_edge and not hidden:
            found.add(("R-001", (i,)))
        # R-003 조건 1 두 개체 사이
        pair = between_two(i)
        if pair:
            found.add(("R-003", _order(i, pair)))
        # R-002 대상에서 멀리 떨어진 체력바 (두 개체 사이인 경우는 R-003)
        for s, e in rel.get("represents", ()):
            if s == i and p["attach_distance"] < dist[i].get(e, float("inf")) <= p["search_radius"] and not pair:
                found.add(("R-002", (i, e)))

    # R-003 조건 2 한 개체에 체력바 둘 이상
    for e in of(*ENTITY):
        bars = [i for i in of("HealthBar") if dist[i].get(e, float("inf")) <= p["attach_distance"]]
        if len(bars) >= 2:
            found.add(("R-003", _order(e, bars)))

    # R-004 캐릭터 지형 파묻힘, R-005 아이템 지형 박힘
    for c in of("Character"):
        if m[("overlap_ratio", c)] > p["char_terrain_overlap_max"]:
            found.add(("R-004", (c,)))
    for o in of("LooseObject"):
        if m[("overlap_ratio", o)] > p["item_terrain_overlap_max"]:
            found.add(("R-005", (o,)))

    # R-006 바닥 고정 오브젝트 부유
    for o in of("GroundedObject"):
        if m[("support_gap", o)] > p["support_gap_max"] and m.get(("foreground_coverage", o), 0.0) < p["foreground_cover_min"]:
            found.add(("R-006", (o,)))

    # R-008 장비가 캐릭터에서 떨어짐
    for q, c in rel.get("attachedTo", ()):
        if m[("edge_distance", q, c)] > p["equip_gap_max"]:
            found.add(("R-008", (q, c)))

    # R-009 HUD 요소끼리 부분 겹침
    huds = of("HUDElement")
    for k, a in enumerate(huds):
        for b in huds[k + 1:]:
            v = m.get(("mutual_overlap", a, b), m.get(("mutual_overlap", b, a)))
            if p["hud_overlap_min"] < v < p["hud_contain_min"]:
                found.add(("R-009", (a, b)))

    # R-010 텍스트가 패널·화면 밖으로 나감
    for x in of("TextLabel"):
        for s, panel in rel.get("belongsTo", ()):
            if s != x:
                continue
            if m[("contain_ratio", panel, x)] < p["text_contain_min"] or (x, panel) in rel.get("touches", ()):
                found.add(("R-010", (x, panel)))
        if (x, SCREEN) in rel.get("touches", ()):
            found.add(("R-010", (x, SCREEN)))
    found = {v for v in found if v[0] not in off}
    return sorted(found, key=lambda v: (v[0], [str(t) for t in v[1]]))


def main(config_path, out_dir, *result_paths):
    config = load(config_path)
    out = Path(out_dir)
    out.mkdir(parents=True, exist_ok=True)
    for path in map(Path, result_paths):
        result = json.loads(path.read_text(encoding="utf-8"))
        frame = {"source": result["frame"]["source"], "index": result["frame"]["index"]}
        found = violations(result, config["params"], config["off"])
        report = {"frame": frame, "violations": [{"rule": r, "targets": list(t)} for r, t in found]}
        (out / path.name).write_text(json.dumps(report, ensure_ascii=False), encoding="utf-8")


if __name__ == "__main__":
    if len(sys.argv) < 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
