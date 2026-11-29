# 세그멘테이션 모델 및 학습 파이프라인

- 라벨 → YOLO 데이터셋 변환, 학습, ONNX 내보내기 (구축 루프 ②·③·출력)
- `convert.py`: 라벨(`schemas/label.schema.json`)을 Ultralytics YOLO 세그멘테이션 데이터셋으로 변환, 학습·검증 분할
- `train.py`: 설정 파일로 학습 후 ONNX 내보내기
- `configs/`: 모델별 학습 설정. 기본 `yolo11n-seg`, 비교용 `yolo26n-seg`
  - 공통 입력 크기 1280, batch 8. 얇은 UI(체력바·HUD)가 줄어든 입력에서 남도록 함. batch는 GPU 8GB 기준
  - `export`: ONNX 내보내기 인자. `yolo26n-seg`는 NMS 없는 출력 헤드(`nms: false`)
  - 모델 비교는 같은 data.yaml로 설정 파일만 바꿔 학습
- 설치: [환경 세팅](../README.md#환경-세팅-방법) 후 torch를 실행 환경(CPU·GPU)에 맞게 설치하고 `pip install -r training/requirements.txt`
- 실행
  - 변환: `python -m game_qa.training.convert <이미지 폴더> <출력 폴더> <라벨.json ...> [--val 0.2] [--seed 0]`
    - 검증 분할을 따로 둔 경우(평가 장면 분리): `--val-labels <라벨.json ...> --val-images <이미지 폴더>`. 무작위 분할 대신 사용
    - `data.yaml`의 경로는 절대 경로라 학습할 환경에서 변환
  - 학습: `python -m game_qa.training.train <설정.yaml> <data.yaml> <출력 폴더> [인자=값 ...]`
  - 출력: `<출력 폴더>/<설정 이름>/weights/best.pt`, `best.onnx` (레포에 커밋하지 않음)
- 테스트: `pytest training`
  - 학습 테스트는 ultralytics가 설치된 경우만 실행 (사전학습 가중치 내려받음)
