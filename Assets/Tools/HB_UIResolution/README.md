# HB_UIResolution

uGUI가 여러 세로 화면(폰 · 태블릿 · 폴더블)에서 제대로 나오는지 사람이 눈으로 확인하도록 돕는 에디터 도구입니다. Unity 6.3 이상, 에디터 전용.

Play 모드에서 게임에 들어간 뒤 [찍기]를 누르면, 정해 둔 화면마다 UI를 하나씩 열고 스크린샷 · 레이아웃 JSON · 자동 힌트를 남깁니다.
결과는 뷰어 창에서 격자로 보고 항목마다 OK · 문제 · 메모를 남기며(git에 커밋하는 확인 상태), 문제만 골라 HTML로 내보내 공유합니다.

---

## 설치

```text
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_UIResolution
```

## 쓰는 법

1. **훅 구현** — 프로젝트 Editor 폴더(Assembly-CSharp-Editor)에 `IUIResolutionHook`을 구현합니다. 예시는 Package Manager의 Samples → *Example Hook*.
   - 필수: `GetTargets` (찍을 UI 목록) · `TryOpen` · `Close` · `ResetToBaseState` (모두 닫고 기본 화면으로 — 예: UI 매니저의 모두 닫기)
   - 선택: `IsReady` (오픈 연출 · 늦은 로딩) · `IsSessionHealthy` · 언어 (`GetLocales` · `GetCurrentLocale` · `TrySetLocale`) · `ResolveElementKey` (목록 항목의 안정 키) · `CollectOpenRoots`
   - 데이터가 없어 빈 화면이면 `UiOpenResult.NoData(...)`를 돌려주세요 — 캡처하지 않고 "데이터 없음"으로 남습니다.
2. **기기 데이터** — 찍을 기기의 `.device` 파일을 프로젝트 Assets 아래에 둡니다 (Device Simulator 형식, 폴더블은 화면 2개). 예시 하나(`HB Sample Foldable.device` — Android 폴더블 에뮬레이터 값)가 같은 Sample에 들어 있습니다. 실제 기종 값은 Unity `com.unity.device-simulator.devices` 패키지나 adb(`dumpsys display`)로 만듭니다.
3. **프로필** — *Create → HB → UI Resolution Profile*. 프리셋(기기 + 화면 번호, 또는 Game 뷰 크기) · 전환 쌍(폴더블 커버 → 안쪽 등) · 언어별로 찍을 프리셋 · 무시 규칙 · 결과 폴더.
4. **찍기** — *Tools → HB → UI Resolution*. Play 모드에서 실제 계정 상태로 들어간 뒤 프로필 · 훅 · 드라이버를 고르고 [찍기].
5. **보기** — *Tools → HB → UI Resolution Viewer* (또는 찍기 창의 [결과 보기]). 편집 모드에서도 됩니다. 아래 "결과 보기".

### 드라이버

| 드라이버 | 화면 | safe area 검사 |
|---|---|---|
| Device Simulator (기본) | `.device` 기기 · 화면을 Play 중에 바꿈 | 기기 값으로 검사 |
| Game 뷰 | Game 뷰 사이즈만 바꿈 | 모름 |
| Game 뷰 비율 훑기 | 프로필의 `ratioSweepSizes` (iPad 창 리사이즈 대비) | 모름 |

실행 중 드라이버는 바뀌지 않습니다. 화면이 기대값과 맞지 않으면 그 실행을 멈춥니다.

### 찍는 방식

- **① 바꾸고 열기** — 화면을 바꾼 뒤 UI를 엽니다.
- **② 열고 바꾸기** — A 화면에서 UI를 연 채로 B 화면으로 바꿉니다 (폴더블 펼치기 · 접기). 같은 실행의 ①(B 화면)과 레이아웃이 다르면 `resize_diff` 힌트를 답니다 — UI를 다시 열지 않아 "열 때만 safe area 적용" 같은 문제가 드러납니다.

### 결과

```
<결과 폴더>/<실행 id>/manifest.json      실행 정보 · 상태 · 되돌리기 경고
                     /checkpoint.jsonl   검증까지 끝난 항목 (이어 하기 기준)
                     /items/*.json       항목별 결과: 화면 · safe area · 요소 화면 좌표 · 힌트
<스크린샷 폴더>/<실행 id>/*.png           (비우면 결과 폴더 안 screenshots/)
```

- 힌트: `off_screen` · `safe_area` (버튼 · 글자만) · `tmp_overflow` · `tmp_truncated` (말줄임) · `tmp_min_autosize` · `resize_diff`. 판정이 아니라 볼 곳 표시입니다. 마스크 · 스크롤 밖으로 다 가려진 요소는 빠집니다.
- 프로필 무시 규칙에 걸린 힌트는 `ignored`로 표시만 됩니다.
- 실행은 결과 폴더에 쌓이기만 합니다. 지난 확인과의 비교는 뷰어가 항목 키로 합니다 (아래).

### 자리 비우고 돌리기

- UI 하나가 열기 · 준비 · 캡처에서 실패하면 그 항목만 실패로 적고 `ResetToBaseState` 뒤 계속합니다. 되돌리지 못하면 멈춥니다.
- 멈춘 실행은 [이어 하기…]로 실행 폴더를 고르면, 완료 기록 · 결과 JSON · PNG(크기)가 맞는 항목은 건너뛰고 나머지를 찍습니다. 프리셋 · 기기 정의 · 열기 순서 · 훅이 바뀐 항목, 실패 항목, 기준 ①을 다시 찍은 ②는 다시 찍습니다. 드라이버나 훅이 다른 실행은 이어 할 수 없습니다.
- 저장(공유 폴더 등)이 `writeStallSeconds`(기본 120초) 동안 진척이 없으면 멈춥니다. 저장이 끝나지 않은 채 멈췄으면 그 저장이 끝날 때까지 같은 폴더로 다시 시작할 수 없습니다.
- 실행 중에는 `Application.runInBackground`를 켭니다 (끝나면 되돌림). Windows 화면 잠금 중에도 캡처가 이어지는 것을 6000.3에서 확인했습니다.

## 결과 보기

- 격자: 행 = UI(언어 · ①② 전체를 보면 그것도 행에 붙음), 열 = 화면(②는 `원본→대상`). [축 뒤집기]로 바꿉니다. 거르기: 미확인 · 문제 · 힌트 있음 · 내용만 바뀜.
- 칸을 누르면 오른쪽에 큰 그림(빨강 = 무시되지 않은 힌트 요소, 파랑 = safe area, ②는 기준 ①과 나란히) · 힌트 · 메모 · [OK] · [문제] · [미확인으로]. 키: ←/→ 다음 칸, O · P · U.
- **확인 상태** — `<reviewFolder>/<UI id>.json` (프로필, 기본 프로젝트 루트 `UIResolutionReview/`). UI마다 파일 하나라 여럿이 다른 UI를 확인해도 충돌이 적습니다. 저장할 때 디스크 내용을 다시 읽어 합치므로, 창을 연 사이 받은(pull) 다른 항목을 덮지 않습니다. 확인한 사람은 git `user.name`입니다. **git에 커밋하세요.**
- **지난 확인 이어받기** — 항목 키(모드 · 언어 · UI · 화면)가 같은 결과는 실행이 달라도 같은 항목입니다. 확인할 때의 레이아웃 지문(요소 사각형 1px 반올림 · 화면 · safe area · 기기 정의 · 무시되지 않은 힌트)이 지금과 같으면 상태를 이어받습니다.

  | 확인 기록 | 지문 | 보이는 상태 |
  |---|---|---|
  | 없음 | — | 미확인 |
  | OK | 같음 | OK (PNG가 다르면 "내용만 바뀜") |
  | 문제 | 같음 | 문제 (메모 유지) |
  | OK · 문제 | 다름 | 미확인 (지난번 OK · 지난번 문제) |

  요소 키가 계층 경로 기반이면 계층을 바꿨을 때 지문이 바뀌어 미확인이 됩니다 (의도된 동작 — 목록 항목은 훅 `ResolveElementKey`로 안정 키를 주세요).
  - 한계: 좌표가 반 픽셀(x.5) 경계에 걸린 요소는 다른 PC · CPU · Unity 패치에서 반올림이 갈려 레이아웃이 같아도 미확인이 될 수 있습니다.
  - 한계: FPS 표시 · 시계처럼 매 프레임 바뀌는 화면이 찍히면 PNG가 늘 달라 모든 칸에 "내용만 바뀜"이 붙습니다 (훅에서 찍기 전에 끄세요).
- **무시 규칙** — 힌트 옆 [무시]는 프로필 `ignoreRules`에 (UI · 요소 · 종류 · 이유)를 넣고 저장합니다 (같은 규칙이 있으면 넣지 않음). 무시 규칙은 찍을 때가 아니라 **볼 때 지금 프로필로 다시 적용**하므로 다시 찍을 필요가 없습니다. 규칙은 그 UI의 모든 화면에 걸리므로, 넣기 전에 확인이 살아 있던(OK · 문제) 같은 UI 항목은 모두 확인을 이어받게 기록을 갱신합니다. Inspector에서 규칙을 지우는 등 다른 길로 바꾸면 해당 항목이 미확인이 될 수 있습니다. Undo로 [무시]를 되돌려도 확인 파일은 그대로입니다.
- **메모** — 칸을 바꿔도 저장하지 않은 메모는 창이 열려 있는 동안 남습니다. 확인이 살아 있는 항목은 [메모 저장]으로 상태 · 확인자 · 시각을 그대로 두고 메모만 바꿉니다.
- **HTML 내보내기** — 고른 폴더에 `index.html` + `img/`(PNG 사본). 범위는 문제만(기본) · 문제 + 미확인 · 전체 (확인 대상 — 데이터 없음 · 실패는 빠짐). 스크립트 · 외부 파일 없이 열리는 한 장입니다. 같은 폴더에 다시 내보내면 예전 `img/` 파일은 지우지 않습니다.
- "데이터 없음"(채울 데이터 메모와 함께) · "실패"(단계 · 메시지)는 확인 대상이 아니고 오른쪽 아래에 따로 모입니다.

## 주의

- **Unity internal API를 씁니다** (Game 뷰 사이즈, Device Simulator). Unity 버전을 올린 뒤 EditMode 테스트 `ReflectionTargets_AllFound` 두 개를 돌려 보세요.
- **Game 뷰 사이즈 목록은 사용자 전역 파일입니다** (`%APPDATA%/Unity/Editor-5.x/Preferences/GameViewSizes.asset`). `HB_UIResolution` 슬롯 하나만 쓰고 끝날 때 지웁니다. 남았으면 창의 [Game 뷰 사이즈 정리].
- Play 종료 · 스크립트 다시 로드 · 에디터 종료로 멈추면 화면 · 언어를 되돌리고 멈춥니다. 다시 로드 뒤 자동으로 이어 하지 않습니다.
- `HB.UIResolution.CaptureHost` 어셈블리는 프레임 끝 캡처용입니다 (`UNITY_EDITOR` 제약 — 빌드에 들어가지 않음).

## 테스트

| 테스트 | 평소 실행 | 내용 |
|---|---|---|
| `GameViewResolutionTests.ReflectionTargets_AllFound` · `DeviceSimulatorBridgeTests.ReflectionTargets_AllFound` | 예 | internal 멤버가 모두 찾아지는지 |
| `CapturePlanTests` · `HintEvaluatorTests` · `ResultWriterTests` | 예 | 계획 순서 · 키 · 입력 해시, 힌트 계산, 저장 · 이어 하기 검증 |
| `ReviewLogicTests` · `ReviewStoreTests` · `HtmlExporterTests` | 예 | 레이아웃 지문 · 실효 상태, 확인 파일 저장 · 합치기, HTML 범위 · 이스케이프 |
| `SetThenEnd_RestoresSelectionAndRemovesSlot` | 아니요 (`[Explicit]`) | Game 뷰 전환 뒤 원래 사이즈 · 슬롯 목록으로 돌아오는지 (전역 사이즈 파일을 잠깐 바꿈) |
