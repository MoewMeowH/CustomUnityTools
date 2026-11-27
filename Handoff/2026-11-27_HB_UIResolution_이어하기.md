# HB_UIResolution — 이어하기 정리 (2026-11-27, 회사 PC → 집)

UI 해상도 대응 스샷 툴. 정한 세로 화면(폰 · 태블릿 · 폴더블)마다 UI를 열어 스크린샷 · 레이아웃 JSON · 자동 힌트를 남기고, 사람이 보고 문제를 찾는다.
이 파일은 집에서 이어 가기 위한 요약이다. 상세 기록(계획서 · 작업 로그 · preflight 산출물)은 회사 PC `docs/`(git 밖)에 있다 — 아래에 필요한 내용을 다 옮겼다.

---

## 1. 지금 상태

| 항목 | 상태 |
|---|---|
| 패키지 | `Assets/Tools/HB_UIResolution` **0.2.0** 커밋 — 1단계(Game 뷰 해상도 전환) + **2a(찍기)** |
| 2b (보기: 뷰어 · 확인 상태 · 지난 OK 비교 · HTML 내보내기) | 시작 전 |
| 검증 | 6000.3.28f1: EditMode 20/20(Explicit 포함), Play 실행 여러 번(Simulator · Game 뷰 · 중지 → 이어 하기). 7000.0.0a8 배치: 19/20 — 실패 1은 `[Explicit] SetThenEnd_…`가 배치에 Game 뷰 창이 없어 생긴 환경 차이(6.3 GUI에서는 통과) |
| 리뷰 | `/preflight`(P0~P5, 외부 모델 검토 · 판정) → 지적 반영 → `/self-review sub`(12 지적 중 11 반영 · 1 기각) |
| 회사 쪽 | 훅 구현 전. **회사 ReleaseAll(모두 닫기)도 아직 구현 전** — `ResetToBaseState` 실제 동작 모름 |

## 2. 정한 것 (사용자 결정)

- 대상 uGUI, 에디터 전용, **세로 전용** ("게임은 세로일거야 확정은 아닌대 세로 전용으로 갈거야.")
- 회사 CanvasScaler: Scale With Screen Size 720×1280, Match 0 → 폭이 늘 720 단위라 **캔버스 높이(= 720 × 높이 ÷ 폭)가 프리셋을 가르는 값**. 기종 목록이 아니라 높이 계단 × safe area 모양으로 고른다.
  - 높이 계단 예: 1994(Z Fold2 커버) · 1600(20:9) · 1560(19.5:9) · 1280(16:9) · 1152(16:10) · 960(4:3) · 746(폴드 안쪽). 전환 쌍: 폴드 커버 ↔ 안쪽, 20:9 → 4:3.
  - iPadOS 27(SDK 27, 2027년 4월쯤 제출 필수 예정) iPad 창 리사이즈 대비: Game 뷰 **비율 훑기** 모드.
- 시작: **Play 뒤 일반 화면에서 [찍기]만**. 전용 씬 · CLI · batchmode는 범위 밖("시작 상태 만들기" 훅 자리만). 무인 = 자리 비우고 돌려 두기("식사시간에 처리해도 되니").
- 데이터 필요한 UI(약 5할)는 더미 대신 **개인 서버 + 운영툴로 채운 테스트 계정**. 툴은 대상별 "채울 데이터" 메모와 "데이터 없음" 표시만.
- 자동 힌트: TMP 넘침 · 말줄임 · 자동 크기 최소 / 화면 밖 / safe area 침범(버튼 · 글자만) / ① vs ② 차이 + 무시 규칙. 터치 영역 · 겹침 · 마스크 잘림 · 모델 분류는 나중.
- 회사 UI 코드는 `Assembly-CSharp`, 훅은 `Assembly-CSharp-Editor`. Unity 지금 6.3, 다음 6.7 예상(7.0 가능).
- 오픈 연출 · 비동기 로딩은 "거의 없음" → 준비 확인 훅은 선택(기본 = 바로 준비됨).
- **Simulator가 실패하면 Game 뷰로 넘어가지 않고 중단** ("중단이 맞는듯"). 비율 훑기는 Game 뷰 전용(safe area '모름').
- 결과는 실행별 폴더에 쌓기만, 기준선 · 확인 상태는 2b. 언어별 프리셋 선택. 마스크 · 스크롤 밖 요소는 힌트에서 뺌.
- 0.x 동안 훅 · 결과 JSON 형식은 바꿔도 됨. 기기 `.device`는 회사 프로젝트 폴더에 둠(패키지엔 예시 1개).

## 3. 구조 (패키지)

| 부분 | 파일 | 요점 |
|---|---|---|
| 회사 훅 | `Editor/Hooks/IUIResolutionHook.cs` | 필수 `GetTargets` · `TryOpen` · `Close` · `ResetToBaseState`, 선택 `IsReady` · `IsSessionHealthy` · 언어 3종 · `ResolveElementKey` · `CollectOpenRoots`. 자리만: `IUIResolutionStartStateHook` · `IUIResolutionSafeAreaHook` |
| 프로필 | `Editor/Profile/UIResolutionProfile.cs` | 프리셋(.device + 화면 번호 / Game 뷰 크기) · 전환 쌍 · 언어별 계획 · 비율 훑기 · 무시 규칙 · 대기 시간 |
| 드라이버 | `Editor/Drivers/*`, `Editor/Simulator/*`, `Editor/GameViewResolution.cs` | Simulator(기본, 기기는 에셋 경로로 찾음) / Game 뷰(해상도만). internal API는 `DeviceSimulatorBridge` · `GameViewResolution` 두 곳에만. `.device`는 `DeviceFile`이 JSON으로 직접 읽음 |
| 러너 | `Editor/Runner/CaptureRunner.cs`, `CapturePlan.cs` | 언어 → 화면 → UI 순서. 화면 기대값 일치 + settleFrames 렌더 프레임 유지 → 열기 → 준비 → 프레임 끝에서 레이아웃 수집 + 같은 프레임 캡처. 항목 실패는 기록 후 ResetToBaseState, 복구 실패 · 화면 불일치 · 세션 끊김 · 프레임/저장 정체면 중단. 이어 하기 |
| 캡처 호스트 | `CaptureHost/` (`UNITY_EDITOR` 제약 Runtime asm) | Editor asm MonoBehaviour는 Play 중 AddComponent가 null이라(실측) 분리 |
| 저장 | `Editor/Results/*` | 쓰기 스레드 하나: PNG 인코딩 → PNG · JSON .tmp 쓰기 → 바꿔 넣기 → checkpoint.jsonl. manifest에 `writeFailures` · `screenshotFolder` |
| 힌트 | `Editor/Layout/*` | 캔버스 모드별 화면 좌표, 마스크 · 스크롤 클리핑, 키 = 훅 키 또는 계층 경로(같은 이름 형제만 `[i]`) |
| 창 | `Tools/HB/UI Resolution` | 프로필 · 훅 · 드라이버 · 스크린샷 폴더(EditorPrefs) · 찍기 / 이어 하기 / 중지 |
| 샘플 | `Samples~/ExampleHook` | 코드로 캔버스를 만드는 예시 훅 + 예시 폴더블 `.device`(커버 1080×2424 · 안쪽 2076×2152, Android 폴더블 에뮬레이터 값) |

## 4. 실측으로 확인한 것 (6000.3.28f1)

- Play 중 `SwapMainWindow`(Game 뷰 ↔ Simulator) · `deviceIndex` · `ChangeScreen` 모두 동작. **safe area는 바로, Screen 크기 · CanvasScaler 배율은 +2 렌더 프레임** → 러너는 "기대값과 같고 그대로 유지"를 기다림.
- `SimulatorWindow.main`은 인스턴스 속성. `DeviceSimulatorMain.m_ScreenIndex`는 `ChangeScreen`으로 안 바뀜 → 화면 번호는 `ScreenSimulation.m_Screen`이 기기 정의의 몇 번째인지로 읽음.
- 커스텀 `.device`는 내장 기기 11개와 이름순으로 섞여 순번이 바뀜 → 에셋 경로 · GUID로 식별. `.device` 수정 뒤 `AssetDatabase.Refresh()`면 새 값.
- 프레임 끝 캡처: Overlay UI · 배경 포함, PNG 크기 = 화면 크기, PNG의 프레임 번호 = 기록 프레임.
- `Time.timeScale = 0`이어도 프레임 진행 · 캡처 정상. **Windows 화면 잠금 중에도 캡처 계속됨**(잠금 약 96초 동안 34장 정상).
- `ImageConversion.EncodeArrayToPNG`는 작업 스레드에서 동작(2076×2152 약 100ms).
- TMP `Ellipsis`: `isTextOverflowing=false`, `isTextTruncated=true`.
- `RectMask2D` 밖이면 `maskable=false` 그래픽도 cull되어 그려지지 않음(캡처 확인).
- 회사식 SafeArea(열 때 한 번만 `Screen.safeArea` 적용)는 ② 열고 바꾸기에서 `resize_diff`로 드러남(예시 26.7px).
- Simulator 기대값(.device 원본)과 실제 Screen · safeArea는 navigationBarHeight가 있는 기기에서도 같았음.

## 5. 남은 일 (추천 순)

1. **2b 설계 논의** — 뷰어(축 바꿔 보기 · 미확인만 · OK/문제 표시), 확인 상태 · 무시 규칙 커밋 형식, 지난 OK와 비교(레이아웃 같으면 OK 유지, 새 힌트만 미확인), HTML 내보내기(기본 "문제"만, 아트 공유용). 결과 JSON `schemaVersion` 1 · `baselineCompare` · `writeFailures`를 읽는 쪽.
2. **회사 적용** — 회사 Editor 폴더에 훅 구현(EUIID → TryOpen, ReleaseAll → ResetToBaseState, 언어), `.device` 준비, 프로필 작성, 실제 UI로 한 번 찍기. ReleaseAll이 없으면 항목 실패 하나에 실행이 멈춘다는 점 주의.
3. 실측 남음: Player 빌드에서 CaptureHost 빠지는지, 가로가 기본인 `.device`, 최대 해상도 다수 · 느린 공유 폴더 부하, Play 뷰 탭이 가려졌을 때, 6.7 · 7.0 동작.
4. 보류한 성능 · 소소한 것: 경로 키 형제 조회 O(E²) · 클립 재계산, 무시 규칙 반복 검사, 캡처 버퍼 재사용, 실행 중 기기 목록 변경 시 캐시 인덱스, 중단 경로에서 실패 기록 유실.
5. 기기 데이터: 실기기(회사 폰 · Samsung Remote Test Lab)에서 adb `dumpsys display` 값 ↔ Unity `Screen.safeArea` 대조, 회사 맥에서 Xcode 시뮬레이터(iPhone Duo 포함) 측정.

## 6. 참고 · 주의

- 이 저장소를 에디터로 열면 HB_Cheat 마이그레이션이 한 번 돌아 `ProjectSettings.asset` Standalone define에서 `DEV_CHEAT`를 지우고 `ProjectSettings/HB_Cheat.DefineMerged.txt`를 만든다 (회사 PC에서는 이번 작업과 무관해 되돌림).
- `/unity-test`의 배치 전용 프로젝트(`F:\AI\Unity_AITest`)는 집 PC에만 있다. 회사 PC에서는 이 저장소 7.0a8 배치와 실측 프로젝트(6.3)로 확인했다.
- 집 PC의 이 작업 계획서 · 작업 로그(ui-resolution-gameview)는 11-26 기준이다. 11-27 결정(위 2절)과 2a 경과(이 파일)를 거기에 이어 적으면 된다.
- 외부 검토 기록(대시보드 runId): P1 `1018e69e8f` · P2 `4202157d84` · P3 `590ecdb11c` · P5a `9620bb5a67` · P5b `192ef9bff1` · self-review `686c17a8bf`.
