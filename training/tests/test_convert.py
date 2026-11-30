import json
from pathlib import Path

import numpy as np
import pytest
import yaml
from pycocotools import mask as cocomask

from game_qa.training.convert import convert, merge, polygons, split

ROOT = Path(__file__).resolve().parents[2]


def example_labels():
    return json.loads((ROOT / "schemas" / "examples" / "label.json").read_text(encoding="utf-8"))


def touch_images(folder, labels):
    for img in labels["images"]:
        (folder / img["file_name"]).write_bytes(b"")


def read_lines(path):
    return [line.split() for line in path.read_text(encoding="utf-8").splitlines()]


def test_example_label_converted(tmp_path):
    labels = example_labels()
    touch_images(tmp_path, labels)
    data = yaml.safe_load(convert(tmp_path, tmp_path / "out", [labels]).read_text(encoding="utf-8"))
    assert data["names"] == {c["id"]: c["name"] for c in labels["categories"]}

    lines = read_lines(tmp_path / "out" / "labels" / "train" / "example_001.txt")
    assert [int(line[0]) for line in lines] == [a["category_id"] for a in labels["annotations"]]
    img = labels["images"][0]
    first = labels["annotations"][0]["segmentation"][0]
    expected = np.asarray(first, float).reshape(-1, 2) / [img["width"], img["height"]]
    assert np.allclose(np.asarray(lines[0][1:], float).reshape(-1, 2), expected, atol=1e-6)


def test_rle_becomes_outline():
    mask = np.zeros((20, 30), np.uint8)
    mask[5:10, 4:12] = 1
    rle = cocomask.encode(np.asfortranarray(mask))
    rle["counts"] = rle["counts"].decode("ascii")
    (poly,) = polygons(rle, 20, 30)
    assert poly[:, 0].min() == 4 and poly[:, 0].max() == 11
    assert poly[:, 1].min() == 5 and poly[:, 1].max() == 9


def test_merge_keeps_all_vertices_in_one_polygon():
    a = np.array([[0, 0], [2, 0], [2, 2], [0, 2]], float)
    b = a + 10
    merged = merge([a, b])
    assert {tuple(p) for p in merged} == {tuple(p) for p in np.concatenate([a, b])}
    assert len(merged) == len(a) + len(b) + 2


def test_split_is_deterministic_and_disjoint():
    names = [f"img_{k:02}.png" for k in range(10)]
    train, val = split(names, 0.2, seed=0)
    assert (train, val) == split(list(reversed(names)), 0.2, seed=0)
    assert train.isdisjoint(val) and train | val == set(names) and len(val) == 2


def test_single_image_used_for_both():
    assert split(["a.png"], 0.2, 0) == ({"a.png"}, {"a.png"})


def test_mismatched_categories_rejected(tmp_path):
    a, b = example_labels(), example_labels()
    b["images"][0]["file_name"] = "other.png"
    b["categories"][0]["name"] = "Hero"
    with pytest.raises(ValueError):
        convert(tmp_path, tmp_path / "out", [a, b])


def test_val_labels_used_as_split(tmp_path):
    """검증 라벨 지정 시 섞지 않고 라벨 그대로 분할, 검증 이미지는 별도 폴더에서"""
    train_dir, val_dir = tmp_path / "train", tmp_path / "val"
    train_dir.mkdir()
    val_dir.mkdir()
    a, b = example_labels(), example_labels()
    extra = dict(a["images"][0], id=2, file_name="example_002.png")
    a["images"].append(extra)
    a["annotations"].append(dict(a["annotations"][0], id=99, image_id=2))
    b["images"][0]["file_name"] = "eval_001.png"
    touch_images(train_dir, a)
    touch_images(val_dir, b)
    convert(train_dir, tmp_path / "out", [a], val=0.5, val_labels=[b], val_image_dir=val_dir)
    names = lambda s: sorted(p.name for p in (tmp_path / "out" / "images" / s).iterdir())
    assert names("train") == ["example_001.png", "example_002.png"]
    assert names("val") == ["eval_001.png"]
    assert (tmp_path / "out" / "labels" / "val" / "eval_001.txt").read_text(encoding="utf-8")


def scene_labels(names):
    """example 라벨의 이미지·주석을 프레임 이름마다 복제"""
    base = example_labels()
    labels = dict(base, images=[], annotations=[])
    for k, name in enumerate(names, 1):
        labels["images"].append(dict(base["images"][0], id=k, file_name=name))
        labels["annotations"] += [dict(a, id=k * 100 + j, image_id=k) for j, a in enumerate(base["annotations"])]
    return labels


def subset_names(out, subset):
    return sorted(p.name for p in (out / "images" / subset).iterdir())


def test_val_scenes_split_by_frame_scene(tmp_path):
    """검증 장면 지정 시 프레임 이름의 장면으로 학습 라벨을 나눔. 이름이 겹치는 장면(Rooms1, Rooms12)은 구분"""
    names = ["corgi_Rooms1_00.png", "corgi_Rooms1_01.png", "corgi_Rooms12_00.png", "corgi_Forest_hb00.png"]
    labels = scene_labels(names)
    touch_images(tmp_path, labels)
    convert(tmp_path, tmp_path / "out", [labels], val=0.5, val_scenes=["corgi_Rooms1", "corgi_Forest"])
    assert subset_names(tmp_path / "out", "train") == ["corgi_Rooms12_00.png"]
    assert subset_names(tmp_path / "out", "val") == ["corgi_Forest_hb00.png", "corgi_Rooms1_00.png", "corgi_Rooms1_01.png"]


def test_unknown_val_scene_rejected(tmp_path):
    labels = scene_labels(["corgi_A_00.png", "corgi_B_00.png"])
    touch_images(tmp_path, labels)
    with pytest.raises(ValueError):
        convert(tmp_path, tmp_path / "out", [labels], val_scenes=["corgi_C"])


def test_val_labels_and_scenes_exclusive(tmp_path):
    labels = scene_labels(["corgi_A_00.png", "corgi_B_00.png"])
    with pytest.raises(ValueError):
        convert(tmp_path, tmp_path / "out", [labels], val_labels=[scene_labels(["corgi_C_00.png"])], val_scenes=["corgi_A"])


def test_test_labels_kept_out_of_train_and_val(tmp_path):
    """평가 라벨은 data.yaml의 test로만 변환. 무작위 분할에도 섞이지 않음"""
    train_dir, test_dir = tmp_path / "train", tmp_path / "test"
    train_dir.mkdir()
    test_dir.mkdir()
    labels = scene_labels(["corgi_A_00.png", "corgi_A_01.png", "corgi_B_00.png"])
    evals = scene_labels(["corgi_E_00.png", "corgi_E_01.png"])
    touch_images(train_dir, labels)
    touch_images(test_dir, evals)
    out = tmp_path / "out"
    data = yaml.safe_load(convert(train_dir, out, [labels], val_scenes=["corgi_B"], test_labels=[evals], test_image_dir=test_dir).read_text(encoding="utf-8"))
    assert data["test"] == "images/test"
    assert subset_names(out, "train") == ["corgi_A_00.png", "corgi_A_01.png"]
    assert subset_names(out, "val") == ["corgi_B_00.png"]
    assert subset_names(out, "test") == ["corgi_E_00.png", "corgi_E_01.png"]
    assert (out / "labels" / "test" / "corgi_E_00.txt").read_text(encoding="utf-8")

    convert(train_dir, tmp_path / "random", [labels], val=0.34, test_labels=[evals], test_image_dir=test_dir)
    assert len(subset_names(tmp_path / "random", "train")) + len(subset_names(tmp_path / "random", "val")) == 3


def test_no_test_split_without_test_labels(tmp_path):
    labels = scene_labels(["corgi_A_00.png", "corgi_B_00.png"])
    touch_images(tmp_path, labels)
    data = yaml.safe_load(convert(tmp_path, tmp_path / "out", [labels]).read_text(encoding="utf-8"))
    assert "test" not in data and not (tmp_path / "out" / "images" / "test").exists()
