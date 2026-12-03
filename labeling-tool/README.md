# AI 라벨링 도구

- `labeling_guide_v0.md`: 클래스 목록, 라벨링 가이드
- 초기 라벨링: 자체 도구 전까지 Label Studio 사용
  - `from_label_studio.py`: Label Studio JSON 내보내기를 라벨 파일(`schemas/label.schema.json`)로 변환
  - 설치: [환경 세팅](../README.md#환경-세팅-방법) 후 `pip install label-studio`, `pip install -r labeling-tool/requirements.txt`
  - 실행: `label-studio start` 후 브라우저에서 프로젝트 생성
    - 라벨링 설정: `python -m game_qa.labeling_tool.from_label_studio --config` 출력을 붙여넣기
    - 이미지 가져오기, 라벨링 후 JSON 형식으로 내보내기
  - 영역: polygon
    - 겹치는 영역(가이드 2-3)은 안쪽부터 그림. 기존 영역 안을 클릭하면 그 영역이 선택됨
  - 관계: 주체 영역 → 대상 영역 방향으로 연결
    - represents, attachedTo: 가이드 6장
    - sameInstance: 떨어진 조각을 한 인스턴스로 (가이드 2-2)
    - 관계 종류는 고르지 않아도 됨 (주체·대상 클래스로 정해짐)
  - 변환: `python -m game_qa.labeling_tool.from_label_studio <내보낸 JSON> <출력 라벨.json>`
- 엔진 추출: 엔진 접근이 가능한 게임은 Unity 에디터에서 라벨 추출 (결정기록 2026-11-26)
  - `unity/Editor/`: 추출 스크립트. 게임 프로젝트의 `Assets/` 아래에 복사
    - `GameQaCapture.cs`: 한 프레임 안에서 원본 화면, 월드 인스턴스 ID 렌더, 화면 UI 단위 마스크, 관계 출력
    - `CorgiMapping.cs`: Corgi Engine 매핑 (`IMapping` 구현). 다른 게임은 매핑만 새로 작성
    - `CorgiBatch.cs`: 일괄 추출
    - `CorgiInject.cs`: 버그 주입
    - `GameKitMapping.cs`, `GameKitBatch.cs`, `GameKitInject.cs`: Unity 2D Game Kit 매핑·일괄 추출·버그 주입
  - 실행 (플레이 모드)
    - 한 프레임: 메뉴 GameQA > 현재 프레임 추출, 또는 `GameQa.Extract.CorgiCapture.Run(<출력 폴더>)`
    - 일괄: `GameQa.Extract.CorgiBatch.StartFromConfig(<장면 목록 파일>, <train 또는 eval>, <출력 루트>)`. 장면 목록 파일은 [data/screens/corgi_engine.json](../data/screens/corgi_engine.json). 진행 상황 `CorgiBatch.Status`
      - 장면을 차례로 불러와 레벨 경계 안 무작위 지점에서 아래로 찾은 바닥 위에 플레이어를 세운 뒤 추출
      - 정상 화면만: 착지·생존·고체 지형과 비겹침, 화면 전체 효과(페이드, 피격 섬광) 없음일 때만 추출. 결과와 건너뛴 이유는 `<출력 루트>/batch.json`
      - 장면에서 오류가 나거나 다른 장면으로 전환되면 그 장면만 건너뜀. 목숨 제한은 실행 중 끔 (사망이 게임 오버 장면으로 이어지지 않게)
      - 체력바가 없는 적에 `MMHealthBar`를 캐릭터 그림 바로 위에 실행 중 부착 (씬 파일은 그대로)
      - 추출 폴더 이름: `<게임>_<장면>_<번호>`
    - 버그 주입: `StartFromConfig(<장면 목록 파일>, eval, <출력 루트>, true)`. 정상 프레임마다 주입 가능한 규칙별로 추출 폴더 `<정상 폴더 이름>_<규칙 ID>`를 추가
      - 실행 중 오브젝트를 옮겨 위반을 만들고 같은 프레임 안에서 추출한 뒤 원래 위치로 되돌림 (씬 파일은 그대로)
      - 이동량은 규칙 임계값 초안을 넉넉히 넘도록. 주입 하나 = 위반 하나
      - 정답: 추출 폴더의 `truth.json`. 위반 규칙과 대상(클래스, 엔진 오브젝트 경로·인스턴스 id)

        | 규칙 | 주입 |
        |---|---|
        | R-001 | 체력바를 모든 개체에서 정규화 거리 3 이상인 화면 위치로 이동 |
        | R-002 | 체력바를 캐릭터 높이만큼 더 위로 이동 |
        | R-005 | 아이템을 아래 고체 지형 안으로 높이의 70% 내림 (양옆·가운데가 고체 지형인 곳만) |
        | R-009 | HUD 요소 하나를 다른 HUD 요소와 작은 쪽 너비의 절반만큼 겹치게 이동 (다른 HUD와는 겹치지 않음) |
        | R-010 | 화면 가장자리에 가장 가까운 텍스트를 그 가장자리 밖으로 절반 이동 |

      - 주입하지 않음: R-004(Corgi는 지형이 캐릭터 앞에 그려져 파묻힌 부분이 가려짐, P-03 불성립), R-003(체력바 추가 매핑 필요), R-006·R-008(평가 장면에 바닥 고정 오브젝트·장비 없음)
  - Game Kit 실행 (플레이 모드): 한 프레임 `GameQa.Extract.GameKitCapture.Run(<출력 폴더>)`, 일괄·버그 주입 `GameQa.Extract.GameKitBatch.StartFromConfig(<장면 목록 파일>, <출력 루트>, true)`. 장면 목록 파일은 [data/screens/gamekit_engine.json](../data/screens/gamekit_engine.json) (평가 분할만)
    - Corgi 일괄 추출과 같은 정상 화면 조건. 레벨 범위는 플레이어가 서는 충돌체 전체의 경계. 장면 전환 지점 안에는 배치하지 않음, 배치 중 플레이어 무적. 외곽선 합성 충돌체는 안쪽이 비어 있어 배치·겹침 확인 동안 다각형으로 바꿔 판정
    - 주입: R-004(캐릭터를 아래 고체 지형 안으로 높이의 40% 내림, 적 먼저), R-005, R-009, R-010 (Corgi 표와 같은 이동량). 바닥은 평평하고 내린 깊이보다 두꺼운 곳만
    - 주입하지 않음: R-001~R-003(월드 체력바 없음), R-006·R-008(매핑 없음)
  - 조립: `python -m game_qa.labeling_tool.from_engine <출력 라벨.json> <이미지 폴더> <추출 폴더 또는 일괄 출력 루트 ...> [--truths <정답 폴더>]`
    - `--truths`: 이미지마다 판정 리포트 형식의 정답 (대상 id는 라벨 인스턴스 id, `oracle/evaluate.py` 입력). 정답 대상이 라벨에 없는 폴더는 제외
    - 이미지는 `<추출 폴더 이름>.png`로 복사, 라벨은 파일 하나
    - 매핑되지 않은 화면 UI가 있는 폴더는 제외 (보이는 UI가 라벨에서 빠지므로)
  - 추출 폴더
    - `frame.png`: 원본 화면 (학습 입력)
    - `ids_world.png`: 월드 인스턴스 ID 색. 그리기 순서 그대로라 가려진 부분은 칠해지지 않음 (가이드 2-1)
    - `ui_<n>.png`, `ui_occluder.png`: 화면 UI 단위 마스크(다른 UI에 가려진 부분 포함, 가이드 2-3), 화면 UI 전체
    - `meta.json`: 인스턴스(id, ID 색, 클래스, 엔진 오브젝트 경로·인스턴스 id), UI 단위, 관계, 매핑되지 않은 화면 UI(`unmapped`)
    - `truth.json`: 버그 주입 정답 (주입 프레임만)
  - ID 렌더: 알파 0.5 미만은 버리고 단색. 색 효과(이미지 효과, 매핑의 `ColorEffects`)·MSAA·HDR은 끔. 투영·위치를 바꾸는 카메라 컴포넌트(픽셀 퍼펙트, 카메라 제어)는 원본과 같도록 켜 둠. ID 색의 B 채널은 검사값이라 섞인 픽셀은 meta에 없는 색이 되어 배경 처리
    - 칠하지 않는 렌더러는 배경 색으로 그려 뒤를 가림. 뒤가 비치는 효과(매핑의 `SeeThrough`)는 그리지 않음
  - Corgi 매핑 (가이드 기준)

    | 클래스 | 엔진 기준 |
    |---|---|
    | Character | `Character` |
    | Equipment | 소유자(`Weapon.Owner`) 계층 안에 있는 `Weapon` (캐릭터보다 우선). 소유자와 떨어진 무기(포탑 등)는 아님 |
    | LooseObject | `PickableItem`, `ItemPicker` |
    | Terrain | 렌더러 또는 부모의 콜라이더가 플레이어 `CorgiController.PlatformMask` 레이어. 트리거는 `Physics2D.queriesHitTriggers`일 때 포함 (컨트롤러가 레이캐스트로 충돌 판정). 계단 포함 |
    | Platform | 위 중 일방 통과 마스크(OneWay, MovingOneWay, MidHeightOneWay) 레이어 |
    | HealthBar | `MMHealthBar`가 만든 체력바 |
    | HUDElement | `MMProgressBar`, `InventoryDisplay`, `HeartsGUI` 단위. 기능 컴포넌트가 없는 묶음은 자기·상위 오브젝트 이름으로 지정 (데모: 아바타, 점수) |
    | UIPanel | 알림 팝업(`MMAchievementDisplayItem`) 상자 전체 |
    | TextLabel | 화면 UI의 `Text` 컴포넌트 하나. 월드 공간 캔버스의 글자(데모 설명 글)는 화면 고정이 아니라 칠하지 않음 |
    | 칠하지 않음 | 라인 렌더러, 조준 표시(`WeaponAim` 레티클), 그 외 렌더러 (배경, 장식, 사다리, 물, 가시 등) |
    | 칠하지 않고 가리지도 않음 | 파티클·트레일 렌더러, 시야 원뿔(`MMConeOfVision2D`) (반투명 효과) |

    - 관계: attachedTo는 들고 있는 `Weapon`과 `Owner`, represents는 `MMHealthBar`가 붙은 `Character`
    - 색 효과: Post Processing의 `PostProcessLayer`
  - 한계
    - 무기 그림이 캐릭터 스프라이트에 합쳐진 경우(Retro 데모 적의 총) Equipment로 분리 불가
    - 캐릭터 아래의 공격 이펙트 스프라이트(예: 칼 궤적)는 보이는 순간 Character로 칠해짐
    - GroundedObject, ForegroundDecoration은 매핑 없음. UIPanel은 알림 팝업만
    - 콜라이더 없는 장식 그림은 겉모습이 아이템·발판이어도 칠하지 않음 (엔진 기준)
    - 부착한 체력바 위치는 부착 시점 그림 기준 고정. 여러 부위가 각자 `Character`인 적(RetroAI 보스)은 부위마다 체력바가 붙고 움직이는 부위와 겹칠 수 있음
  - Game Kit 매핑 (가이드 기준)

    | 클래스 | 엔진 기준 |
    |---|---|
    | Character | `PlayerCharacter`, `EnemyBehaviour` |
    | LooseObject | `HealthPickup`, `InventoryItem`, `WeaponPickup`, `Bullet` |
    | Terrain | 렌더러 또는 부모의 콜라이더가 플레이어 `CharacterController2D.groundedLayerMask` 레이어 (트리거 제외). 이동 발판, 밀 수 있는 상자, 부서지는 기둥 포함. 고체 충돌체 밖 픽셀은 배경 (같은 타일맵의 충돌 없는 배경 타일, 충돌체보다 큰 그림) |
    | Platform | 위 중 일방 통과 이펙터(`PlatformEffector2D.useOneWay`)를 쓰는 콜라이더 |
    | HUDElement | `HealthUI`, `KeyUI` 단위. 그 밖의 화면 UI는 `Slider` 하나 단위 (보스 체력·보호막 막대) |
    | UIPanel | 대화창(`DialogueCanvasController`) 상자 전체 |
    | TextLabel | 화면 UI의 `Text`, `TMP_Text` 하나 |
    | 칠하지 않음 | 라인 렌더러, 그 외 렌더러 (배경, 장식, 물 등) |
    | 칠하지 않고 가리지도 않음 | 파티클·트레일 렌더러 |

    - URP 대응 (`GameKitCapture`): 화면 UI는 오버레이 캔버스라 추출 동안만 UI 카메라로 그림. ID 렌더 동안 카메라 후처리 끔 (볼륨이 없어도 기본 볼륨 프로필 적용). 원본 화면은 캔버스를 월드 카메라 앞 맨 위 정렬 레이어에 두고 다시 그림
    - 한계: 월드 체력바 없음. GroundedObject·ForegroundDecoration·Equipment 매핑 없음. 원본 화면의 UI에도 월드 카메라 후처리가 적용됨
- 테스트: `pytest labeling-tool`
