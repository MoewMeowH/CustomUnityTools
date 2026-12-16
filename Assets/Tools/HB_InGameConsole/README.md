# HB_InGameConsole & HLog

Unity 6.3 이상(6 / 7)을 지원하는 고성능 인게임 콘솔 및 에디터 로깅 / 디버깅 툴킷입니다.

| 할 수 있는 일 | 자세히 |
|---|---|
| 채널별 로그 (`HLog.Common.Log(...)`) | [빠른 시작](#빠른-시작) |
| 람다로 값 감시(Watch), 조건부 일시정지 · 리포트 | [실시간 변수 감시](#2-실시간-변수-감시-watch) |
| `USE_HLOG` 심볼 하나로 호출까지 제거 | [동작 조건](#동작-조건-use_hlog-심볼) |
| 에디터 콘솔 창 (다중 채널 필터, 여러 줄 선택 · 복사) | [에디터 창](#에디터-창) |
| 런타임 인게임 콘솔 (로그 · Watch · 설정 탭, FPS 위젯) | [인게임 콘솔 UI](#인게임-콘솔-ui) |

---

## 설치

Unity Package Manager에서 아래 Git URL을 입력하여 설치합니다.

```text
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_InGameConsole
```

설치하면 프로젝트에 `Assets/Scripts/LogChannels.cs`가 **한 번만** 자동 생성(Auto-Bootstrap)되어 바로 `HLog`를 호출할 수 있습니다.

### 자동 생성은 프로젝트당 1회

- 생성했다는 표시를 `ProjectSettings/HB_InGameConsole.LogChannels.generated.txt`에 남깁니다 (Git으로 공유).
- 이 파일이 있으면 `LogChannels.cs`를 지워도 다시 만들지 않습니다.
  다시 만들려면 Generator 창의 **스크립트 파일 갱신**을 누르거나 표시 파일을 지우세요.
- 생성 위치는 Generator 설정 에셋이 있으면 그 출력 폴더 · 파일 이름, 없으면 `Assets/Scripts/LogChannels.cs`입니다.
- 이름이 `LogChannels`인 스크립트가 이미 있거나 생성 위치에 파일이 있으면 만들지 않고 표시만 남깁니다.

### 콘솔 설정 에셋

- 패키지에는 설정 에셋이 없고, 에셋이 없으면 코드에 있는 기본값을 씁니다 (InitMode, AutoCreateUI 등).
- `Tools > HB > In-Game Console > Settings` 메뉴를 실행하면 기본값으로 채운 `Assets/Editor/HBInGameConsole/HB_InGameConsoleSettings.asset`이 생성됩니다.
  이 에셋이 있으면 그 값을 씁니다. 에디터와 빌드 모두 이 경로의 에셋만 읽습니다 (다른 위치에 있으면 에디터에서 경고).
- 빌드에 들어가는 조건: 설정 에셋과 콘솔 UI 에셋(UXML · USS · 기본 테마)은 `Resources` 밖에 있어 그냥은 빌드에 들어가지 않습니다.
  빌드의 심볼(플랫폼 심볼 + 활성 Build Profile 심볼)에 `USE_HLOG`가 있을 때만 빌드 처리기가 설정 사본을 임시 폴더
  `Assets/HBInGameConsoleBuildTemp/Resources/`에 만들어 넣고(사본의 빈 UI 참조는 패키지 기본값으로 채움 → UI 에셋도 같이 들어감),
  빌드가 끝나면(실패해도) 지웁니다. `PlayerSettings`(Preloaded Assets 등)는 바꾸지 않습니다.
  - `USE_HLOG` 빌드인데 설정 에셋이 없으면 기본값으로 만들고 경고합니다 — 프로젝트에 같이 커밋하세요.
  - `USE_HLOG`가 없는 빌드(출시 빌드)에는 설정 · UI 에셋이 들어가지 않습니다.
  - 남은 임시 폴더(에디터 강제 종료 등)는 다음 에디터 시작 때 지웁니다. 빌드 결과만 바꾸고 심볼을 나중에 넣는 식으로 빌드 처리기를 거치지 않으면 콘솔 UI가 뜨지 않습니다 (오류 로그 한 번).
- 1.3 이하에서 옮기기: 옛 `Assets/Resources/HB_InGameConsoleUserSettings.asset`은 에디터를 열 때(또는 빌드할 때) 새 위치로 자동으로 옮깁니다.
  GUID가 그대로라 참조는 깨지지 않습니다. 새 위치에 이미 에셋이 있으면 옮기지 않고 옛 에셋을 지우라고 경고합니다 (Resources 안이라 모든 빌드에 들어가므로).
  옛 에셋이 Resources에 남아 있으면 빌드마다 알립니다 (`USE_HLOG`가 없는 빌드는 오류 로그 — 빌드는 막지 않음).
  - 코드에서 `Resources.Load("HB_InGameConsoleUserSettings")`로 설정을 직접 읽던 경우 옮긴 뒤에는 읽히지 않습니다 — `InGameConsoleSettings.Instance`를 쓰세요.
  - 프로젝트 Resources에 패키지와 같은 이름(`HB_InGameConsole` · `HB_DefaultRuntimeTheme`)의 UXML · USS · 테마를 두어 바꾸던 방법은 더 이상 쓰이지 않습니다 — 설정의 `Console Visual Tree` · `Console Style Sheet` · `Theme Style Sheet`에 지정하세요.
- 설정에 지정하는 커스텀 UXML · USS · 테마 · PanelSettings는 `Editor` 폴더 밖에 두세요 (설정 원본만 Editor 폴더에 둡니다).
- `USE_HLOG`를 `BuildPlayerOptions.extraScriptingDefines`로 넘기는 빌드 스크립트는 빌드 처리기가 그 심볼을 볼 수 없습니다 — 환경 변수 `HB_IGC_INCLUDE=1`을 함께 설정하세요 (HB_Build는 PlayerSettings를 쓰므로 해당되지 않음).

### asmdef를 쓰는 프로젝트

기본 생성 위치(`Assets/Scripts`)는 Assembly-CSharp에 포함되어 asmdef 코드에서 `HLog`를 참조할 수 없습니다.
LogChannel Generator 설정에서 출력 폴더를 해당 asmdef 폴더 안으로 지정하세요.

### 콘솔 설정 항목 (`InGameConsoleSettings`)

| 항목 | 기본값 | 설명 |
|---|---|---|
| `Init Mode` | `AutoOnGameStart` | 콘솔 초기화 시점 (아래 설명) |
| `Dont Destroy On Load` | 켬 | 콘솔 GameObject(`[InGameConsole]`)를 씬 전환 때 유지합니다. |
| `Auto Create UI` | 켬 | 초기화할 때 콘솔 UI를 만듭니다. 끄면 UI 없이 로그 수집 · Watch 평가만 합니다. |
| `Show Fps Graph` | 켬 | 좌상단 FPS · 프레임타임 그래프 위젯의 처음 표시 여부입니다. |
| `Auto Scroll` | 켬 | 로그 목록 자동 스크롤의 처음 값입니다. |
| `Ui Scale` | 1 | 콘솔 크기 배수(0.5~2). `Panel Settings`를 비워 둘 때만 적용됩니다 (아래 설명). |
| `Max Log Count` | 10000 | 보관하는 로그 최대 개수(100~20000). 넘치면 가장 오래된 Info · Warning부터 버리고, 모두 에러(Error · Exception · Assert)일 때만 가장 오래된 에러를 버립니다. 인게임 콘솔 목록 · 에디터 HLog Console 창도 같은 개수입니다. 개발 빌드는 로그마다 스택 문자열이 있어 많을수록 메모리를 더 씁니다. 코드에서는 `HLogCore.MaxLogCount`(읽기 · 쓰기, 줄이면 오래된 것부터 버림, 코드로 넣은 값이 설정 에셋 값보다 우선). |
| `Console Visual Tree` | 비움 | 콘솔 UXML을 바꿀 때 지정합니다. 비우면 패키지의 `UI/HB_InGameConsole.uxml`을 씁니다. |
| `Console Style Sheet` | 비움 | 콘솔 USS를 바꿀 때 지정합니다. 비우면 패키지의 `UI/HB_InGameConsole.uss`를 씁니다. |
| `Theme Style Sheet` | 비움 | 패널 설정에 테마가 비어 있을 때 채울 테마. 비우면 패키지의 `UI/HB_DefaultRuntimeTheme.tss`를 씁니다. |
| `Panel Settings` | 비움 | 콘솔 패널 설정을 바꿀 때 지정합니다 (아래 설명) |

- `Init Mode`
  - `AutoOnGameStart`면 첫 씬 로드 뒤(`AfterSceneLoad`) 콘솔을 자동 초기화합니다.
  - `Manual`이면 `InGameConsole.Initialize()`를 직접 호출해야 콘솔이 만들어집니다.
  - 로그 수집 자체는 설정과 무관하게 씬 로드 전에 시작됩니다.
- `Panel Settings`를 비우면 코드로 만든 기본값을 씁니다. 테마가 비어 있으면 패키지 기본 테마를 채웁니다.
  - 배율은 화면 너비 1200 기준입니다. 모바일은 실제 크기가 너무 작아지지 않게 `dpi / 160`(안드로이드 dp)보다 작게 하지 않습니다.
    해상도를 낮춰 그리면(Resolution Scaling · `Screen.SetResolution`) dpi를 렌더 해상도 비율로 줄여 계산합니다.
  - 여기에 `Ui Scale`을 곱합니다. 인게임 Settings 탭의 `A-` · `A+`로 바꾸면 그 값이 `PlayerPrefs`(`HB_InGameConsole.UiScale`)에 남아 에셋 값보다 우선하고, `Reset`은 에셋 값으로 돌립니다.
  - 코드에서는 `InGameConsole.UiScale`(읽기 · 쓰기) · `InGameConsole.ResetUiScale()`을 씁니다 (메인 스레드 전용, 떠 있는 콘솔에 다음 프레임 반영).
  - 화면 크기 · dpi · 배수가 바뀔 때만 다시 계산합니다.
- `Panel Settings`를 지정하면 그 설정을 그대로 쓰고 `Ui Scale`(Settings 탭의 카드 포함)은 적용하지 않습니다.
- 콘솔(FPS 위젯 · 열기 버튼 · 콘솔 창)은 `Screen.safeArea` 안에 둡니다 (노치 · 카메라 구멍).
  렌더 텍스처 · 월드 공간 패널은 제외하고, 다른 디스플레이(`targetDisplay` 0이 아님)에 그리는 패널은 그 디스플레이의 안전 영역을 알 수 없어 여백을 두지 않습니다.
- 콘솔 UI는 Unity 6.5 이상에서 `PanelRenderer`, 그 아래에서는 `UIDocument`로 그리며 컴포넌트 정렬 순서(`sortingOrder`)는 9999입니다.
- `Dont Destroy On Load` · `Show Fps Graph` · `Auto Scroll`은 코드가 만든 콘솔(`[InGameConsole]`, 자동 생성 · `EnsureUIInstance`)에 적용됩니다.
  씬 · 프리팹에 직접 놓은 `HB_InGameConsoleUI`는 그 컴포넌트의 인스펙터 값을 씁니다.
- 설정 에셋은 플레이를 시작할 때마다 다시 읽습니다 (에디터, 모든 Unity 버전).

---

## 동작 조건: `USE_HLOG` 심볼

HLog와 인게임 콘솔은 Scripting Define Symbol **`USE_HLOG`가 있을 때만** 동작합니다. **에디터도 같은 규칙**입니다.

| `USE_HLOG` | 동작 |
|---|---|
| 있음 | 로그 수집, 인게임 콘솔, Watch가 동작. 개발 빌드가 아니어도(라이브와 같은 빌드) 동작합니다. |
| 없음 | `HLog` 로그 · Watch 호출이 **호출과 인자 계산까지 컴파일에서 제거**됩니다 (`[Conditional("USE_HLOG")]`). |

`USE_HLOG`가 없으면:

- 콘솔은 만들어지지 않고, 코어 API는 아무것도 하지 않으며 빈 값을 돌려줍니다.
- 씬 · 프리팹에 놓인 `HB_InGameConsoleUI`도 바로 꺼집니다.
- 에디터에서 프로파일링할 때 HLog 비용을 없앨 수 있습니다.

### 처음 설치하면 자동으로 켭니다

- 패키지를 처음 넣은 프로젝트에서 한 번만 Standalone · Android · iOS의 Scripting Define Symbols에 `USE_HLOG`를 추가합니다.
- 표시 파일 `ProjectSettings/HB_InGameConsole.UseHLog.added.txt`를 남깁니다 (Git으로 공유).
  이 파일이 있으면 다시 추가하지 않으므로 일부러 끈 프로젝트에 다시 켜지지 않습니다.
- 배치 모드(CI)에서는 추가하지 않습니다.
- 이 기능 전부터 쓰던 프로젝트(`LogChannels` 자동 생성 표시 파일이 이미 있음)에서는 심볼을 건드리지 않고 표시 파일만 남깁니다.
- 처음 추가할 때 현재 플랫폼이 세 플랫폼 밖(WebGL 등)이면 켜지지 않았다고 콘솔에 알립니다. 툴바 버튼으로 켜세요.

### 켜고 끄기

에디터 콘솔 창 툴바의 `USE_HLOG: ON / OFF` 버튼을 씁니다.

- 자동 추가와 같은 Standalone · Android · iOS(현재 플랫폼이 그 밖이면 그 플랫폼도)에 한꺼번에 넣고 뺍니다.
- 모두 있으면 `ON`, 하나도 없으면 `OFF`, 일부만 있으면 `PART`(누르면 모두 켬)로 보입니다.

### 출시 빌드

⚠️ **출시 빌드 전에 `USE_HLOG`를 끄는 것은 빌드하는 사람의 몫입니다.**
Scripting Define Symbol은 플랫폼 단위라 Development/Release를 구분하지 않습니다.

- 대신 **릴리즈 빌드(Development 빌드가 아님 또는 `LIVE` 심볼)에 `USE_HLOG`가 켜져 있으면 빌드 시작 때 경고**합니다 (빌드는 막지 않음).
- HB_Build 1.2.0 이상(UPM)이면 통합 어셈블리(`HB.InGameConsole.BuildIntegration.Editor`)가 `USE_HLOG`를 HB_Build의 **툴 심볼 표**에 선언합니다 (ToolId `com.hb.ingameconsole`, DEV · QA 기본 켬).
  - 표가 등록돼 있으면 DEV · QA 빌드의 `USE_HLOG`는 표가 정합니다. 툴바 버튼은 에디터 · Player Settings용입니다.
  - LIVE 빌드에는 프로필의 Live Tool 목록에 넣었을 때만 들어갑니다 (산출물 이름 `_DIAG`, 빌드 경고).
  - 업그레이드는 HB_Build를 먼저 올리세요. 이 패키지는 HB_Build에 의존하지 않습니다 (없거나 옛 판이면 연동만 꺼짐).
- 표 미등록 · HB_Build 1.2.0 미만 · HB_Build가 Assets 안이면 DefineContainer의 LIVE 항목에서 `USE_HLOG`를 빼면 LIVE 빌드에서 꺼집니다.
- 검사는 다른 빌드 단계가 심볼을 바꾼 뒤에 돌도록 늦게(`callbackOrder` 10000) 실행합니다.
- 플랫폼 심볼과 활성 Build Profile의 심볼을 함께 봅니다. Dedicated Server 빌드는 Server 심볼을 봅니다.

### 그 밖의 규칙

- 대상은 `HLog`를 통한 호출뿐입니다. `Debug.Log`를 직접 호출한 로그는 제거되지 않으며, `USE_HLOG`가 켜진 빌드에서는 콘솔에 수집됩니다.
- 심볼 이름은 `USE_HLOG`로 고정입니다 (바꿀 수 없음).
- **이전 버전으로 생성한 `LogChannels.cs`는 Generator 창에서 한 번 다시 생성하세요.**
  - 이전 파일은 `[Conditional("UNITY_EDITOR"), Conditional(심볼)]`이라 `USE_HLOG`를 꺼도 에디터에서는 호출이 남습니다.
  - 지워진 `LogError` · `LogException`을 부르는 예전 파일은 컴파일 오류(CS1061)가 납니다. 에디터 창은 그대로 열리니 Generator 창에서 다시 생성하세요.

---

## 스레드 규칙

**어느 스레드에서나** 부를 수 있는 API:

- 채널 가져오기: `HLog.Get` · `HLog.Channel` · `HLogCore.GetChannel`
- 로그 출력: `Log` · `Warning` · `Error` · `Exception`
- 태그 등록: `HLogCore.RegisterTag` (이벤트는 메인 스레드에서 발생)
- 상태 읽기 (잠금 안에서 복사본): `History` · `HistoryCount` · `GetLogTypeCounts` · `HasUntaggedLogs` · `Watches` · `WatchCount` · `KnownTags` · `ChannelTags` · `IsChannelTag` · `IsLogEnabled`(읽기) · `IsInitialized`

**메인 스레드 전용** API:

- `Watch` 계열, `Unwatch`, `BreakWhen` · `ReportWhen`(`WatchCondition`), `ResetCondition`, `Clear`
- `IsLogEnabled` 설정, `Initialize`, `Shutdown`, `PollWatchGetters`, `FlushPendingLogs`
- `InGameConsole`의 UI API

규칙:

- 메인 스레드 전용 API를 다른 스레드에서 호출하면 **처리하지 않고**, API별로 처음 한 번만 에러 로그를 남깁니다.
- 다른 스레드에서 찍은 로그는 수신 시각을 그대로 기록하고, 메인 스레드에서 다음 프레임에 콘솔에 추가됩니다.
  - 프레임당 최대 `Max Log Count`개(기본 10000), 새 태그 이벤트는 프레임당 최대 64개입니다.
  - 그래서 메인 스레드 로그와 표시 순서가 약간 어긋날 수 있습니다.
- 처리되기 전에 쌓인 다른 스레드 로그도 최대 `Max Log Count`개까지만 두고, 넘치면 가장 오래된 것부터 버립니다.
- 채널 이름을 매번 다르게 만드는 사용(`HLog.Get("Tag_" + i)`)은 채널 · 태그가 계속 늘어납니다. 채널은 고정된 이름으로 쓰세요.

---

## 주요 특징

### 1. 클래스 기반 HLog 채널 (네임스페이스 충돌 없음)

- `HLog`는 네임스페이스가 아닌 **전역 정적 partial 클래스(`public static partial class HLog`)** 입니다.
  그래서 `using UnityEngine.UI;` 등 기존 엔진/프로젝트 네임스페이스와 이름이 충돌하지 않습니다.
- `HLog.Common.Log(...)`, `HLog.UI.Log(...)` 형태로 채널에 접근합니다.
  기본으로 생성되는 채널은 `Common` 하나이고, 나머지는 Generator 창에서 추가합니다.
- 생성 코드의 채널(`HLog.Common`)과 `HLog.Get("Common")`은 같은 인스턴스입니다.
  그래서 콘솔 Settings 탭의 채널 On/Off가 양쪽에 똑같이 적용됩니다. 채널 이름은 대소문자를 구분하지 않습니다.
- 채널마다 `Enabled`(On/Off)와 `FilterLevel`(Unity `Logger.filterLogType`)이 있습니다.
  `new LogChannel(tag, enabled, filterLevel)`로 직접 만든 채널도 같은 태그의 `HLog.Get`과 같은 인스턴스가 됩니다 (먼저 만든 쪽이 남음).

### 2. `USE_HLOG` Conditional 스트리핑

채널의 모든 로그 · Watch · 진단 메서드에 `[Conditional("USE_HLOG")]`가 붙어 있습니다.
심볼이 없으면 IL 호출 자체가 제로 오버헤드로 스트리핑됩니다 ([동작 조건](#동작-조건-use_hlog-심볼)).

대상 메서드: `Log`, `Warning`, `Error`, `Exception`, `Watch`, `Unwatch`, `BreakIf`, `Assert`, `AssertBreak`, `ReportIf`, `BreakWhen`, `ReportWhen`

### 3. 에디터 & 인게임 실시간 로그 On/Off

- **에디터 툴바**: `Log: ON/OFF` 런타임 토글과 `USE_HLOG: ON/OFF` Scripting Define Symbol 원클릭 스위치를 제공합니다.
- **인게임 콘솔 Settings 탭**: 게임 플레이 도중에도 마스터 로그 On/Off와 **채널별(Common, UI, Network 등) 개별 On/Off**를 조작할 수 있습니다.
  - 칩은 실제 채널(생성 코드 · 생성기 설정 · `HLog.Get` · `new LogChannel`)만 보입니다.
  - `Debug.Log("#Foo# …")`처럼 로그에서 생긴 태그는 채널이 아니라 칩이 없습니다 (로그 필터 태그 바에는 보임).
- **채널을 끄면 그 채널은 전부 멈춥니다.**
  - 로그뿐 아니라 `BreakIf` · `AssertBreak` · `ReportIf`의 일시정지 · 리포트, `BreakWhen` · `ReportWhen`의 발동도 하지 않습니다.
  - 조건 평가는 계속하므로 다시 켜면 다음 거짓→참에서 발동합니다 (꺼져 있는 동안은 횟수 · `once`에 세지 않음).
  - `HLog.IsLogEnabled`를 끈 경우도 같습니다.
- 마스터 로그(`HLog.IsLogEnabled`)를 끄면 채널 로그는 출력되지 않습니다.
  `Debug.Log`로 직접 찍은 로그도 콘솔에 수집하지 않습니다 (Unity 콘솔에는 그대로 나옴).
- 채널을 끄면 그 채널 로그만 출력되지 않습니다.

### 4. 사전 채널 감지 & 채널 필터 드롭다운

- 로그를 한 번도 찍지 않아도 프로젝트에 정의된 모든 채널이 필터 탭에 바로 보입니다.
  (`Common`, `HLog`의 중첩 클래스, 에디터에서는 Generator 설정 에셋의 채널)
- 에디터 창과 인게임 콘솔 모두 채널 필터가 드롭다운(검색 · `All` / `None` · 체크 목록)이라 채널이 많아도 버튼 한 칸입니다.
- **다중 채널 필터**: 채널마다 체크해서 보일 채널을 여럿 고릅니다. 숨긴 채널만 기억하므로 새로 생긴 채널은 기본으로 보입니다.
  태그 없는 로그는 `[Untagged]`로 고릅니다. 에디터 창은 숨긴 채널을 프로젝트별로 기억하고, 인게임 콘솔은 실행 중에만 기억합니다.
- 채널의 `Exception()`으로 남긴 예외도 그 채널로 분류됩니다.

**태그 해석**

- 채널 로그는 채널 태그를 그대로 씁니다. 한글 · 공백 · 기호가 든 채널 이름도 그대로이고, 메시지 앞 `태그: `는 뗍니다.
- `Debug.Log`로 직접 찍은 로그:
  - `#태그# 내용`이면 그 태그입니다.
  - `태그: 내용`은 **태그가 등록된 채널 이름일 때만** 그 채널로 분류합니다 (예: `Debug.unityLogger.Log("Combat", …)`).
  - 그래서 `Debug.Log("Note: …")` 같은 일반 로그는 태그가 생기지 않습니다.
- 예외 로그는 콜론 태그를 해석하지 않습니다.

### 5. 실시간 람다 Watch

- `HLog.Common.Watch("Player/ImageSlot", () => m_Image);` 형태로 **람다(게터)** 를 등록합니다.
- `Start()`에서 1회만 등록해 두면 매 프레임 값을 평가해 바뀌면 바로 반영합니다. 인게임 콘솔 UI가 없어도(`AutoCreateUI` 꺼짐) 평가됩니다.
- Watch API는 게터 등록 `Watch<T>(key, Func<T> getter, owner)` 하나입니다 (값을 직접 넘기는 `Watch(key, value)`는 없음).
  - 같은 키로 다시 부르면 게터를 바꿉니다.
  - 이벤트에서 생기는 값은 필드에 담고 그 필드를 게터로 등록하세요.
- 할당
  - 값 형식 · `string`은 값이 바뀔 때만 박싱 · 문자열 변환을 합니다.
  - `IEquatable<T>`를 구현한 형식(int · float 등 기본 수치형, enum, Vector3 등)은 값이 같은 프레임에 할당이 없습니다.
  - `IEquatable<T>`가 없는 사용자 struct는 비교할 때 박싱합니다.
- 형식을 추론할 수 없는 람다(`() => null`)는 컴파일 오류가 납니다. `() => (object)null`처럼 형식을 정해 주세요.
- 채널을 통한 Watch 키는 `채널태그/키`입니다 (예: `HLog.Common.Watch("Player/Hp", …)` → `Common/Player/Hp`). 키는 대소문자를 구분하지 않습니다.
- 표시
  - 게터 Watch는 값 형식 · 문자열이 이전 값과 같으면 문자열 변환을 건너뜁니다.
  - `UnityEngine.Object`는 `이름 (타입)`으로, 파괴된 오브젝트는 `null`로 표시합니다.
  - 게터가 예외를 던지면 값이 `<Error: 메시지>`로 표시됩니다.

### 6. 조건부 에디터 Pause & 스냅샷 리포트

**조건 트리거 (Condition Triggers)**

- 특정 Watch 변수가 조건(예: `IsNotNull`, `== 0`, `> 100`)을 만족하면 에러 로그를 남깁니다.
  `Pause`를 켠 트리거는 에디터를 바로 일시정지(`Debug.Break()`)시킵니다.
- 트리거는 HLog Console 창이 열려 있지 않아도 에디터에서 Watch 값이 바뀔 때마다 검사합니다 (창은 편집 · 표시만).
- 트리거 목록은 이 PC의 프로젝트별로 저장됩니다 (EditorPrefs, 키에 프로젝트 GUID).
  예전 버전에서 PC 공용으로 저장한 트리거는 프로젝트에서 창을 처음 열 때 한 번 가져옵니다.

**스냅샷 리포트 (`ReportIf` 및 트리거 자동 덤프)**

문제가 생기면 전체 Watch 변수 목록과 콜스택, 프레임 정보를 프로젝트 루트의 `Reports/` 폴더에 텍스트 파일로 자동 덤프합니다.
`BreakIf` · `AssertBreak` · `ReportIf`는 에디터에서만 동작합니다.

| 출처 | 파일 이름 | 내용 |
|---|---|---|
| `ReportIf` · `ReportWhen` | `Report_{채널}_{시각}_{사유}.txt` | 추가 변수, 전체 Watch, 콜스택 |
| 조건 트리거 | `WatchReport_{키}_{시각}.txt` | 전체 Watch(발동한 키 표시), 최근 로그 20줄 |

### 7. Unity 6 / 7 수명 주기 관리 호환

- 채널 클래스와 `HLogCore`에 `[NoAutoStaticsCleanup]`을 적용했습니다 (Unity 6.5 이상 또는 분석 기능이 켜진 경우).
  플레이 모드 진입 때 정적 필드를 자동으로 되돌리는 기능(AutoStaticsCleanup)이 채널 인스턴스를 `null`로 만드는 문제를 막습니다.
- 플레이 모드에 들어갈 때마다 기록 · Watch · 로그 On 상태와 채널별 On/Off · FilterLevel이 처음 값으로 초기화됩니다.
  그래서 도메인 리로드를 꺼도 같은 상태로 시작합니다. 플레이 모드를 나갈 때는 게터 · 조건 등록을 해제합니다.
- 에디터에서 수집을 시작할 때 Log · Warning의 스택트레이스 설정이 `None`이면 `ScriptOnly`로 바꿉니다 (상세 패널에 스택을 보이기 위해).

---

## 빠른 시작

### 1. 기본 로그 출력

```csharp
// 1) 정적 채널 (코드 자동 생성)
HLog.Common.Log("[Player] 플레이어가 스폰되었습니다.");
HLog.Common.Warning("[Player] 주의: 체력이 20% 이하입니다.");
HLog.Common.Error("[Network] 네트워크 연결 실패!");
HLog.Common.Exception(exception);
HLog.UI.Log("[UI] 인벤토리 창 열림");

// 2) 동적 채널 (코드 생성 없이 즉시 사용)
HLog.Get("CustomChannel").Log("동적 채널 메시지");
HLog.Channel("Quest").Warning("퀘스트 진행 지연");
```

### 2. 실시간 변수 감시 (Watch)

메인 스레드에서 부릅니다.

```csharp
private void Start()
{
    // 한 번 등록하면 매 프레임 평가해 값이 바뀔 때 반영. owner(this)를 넘기면 파괴될 때 자동 해제
    HLog.Common.Watch("Player/ImageSlot", () => m_Image, this);
    HLog.Common.Watch("Player/Health", () => player.CurrentHp, this);
    HLog.Common.Watch("Player/Position", () => transform.position, this);
    HLog.Common.Watch("Player/MoveSpeed", () => moveSpeed, this);
}
```

- owner 없이 등록한 게터는 `Unwatch(key)`로 직접 해제해야 합니다.
- 채널 없이 `HLog.Watch(key, …)` · `HLog.Unwatch(key)`도 쓸 수 있습니다 (키에 채널 태그가 붙지 않음).

### 3. 조건부 일시정지 및 리포트 덤프 (에디터)

```csharp
// 1) BreakIf: 특정 조건 시 에디터 즉시 Pause
HLog.Common.BreakIf(moveSpeed > 100f, $"비정상 이동 속도 감지: {moveSpeed}");

// 2) ReportIf: 조건 만족 시 현재 모든 Watch 변수를 텍스트 파일로 덤프 후 에디터 Pause
HLog.Common.ReportIf(currentHp <= 0 && isInvincible, "무적 상태 사망 버그 발생",
    ("PlayerState", currentState),
    ("LastAttacker", attackerName),
    ("FrameCount", Time.frameCount)
);
```

- `Assert(condition, message)`: 조건이 거짓이면 Assert 로그(`[Assertion Failed]`)만 남깁니다. 멈추지 않고, 에디터와 개발 빌드(`USE_HLOG`) 모두에서 동작합니다.
- `AssertBreak(condition, message)`: 조건이 거짓이면 같은 로그를 남기고 에디터를 일시정지합니다 (에디터에서만).
- 1.7.0까지의 `Assert`는 지금의 `AssertBreak`입니다. 생성한 채널 파일(`LogChannels.cs` 등)은 Generator 창에서 다시 생성해야 `HLog.{채널}.AssertBreak`가 생깁니다.

### 4. 등록형 조건 감시 (BreakWhen / ReportWhen)

메인 스레드에서 부릅니다.

```csharp
private void Start()
{
    // 한 번 등록하면 매 프레임 조건을 확인하다가, 거짓 → 참으로 바뀌는 순간 발동합니다
    HLog.Common.BreakWhen("HpNegative", () => hp < 0 && !isDead, "체력 이상", this);
    HLog.Common.ReportWhen("StuckAttack", () => state == State.Attack && attackTimer > 5f, "공격 상태 고착", this, once: false);
}
// 해제: HLog.Common.Unwatch("HpNegative") (owner가 파괴되면 자동 해제)
```

- **발동**: `BreakWhen`은 채널 에러 로그 + 에디터 일시정지, `ReportWhen`은 리포트 파일(`Reports/`)까지 남깁니다.
  빌드(USE_HLOG 켬)에서는 에러 로그만 남습니다 (인게임 콘솔에 표시).
- **once** (기본 true): 한 번 발동하면 멈춥니다. false면 다시 거짓이 됐다가 참이 될 때마다 발동합니다.
  계속 참인 동안 매 프레임 발동하지는 않습니다.
- **Watch 목록에 표시**: `Common/HpNegative   [Break] False`처럼 보이고, 발동하면 `[Break] True · Hit 1회 (마지막 03:41:12) · 완료`로 바뀝니다.
  에디터 콘솔 창 Watch Values에서는 빨간색으로 강조되고 **Reset** 버튼으로 다시 대기 상태로 돌릴 수 있습니다 (`HLogCore.ResetCondition(key)`).
- 조건을 평가하다 예외가 나면 에러 로그를 한 번 남기고 해제합니다.
- 조건은 플레이 중에만 평가합니다. 지역 변수를 캡처하는 람다는 등록할 때 한 번만 만들어지므로 매 프레임 할당은 없습니다.
- 간단한 값 비교(`hp < 0` 하나)라면 코드 없이 Watch + 에디터 창의 **Condition Triggers**로도 할 수 있습니다 (트리거는 이 PC의 프로젝트별로 저장).

### 5. 수집 제어

메인 스레드에서 부릅니다.

- `HLog.Core.Shutdown()`: 로그 수집 · Watch 평가 · 대기 로그 처리를 모두 멈추고, 아직 처리되지 않은 다른 스레드 로그는 버립니다.
  기록과 Watch 값은 남습니다. 다시 시작하려면 `HLog.Core.Initialize()`.
- `HLog.Clear()`: 기록을 비웁니다. 아직 처리되지 않은 다른 스레드 로그도 버립니다. 태그와 Watch는 남습니다. 에디터에서는 Unity 콘솔처럼 지금 남은 컴파일 오류는 지우지 않습니다 (컴파일 경고는 지움).
- 로그 수집은 첫 씬 로드 전(`BeforeSceneLoad`)에 자동으로 시작합니다. 에디터의 플레이 모드 밖에서는 에디터가 스크립트를 불러올 때(켤 때 · 리로드) 시작합니다 — HLog Console 창이 닫혀 있어도 모읍니다 (batchmode 에디터는 창을 열거나 `HLogCore.Initialize()`를 부를 때까지 모으지 않음).
- 기록은 최근 `Max Log Count`개(기본 10000, [콘솔 설정 항목](#콘솔-설정-항목-ingameconsolesettings))까지만 두고, 넘치면 가장 오래된 Info · Warning부터 지웁니다 (모두 에러일 때만 가장 오래된 에러).

### 6. 공개 API 요약

**`HLog` (생성 코드 `LogChannels.cs`)**

| API | 설명 |
|---|---|
| `HLog.{채널}.Log/Warning/Error/Exception` | 채널 로그. |
| `HLog.{채널}.Watch/Unwatch/BreakIf/Assert/AssertBreak/ReportIf/BreakWhen/ReportWhen` | 채널 Watch · 진단 (위 예제). |
| `HLog.{채널}.Channel` | 그 채널의 `LogChannel` 인스턴스 (`Enabled` · `FilterLevel` 조작). |
| `HLog.Get(name)` · `HLog.Channel(name)` | 이름으로 채널 가져오기 (없으면 만듦, 빈 이름은 `Common`). |
| `HLog.Watch` · `HLog.Unwatch` · `HLog.Clear()` · `HLog.IsLogEnabled` | 채널 없는 Watch, 기록 비우기, 마스터 로그 On/Off. |
| `HLog.Core.Initialize/Shutdown/Clear/Watch/Unwatch` | 수집 시작 · 정지와 코어 Watch. |

**`HLogCore` (패키지 코어)**

| API | 설명 |
|---|---|
| `IsLogEnabled` · `IsInitialized` | 마스터 로그 On/Off, 수집 중인지. |
| `History` · `HistoryCount` | 기록 복사본(오래된 순), 개수만(복사 없음). |
| `GetLogTypeCounts(out info, out warning, out error)` | 종류별 개수. error에는 Error · Assert · Exception이 들어갑니다. |
| `HasUntaggedLogs` · `KnownTags` | 태그 없는 로그가 있는지, 알려진 태그 목록(복사본). |
| `Watches` · `WatchCount` | Watch 항목 복사본(바꿔도 내부는 그대로), 개수만. |
| `Initialize` · `Shutdown` · `Clear` | 수집 시작 · 정지, 기록 비우기. |
| `GetChannel(tag)` · `RegisterTag(tag)` · `DiscoverAllChannels()` | 채널 가져오기, 태그 등록, 프로젝트의 채널을 찾아 태그로 미리 등록. |
| `Watch` · `Unwatch` · `WatchCondition` · `ResetCondition` | Watch 등록 · 해제, 등록형 조건(`WatchConditionKind.Break/Report`), 발동한 조건 다시 대기. |
| `PollWatchGetters()` · `FlushPendingLogs()` | 게터 평가(프레임당 1회), 다른 스레드 대기 로그 처리. 보통 자동으로 불립니다. |
| `FilterStackTrace(stack)` | 스택에서 `UnityEngine.Debug` · `Logger` · HLog 내부 줄을 뺍니다. |
| `OnLogAdded` · `OnLogsCleared` · `OnWatchUpdated` · `OnWatchRemoved` · `OnTagDiscovered` · `OnLogEnableChanged` | 이벤트 (메인 스레드에서 발생). 구독자가 예외를 던져도 다른 구독자는 계속 불립니다. |

**`InGameConsole` (인게임 UI)**

| API | 설명 |
|---|---|
| `Initialize()` · `IsInitialized` | 콘솔 초기화(수집 시작 + `AutoCreateUI`면 UI 생성). `InitMode`가 `Manual`일 때 직접 부릅니다. |
| `EnsureUIInstance()` · `Instance` | UI가 없으면 만들고 돌려줌, 현재 UI(`HB_InGameConsoleUI`). |
| `Open()` · `Close()` · `Toggle()` · `ClearLogs()` | 콘솔 열기 · 닫기 · 전환, 기록 비우기. |
| `AddExternalView(name, element)` · `RemoveExternalView` · `ShowExternalView` · `IsExternalViewActive` | 상단 탭에 외부 뷰 붙이기 · 떼기 · 열기 · 확인 (예: HB_Cheat의 `Cheat` 탭). UI가 없으면 `AddExternalView`는 false. |

`HB_InGameConsoleUI`에는 `AutoScroll`, `ScrollToBottom()`, `SetFilter(int)`(0 All · 1 Info · 2 Warning · 3 Error), `IsConsoleOpen`, `RootElement`도 있습니다.

---

## 에디터 창

상단 메뉴: **Tools > HB > In-Game Console > Console Window** (또는 **Window > General > HLog Console**)

### 상단 툴바

- `Clear`: 로그 히스토리 비우기.
- `Logs` · `Watch [개수]` 탭: 조건 트리거가 있으면 `Watch [개수 / Triggers: 개수]`로 표시합니다.
- `Auto Scroll`: 맨 아래를 보고 있을 때 새 로그를 따라 내려갑니다.
  위로 스크롤하면 따라가기를 멈추고, 다시 맨 아래로 내리면 이어서 따라갑니다. 끄면 새 로그가 와도 스크롤 위치가 바뀌지 않습니다.
- `Pause on Error`: Error · Exception 로그가 들어오면 자동 일시정지.
- `Log: ON / OFF`: 에디터 및 런타임 마스터 로깅 On/Off 즉시 제어.
- `USE_HLOG: ON / OFF / PART`: Scripting Define Symbol 원클릭 추가/제거 스위치 (Standalone · Android · iOS + 현재 플랫폼). 꺼져 있으면 창에 안내가 표시됩니다.
- `Info: n` · `Warn: n` · `Error: n`: 종류별 개수를 보이고, 누르면 그 종류를 목록에서 숨기거나 보입니다.

### Logs 탭

- 검색창: 메시지에 검색어가 들어 있는 줄만 보입니다 (대소문자 무시). `!단어`로 쓰면 그 단어가 들어 있는 줄을 뺍니다.
  입력이 0.25초 멈추면 거르고, `Enter`면 바로 거릅니다 (로그가 많을 때 글자마다 전체를 다시 거르지 않게).
- 목록은 인게임 콘솔과 같은 목록 모델을 씁니다: 새 로그는 목록 뒤에 붙이기만 하고, 기록 전체로 다시 채우는 것은 창을 켤 때 · Clear · 플레이 모드 전환 · 상한 변경 · 컴파일이 끝날 때뿐입니다.
- 채널 필터 드롭다운 (`Channels: All` / 일부를 숨기면 `Channels (보임/전체)`): 누르면 팝업이 열립니다.
  - 검색칸: 채널 이름으로 목록을 거릅니다.
  - 채널마다 체크(보임) · 해제(숨김)와 로그 수(팝업을 열 때 센 값), `Only`(그 채널만 보임).
  - `All`(모두 보임) · `None`(모두 숨김).
  - 숨긴 채널만 기억하므로 새로 생긴 채널은 기본으로 보입니다. 태그 없는 로그는 `[Untagged]`로 같이 다룹니다.
  - 이 창에서만 숨기며 채널 로그 자체는 끄지 않습니다. 숨김 상태는 EditorPrefs에 프로젝트별로 남습니다.
- `+ Channel`: Log Channel Generator 창을 엽니다 (채널 추가 · 수정).
- 줄 더블클릭: 메시지의 파일 위치(컴파일 에러 형식 등) 또는 스택 첫 위치를 IDE로 엽니다.
- 컴파일 경고 · 오류(Roslyn 분석기 진단 포함)도 Unity 콘솔처럼 보입니다: 컴파일이 끝날 때마다(실패해 리로드가 없어도) 어셈블리별 마지막 결과로 바꿔 끼워 같은 오류가 쌓이지 않고(그대로인 메시지는 줄 자리 · 선택도 그대로), 리로드 뒤에도 남으며, Clear해도 컴파일 오류는 남습니다 (에디트 모드 기준, Play에 들어가면 비워지고 다시 넣지 않음. 에디터를 다시 켜면 다음 컴파일부터).
- 로그 상세 창
  - 스택트레이스 줄의 `Open` 버튼이나 더블클릭으로 소스 코드로 점프합니다.
  - 메시지에 파일 위치가 있으면 `Open (파일:줄)` 버튼을 보입니다.
  - `Copy All`은 메시지와 스택 전체를 복사합니다.
  - 목록과 상세 창 사이 경계를 끌어 높이를 바꿉니다.

**여러 줄 선택 · 복사**

| 동작 | 입력 |
|---|---|
| 하나 선택 | 클릭 |
| 추가 · 빼기 | `Ctrl`(맥 `Cmd`)+클릭 |
| 범위 | `Shift`+클릭 |
| 위 · 아래 줄로 이동 | `↑` · `↓` (고른 줄이 있을 때, 화면 밖이면 따라 스크롤) |
| 범위 늘리기 · 줄이기 | `Shift`+`↑` · `↓` |
| 보이는 줄 전체 | `Ctrl/Cmd+A` |
| 복사 | `Ctrl/Cmd+C` |

- 선택한 줄을 화면 순서대로 `HH:mm:ss [Type] [Tag] 메시지` 한 줄씩 복사합니다.
- 줄을 우클릭하면 `선택 복사` · `선택 복사 - 스택 포함` · `선택 해제`가 있습니다.
- 필터로 가려진 줄은 선택에서 빠집니다.
- 검색창 · 상세 창 텍스트에 포커스가 있으면 그쪽 복사가 먼저입니다.

### Watch 탭

- **Watch Values**: Watch 키 · 현재 값 · 바뀐 시각 목록.
  - `null` 값과 발동한 조건(`BreakWhen` · `ReportWhen`)은 빨간색으로 강조합니다.
  - 일반 Watch 줄의 `+ Trigger` 버튼으로 그 키의 감시 조건을 바로 등록하고, 조건 줄에는 `Reset` 버튼이 있습니다.
- **Condition Triggers**: 변수 조건식(`>`, `<`, `==`, `!=`, `Contains`, `IsNull`, `IsNotNull`), `Pause`(자동 일시정지), `Report`(스냅샷 덤프), `Once`(단일 발동) 설정.
  - 숫자로 읽히면 숫자로, 아니면 문자열(대소문자 무시)로 비교합니다. 값이 비었거나 `null` · `none`이면 null로 봅니다.
  - 트리거 키는 Watch 키와 같거나 `/`로 끝부분이 맞으면 적용됩니다 (예: `Hp` → `Common/Player/Hp`).
  - `+ Add Trigger`(추가) · `Reset Hits`(발동 상태 모두 초기화) · `Open Reports Folder`(`Reports/` 열기) 버튼, 줄마다 `Hit (Reset)` · `X`(삭제).
  - 트리거 목록은 EditorPrefs에 저장되어 PC별로 남습니다.
- 플레이 모드 진입 시 `Once` 발동 상태가 자동 초기화되어 매번 같은 조건으로 테스트할 수 있습니다.

---

## 인게임 콘솔 UI

런타임에서 우상단 `Logs [개수]` 플로팅 버튼을 터치/클릭하여 엽니다.

- **헤더**: `Logs` · `Watch [개수]` · `Settings` 탭(외부 뷰가 있으면 그 뒤에 탭 추가), 로그 레벨 필터, `▼ Bottom`(맨 아래로 이동하고 다시 따라가기), `Clear`, `X`(닫기).
  제목 옆에 `[FPS/목표 FPS | ms]`를 표시합니다.
  - 패널 너비가 900보다 좁으면(세로 휴대폰 등) 제목 줄과 버튼 줄로 나뉘고 버튼은 줄바꿈되며, `X`(닫기)는 오른쪽 위에 크게 고정됩니다 (콘솔 창의 `hb-narrow` 클래스).
    검색 줄과 태그 버튼 줄도 나뉩니다.
  - `Console Visual Tree`에 예전 UXML 사본을 쓰면 `closeButton`을 `headerBar` 바로 아래(툴바 그룹 밖)로 옮겨야 닫기 고정이 적용되고, Settings 탭의 UI Scale 카드(`uiScaleCard`)는 보이지 않습니다.
- **`Logs` 탭**: 게임 런타임 로그 목록, 로그 레벨 필터(All/Info/Warn/Error), 검색창, 태그 필터.
  - 목록은 화면에 보이는 줄만 만드는 가상화 목록(`ListView`, `logListView`)입니다. 줄 높이는 고정이고 메시지는 내용이 있는 첫 줄만(300자, 더 있으면 `...`) 보입니다 — 전체는 상세 패널에서.
  - 검색창: 메시지 검색(대소문자 무시). `!단어`는 그 단어가 들어 있는 줄을 뺍니다. 입력이 0.25초 멈추면 거르고, `Enter` · 지우기(`X`)는 바로 거릅니다.
  - 태그 필터: `Tags: All` 버튼을 누르면 태그 목록(검색칸 · `All` · `None` · `Close` · 태그마다 체크 · 로그 수 · `Only`)이 뜹니다.
    `Only`는 그 태그만 보이게 합니다. `All` · `None`은 검색과 무관하게 전체입니다 (에디터 창과 같음).
    일부를 숨기면 버튼이 `Tags: 보이는 수/전체`로 바뀝니다. 목록 밖을 누르면 닫힙니다.
  - `Console Visual Tree`에 1.4 이하 UXML 사본을 쓰면 `logScrollView`(ScrollView) · `tagScrollView` 자리에 코드가 `ListView` · 태그 버튼을 대신 넣습니다.
    USS 사본을 쓰면 `.hb-log-row`의 높이(36px)와 줄 사이 여백 없음을 맞추고, 태그 목록 스타일(`.hb-tag-popup*`)과 `.hb-tag-filter-btn`을 새 USS에서 가져오세요.
  - 줄을 누르면 하단 상세 패널에 종류 · 태그 · 시각 · 메시지 · 정리한 스택을 보입니다.
    누른 순간 손가락 밑 줄을 고르고, 누르고 있는 동안은 새 로그가 와도 목록이 움직이지 않습니다. 끌어서 스크롤한 뒤 떼면 고르지 않습니다.
    `Copy`(클립보드 복사) · `Expand`/`Normal`(패널 높이) · `Hide`/`Show`(패널 접기) 버튼이 있습니다.
- **`Watch` 탭**: 게임 안에서 등록된 Watch 변수 목록과 실시간 값(키 · 값 · 바뀐 시각).
- **`Settings` 탭**
  - **Master Log Enable** (`Log: ON/OFF`): 런타임 전체 로깅 On/Off 토글 버튼.
  - **Show FPS Widget** (`FPS: ON/OFF`): 좌상단 FPS 및 프레임타임 그래프 위젯 표시 On/Off.
  - **Auto Scroll** (`Scroll: ON/OFF`): 맨 아래를 보고 있을 때 새 로그를 따라 내려갑니다.
    위로 스크롤하면 멈추고, 다시 맨 아래로 내리거나 `▼ Bottom`을 누르면 이어서 따라갑니다.
    기본값은 `InGameConsoleSettings`의 `Auto Scroll`, 코드에서는 `InGameConsole.Instance.AutoScroll`로 바꿀 수 있습니다.
  - **UI Scale** (`A-` · `A+` · `Reset`): 콘솔 크기 배수를 0.1 단위로 바꿉니다 ([콘솔 설정 항목](#콘솔-설정-항목-ingameconsolesettings)). 기본 패널 설정일 때만 보입니다.
  - **Channel Log Enable (Per Channel)**: 프로젝트의 모든 채널(`Common`, `UI` 등)을 칩(Chip) 버튼으로 나열해 **각 채널별로 로그 On/Off**를 따로 제어.
  - **Clear All Log History**: 런타임 로그 히스토리 전체 비우기.
- **FPS 위젯**
  - 0.12초마다 평균 FPS · ms를 갱신하고, 최근 80프레임의 프레임타임 그래프와 목표 · 경고선을 그립니다.
    그래프는 삼각형을 직접 만들어 그리고(경로 채우기 없음), 다시 그리기는 초당 약 30번까지입니다.
  - 목표 FPS는 `Application.targetFrameRate`, 없으면 화면 주사율, 그것도 없으면 60입니다.
  - 목표의 90% 이상은 초록, 70% 이상은 노랑, 그 아래는 빨강입니다.
  - 위젯을 누르면 그래프를 접고 펼칩니다. 접으면 위젯도 FPS · ms 글자만큼 줄어듭니다.
- **메모리와 비용**
  - 콘솔이 닫혀 있는 동안은 목록을 고치지 않고 개수만 갱신하고, 열 때 코어 기록으로 한 번 맞춥니다.
  - 목록은 화면에 보이는 줄만 만듭니다. 열 때 · 필터(검색 글자 · 태그 체크)를 바꿀 때는 받은 로그 전체를 한 번 다시 거릅니다 (로그 수에 비례).
  - 로그가 한 프레임에 많이 와도 목록 갱신은 프레임당 한 번입니다.
- IL2CPP 코드 스트리핑이 어셈블리를 통째로 지우지 않도록 `HB.InGameConsole`에 `[AlwaysLinkAssembly]`가 있습니다 (게임 코드가 HLog를 부르지 않고 `Debug.Log`만 콘솔로 보는 경우).
- 콘솔 UI는 매 프레임 대기 로그 처리와 Watch 평가도 부릅니다.
  다른 코드가 PlayerLoop를 바꿔 HLog 처리 시스템이 빠져도 콘솔이 있는 동안은 처리됩니다.

---

## 채널 생성기

상단 메뉴: **Tools > HB > In-Game Console > Log Channel Generator**

### 설정 관리

- **설정 에셋**: 채널 목록과 생성 설정은 `LogChannelGeneratorSettings` 에셋에 저장합니다.
  - 없으면 창의 **설정 에셋 생성** 버튼으로 `Assets/LogChannelGeneratorSettings.asset`을 만들거나, `New`로 위치를 골라 만듭니다.
  - `Find`는 프로젝트에서 에셋을 찾습니다.
- **Conditional 심볼**: `USE_HLOG` 고정 (표시만 됨).
- **생성 경로 & 파일 이름**: 기본 `Assets/Scripts/LogChannels.cs`.
- **변수명과 태그명을 동일하게 사용** (기본 켬): 끄면 채널마다 클래스 이름과 다른 태그 이름을 줄 수 있습니다.
- **에디터 변경 시 자동 코드 갱신** (기본 켬): 켜면 채널 추가 · 삭제 · 전체 비우기 때와 창을 닫을 때 C# 코드를 자동 갱신합니다.
  이름만 고친 경우는 창을 닫거나 **스크립트 파일 갱신**을 누를 때 반영됩니다.

### 채널 추가

- **+ 채널 추가**를 누르면 `Channel{번호}` 채널이 추가됩니다. 이름 칸에 원하는 채널 이름(예: `Battle`, `Inventory`, `Network`)을 입력합니다.
- `X`로 하나 지우고 `전체 비우기`로 모두 지웁니다.
- 클래스 이름은 글자 · 숫자 · `_`만 남기고, 숫자로 시작하면 앞에 `_`를 붙입니다.
- `Common`은 항상 생성되고, `Common` · `Core` 이름은 목록에 있어도 건너뜁니다. 이전 버전이 기본으로 만들던 `System` 채널이 필요하면 목록에 추가하세요.
- 아래 경우 미리보기에 오류가 보이고 파일을 쓰지 않습니다.
  - 정리한 클래스 이름이 빔 (쓸 수 없는 문자만)
  - 두 채널이 같아짐 (예: `My-Tag` · `My_Tag`)
  - HLog의 멤버 이름(`Channel` · `Watch` · `Get` 등) · `HLog` · C# 키워드(`class` 등)
- 태그 이름의 `"` · `\` 등은 이스케이프해서 넣습니다.
- 갱신 후 바로 `HLog.Battle.Log(...)` 형태로 쓸 수 있습니다.

### 미리보기 · 저장

- 생성될 코드를 창에서 미리 봅니다.
- `클립보드 복사`로 코드만 복사하고, `스크립트 파일 갱신 (Save File)`으로 파일에 씁니다.
- 내용이 같으면 파일을 다시 쓰지 않습니다 (불필요한 재컴파일 방지).
