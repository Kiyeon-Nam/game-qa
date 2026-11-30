# 화면 수집 목록

- 저장 위치: 비공개 드라이브 폴더 `screens/<게임>/`. 링크는 노션 팀 페이지
  - 유료 에셋(Corgi Engine) 화면이라 레포에 커밋하지 않음
- 형식: PNG, 1920×1080
- 파일 이름: `<게임>_<장면>_<번호>.png`
- 수집 방법 (Corgi): 데모 씬 플레이 모드, Game 뷰 1920×1080 고정, FPS 표시 끔
  - 번호 00: 스폰 직후
  - 번호 01·02: 플레이어를 레벨 안의 다른 위치로 옮긴 뒤
  - 번호 hb: 체력바가 없는 적에 엔진 체력바(MMHealthBar)를 실행 중 부착. 씬 파일은 수정하지 않음

## Corgi Engine 데모

| 파일 | 장면 | 화면 요소 |
|---|---|---|
| corgi_HipsterLevel_00 | HipsterLevel | 타이틀 글자, 지형, 캐릭터 |
| corgi_HipsterLevel_01 | HipsterLevel | 파이프, 적, 지형 |
| corgi_HipsterLevel_02 | HipsterLevel | 계단 지형, 캐릭터 |
| corgi_Mesa1_00 | Mesa1 | 안내 표지판, 지형, HUD |
| corgi_Mesa1_01 | Mesa1 | 경사 발판, 캐릭터 |
| corgi_Mesa1_02 | Mesa1 | 적, 사다리, 발판 |
| corgi_Mountains_00 | Mountains | 로봇 적, 발판, HUD |
| corgi_Mountains_01 | Mountains | 코인, 발판, 상자 |
| corgi_Mountains_02 | Mountains | 경사 지형, 코인 |
| corgi_PixelLevel_00 | PixelLevel | 블록 지형, 코인, 적 |
| corgi_PixelLevel_01 | PixelLevel | 블록 지형, 코인 |
| corgi_PixelLevel_02 | PixelLevel | 블록 지형, 깃발, 코인 |
| corgi_RetroAI_00 | RetroAI | 지형, 적, 가시, HUD |
| corgi_RetroAI_01 | RetroAI | 전투(투사체), 발판, 적 |
| corgi_RetroAI_02 | RetroAI | 보스 로봇, 전투 이펙트 |
| corgi_RetroAdventure1_00 | RetroAdventure1 | 블록, 물, 사다리, HUD |
| corgi_RetroAdventure1_01 | RetroAdventure1 | 계단 블록, 사다리 |
| corgi_RetroAdventure1_02 | RetroAdventure1 | 물, 발판, 코인 |
| corgi_RetroForest_00 | RetroForest | 지형, 발판, 상자, 적, HUD·텍스트 |
| corgi_RetroForest_01 | RetroForest | 발판, 코인, 적 |
| corgi_RetroForest_02 | RetroForest | 지형, 적 |
| corgi_RetroForest_hb00 | RetroForest | 체력바 적, 캐릭터, 발판 |
| corgi_RetroForest_hb01 | RetroForest | 체력바 적, 발판, 코인 |
| corgi_RetroForest_hb02 | RetroForest | 체력바 적 4, 캐릭터, HUD·텍스트 |
| corgi_RetroMountains_00 | RetroMountains | 지형, 블록, 발판, HUD |
| corgi_RetroMountains_01 | RetroMountains | 선 지형, 캐릭터 |
| corgi_RetroVania_00 | RetroVania | 실내 지형, 사다리, 발판 |

## Corgi Engine 데모 (엔진 추출)

- 장면 목록·분할: [corgi_engine.json](corgi_engine.json). 추출 방법은 [labeling-tool](../../labeling-tool/README.md)
  - 대상: 2D 데모의 플레이 장면. 제외 장면과 이유는 `excluded`
  - 분할: 평가 장면은 학습 장면과 분리 (결정기록 2026-11-26)
    - 데모 폴더(그림 스타일)별로 장면의 약 20%(최소 1개)를 평가로, 장면이 하나뿐인 폴더는 학습으로. 무작위 선택(seed 0)
    - 같은 게임의 처음 보는 레벨에 대한 성능을 측정. 다른 게임에 대한 일반화는 신규 적용용 게임으로 별도 측정
    - 평가 장면은 최종 측정에만 사용. 모델 선택·학습 인자 결정에 쓰지 않음
  - 검증: `train` 중 학습 중 모델 선택용으로 떼는 장면 (`val`). 추출은 `train`에 포함
    - 학습 장면이 2개 이상인 데모 폴더마다 1개. 폴더 이름순으로 폴더 안 장면(이름순) 중 무작위 선택, 난수열 하나(seed 0)
- 저장 위치: 비공개 드라이브 폴더 `screens/corgi_engine/<분할>/` (이미지·라벨 모두 레포 밖)
- 파일 이름: `corgi_<장면>_<번호>.png`
