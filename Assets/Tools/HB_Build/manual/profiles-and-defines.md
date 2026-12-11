# 빌드 프로필 · 심볼 · 씬

## 멀티 플랫폼 빌드

Windows 64bit, Android (APK/AAB), iOS 빌드를 지원합니다.

- 산출물 이름은 `{제품명}_v{버전}[_{버전코드}]_{빌드타입}[_DEVBUILD][_DIAG]_{커밋}[_Jenkins{빌드번호}]`입니다 ([산출물 이름](build-behavior.md#산출물-이름)).
  - Windows: `<이름>/<이름>.exe`
  - Android: `<이름>.apk` · `<이름>.aab`
  - iOS: `<이름>/` Xcode 프로젝트 폴더
- 빌드 옵션은 항상 `CompressWithLz4HC`입니다.
- Development · Deep Profiling · Clean Build Cache는 체크한 경우에만 더합니다. Deep Profiling은 Development Build일 때만 적용됩니다.

## 빌드 프로필 (`HBBuildProfile`)

빌드 설정 한 벌을 `ScriptableObject` 에셋으로 저장합니다. **모든 빌드는 프로필 하나로 합니다** (프로필 없는 빌드는 없음).

- 로컬 빌드와 Jenkins(`-buildProfile`)가 같은 에셋을 씁니다. Jenkins · CLI는 버전 · 버전 코드 · Development · 빌드 플래그만 덮어쓸 수 있습니다 ([CLI 빌드](cli.md#인자)).
- Build Manager 창은 고른 프로필을 직접 편집합니다 (Undo 가능). `프로필 저장`이나 빌드 때 디스크에 씁니다.
- 창의 `+ 새 프로필`은 `Assets/Editor/HBBuild/Profiles/`에 현재 활성 플랫폼 · DEV로 만듭니다.
  - 이때 선택 설정 에셋 슬롯을 한 번 채웁니다: 기본 위치(`Assets/Editor/HBBuild/…`)에 있으면 그것, 없으면 프로젝트에 하나뿐일 때 그것.

| 필드 | 설명 |
|---|---|
| `TargetPlatform` | `PC`(StandaloneWindows64) · `Android` · `iOS` |
| `BuildType` | `DEV` · `QA` · `LIVE` |
| `Version` | 앱 버전 (`PlayerSettings.bundleVersion`) |
| `VersionCode` | Android `versionCode` / iOS `buildNumber`. 기본 빈 값 |
| `DevBuild` · `DeepProfile` · `CleanBuild` | Development Build · Deep Profiling Support · Clean Build Cache |
| `AutoConnectProfiler` | Development Build일 때 플레이어가 에디터 Profiler에 자동 연결 |
| `IsAab` | Android 전용. 켜면 `.aab`, 끄면 `.apk` |
| `ZipPackage` | PC 전용. 빌드 폴더를 ZIP으로 압축 |
| `ProvisionUUID` | iOS 전용. 값이 있으면 자동 서명을 끄고 이 Provisioning Profile로 수동 서명 ([iOS 서명](ios.md#ios-서명)) |
| `ProvisionType` | iOS 전용. `Distribution`(기본) · `Development` · `Automatic`은 `ProvisionUUID`가 있을 때의 서명 종류, `AutoSign`은 UUID 없이 자동 서명 |
| `Scenes` | 비우면(공백 항목만 있어도) Build Settings의 활성 씬 |
| `SceneDefineAsset` · `ProjectDefineAsset` | 선택 설정 에셋. 비우면 쓰지 않습니다 (기본 위치 · 프로젝트에서 찾지 않음) |
| `XcodeSettingsAsset` | iOS 전용 선택 설정 에셋 ([iOS Xcode 설정](ios.md#ios-xcode-설정)). 규칙은 위와 같음 |
| `CustomEntries` | 커스텀 스텝에 넘길 Key-Value (`BuildContext.CustomData`). 창에는 없고 Inspector에서 편집합니다 |
| `DisabledStepIds` | 이 프로필에서 끌 스텝 ID. Build Manager 창의 체크박스로 편집 |
| `FlagValues` | [빌드 플래그](#빌드-플래그) 값 (이름 · 값). 목록에 없는 플래그는 false. Build Manager 창의 체크박스로 편집 |
| `LiveToolIds` | LIVE 전용. 이번 LIVE 빌드에 넣을 툴 ([툴 심볼 표](#툴-심볼-표)의 ToolId). 넣으면 산출물 이름에 `_DIAG`. LIVE가 아니면 쓰이지 않습니다 |

- 출력 경로는 프로필 필드가 아닙니다. 항상 `BuildOutput/<Target>`입니다 ([출력 경로](build-behavior.md#출력-경로)).
- 선택 설정 에셋 슬롯이 깨진 참조(Missing, 에셋 삭제)면 빌드가 실패합니다. 다시 넣거나 비우세요.
- `CustomEntries`에 HB_Build가 쓰는 키(`SceneDefine` · `ProjectDefine` · `ProvisionUUID` · `ProvisionType` · `XcodeSettings` · `XcodeSettings.Snapshot`)를 쓰면 빌드가 실패합니다.

## 환경별 심볼 관리 (`ProjectDefine`)

빌드 타입(`DEV` · `QA` · `LIVE`)과 플랫폼 종류(`PC` · `MOBILE`)별 Scripting Define Symbols를 `ScriptableObject`로 관리합니다.

- 기본 위치는 `Assets/Editor/HBBuild/DefineContainer.asset`입니다.
- `MOBILE` 항목은 Android · iOS가 같이 씁니다.

| 필드 (`Container` 항목마다) | 설명 |
|---|---|
| `BuildType` | `DEV` · `QA` · `LIVE` |
| `PlatformType` | `PC`(Windows) · `MOBILE`(Android · iOS). `NONE`은 쓰지 않습니다 |
| `DefineArr` | 적용할 심볼 목록. 빈 목록이면 심볼을 모두 지웁니다 |

심볼은 `PlayerSettings.SetScriptingDefineSymbols`로 빌드 타깃 그룹에 씁니다 (빌드 뒤 복원).
실패 조건은 [전처리기 심볼](build-behavior.md#전처리기-심볼)에 있습니다.

툴(HB_Cheat · HB_PerfTools · HB_InGameConsole)의 심볼은 아래 [툴 심볼 표](#툴-심볼-표)로 관리합니다. 표를 등록하지 않으면 지금처럼 DefineContainer · Player Settings가 정합니다.

## 툴 심볼 표

툴마다 DEV · QA × PC · MOBILE에서 빌드 심볼을 켤지 정하는 표입니다. 툴이 늘어도 DefineContainer 항목마다 툴 심볼을 넣고 뺄 필요가 없습니다.

- 툴이 자기 심볼을 HB_Build에 선언합니다 (`IToolDefineProvider`). HB_Build 1.2.0 이상이 UPM 패키지로 설치돼 있을 때만 툴의 연동 어셈블리가 컴파일됩니다 (`versionDefines`).
  - HB_Cheat 2.1.0 · HB_PerfTools 1.3.0 · HB_InGameConsole 1.6.0부터 선언합니다.
- Build Manager 창 맨 위 '툴 심볼'에서 표를 만들거나(`표 만들기…`) 기존 표를 등록합니다. 프로필이 없어도 됩니다.
  - 표 에셋은 `Assets/` 안 아무 곳에 둘 수 있습니다. `Resources` 폴더 안은 안 됩니다 (플레이어에 들어감).
  - 등록은 `EditorBuildSettings` config object(`com.hb.custombuild.tool-defines`)라 `ProjectSettings/EditorBuildSettings.asset`에 남습니다. 프로젝트를 저장해야 파일에 써지므로 등록 · 해제 때 프로젝트 저장(Save Project)도 같이 합니다 — 확인 창에서 묻습니다.
- 표 칸은 편집하면 바로 표 파일에 저장합니다 (Undo 가능, 되돌린 값도 저장).
- 툴 행이 없으면 선언의 기본값(세 툴 모두 켬)으로 계산합니다. 툴을 설치하면 에디터가 행과 소유 심볼을 표에 적습니다.
- 툴 패키지를 지워도 행은 남고, 그 툴의 옛 심볼은 계속 빌드에서 뺍니다 ('설치 안 됨' · `행 지우기`).

| 툴 | ToolId | 심볼 | LIVE |
|---|---|---|---|
| HB_Cheat | `com.hb.cheat` | `HB_CHEAT` (+ `HB_CHEAT_HAS_CONSOLE`) | 금지 |
| HB_PerfTools | `com.hb.perftools` | `HB_PERF` (+ `HB_PERF_HAS_HLOG`) | 예외 허용 |
| HB_InGameConsole | `com.hb.ingameconsole` | `USE_HLOG` | 예외 허용 |

빌드할 때 (심볼 설정 스텝):

- 바탕 심볼(DefineContainer 항목, 없으면 지금 Player Settings)에서 툴 심볼을 모두 빼고, 표에서 켠 툴 심볼을 넣습니다.
  - DefineContainer에 툴 심볼이 남아 있으면 빼고 경고합니다. Player Settings 바탕이면 경고 없이 뺍니다 (툴 창의 `Turn On`은 에디터용).
- LIVE는 표에 칸이 없습니다. 프로필의 'LIVE 진단 툴'(`LiveToolIds`)에 넣은 '예외 허용' 툴만 켭니다 → [LIVE 진단 빌드](build-behavior.md#live-진단-빌드).

| 조건 | 결과 |
|---|---|
| 등록된 표 에셋이 없음 (지워짐) · `Assets/` 밖 · `Resources` 안 | 모든 빌드 실패 |
| DefineContainer LIVE 항목에 금지 툴 심볼 (`HB_CHEAT` 등) | LIVE 실패 (표 등록과 무관) |
| 표 미등록인데 LIVE 진단 툴이 있음 · 목록에 설치 안 된 · 금지 툴 | 실패 |
| 표 적용 빌드의 선언 오류 · 표 행 오류 (같은 툴 행 여럿 등) | 실패 |
| 표 적용 빌드에서 Unity Build Profile · `extraScriptingDefines` · 뒤 스텝이 표에서 끈 툴 심볼을 켬 | 실패 (표에서 켜세요) |
| 사전 스텝이 빌드 타입 · LIVE 진단 툴 목록을 바꿈 | 실패 |
| 표 등록 + DEV · QA 프로필이 심볼 설정 스텝을 끔 | 경고만 (표 적용 안 됨, 창에 표시) |
| 표 미등록 | 지금까지와 같음 (위 LIVE 금지 심볼 검사만 추가) |

- `HB_IGC_INCLUDE` 환경 변수(콘솔 설정 사본만 넣음)는 심볼이 아니라 검사하지 않습니다.

### 업그레이드

- HB_Build 1.2.0을 먼저 올리고 툴을 올립니다. 툴만 먼저 올리면 연동이 꺼진 채 컴파일됩니다 (오류 없음, 툴 창에 안내).
- **깨지는 변경**: HB_Build 1.2.0 + HB_Cheat 2.1.0이면 DefineContainer LIVE 항목에 `HB_CHEAT` · `HB_CHEAT_HAS_CONSOLE`이 있을 때 표 등록과 무관하게 LIVE 빌드가 실패합니다. 항목에서 지우세요.
- HB_Cheat 2.1.0은 치트 창에서 켜고 끌 때 DefineContainer 항목을 더 이상 고치지 않습니다. 빌드 심볼은 툴 심볼 표(또는 표 미등록이면 DefineContainer 직접 편집)로 정합니다.
- 연동 조건은 HB_Build가 UPM 패키지(git URL · `file:`)로 설치돼 있는지입니다 (`versionDefines`가 `com.hb.custombuild` 패키지 판을 봅니다). HB_Build를 Assets 안에 두면 연동되지 않습니다.
- 표를 등록하면 DEV · QA 칸의 `HB_CHEAT`가 기본으로 켜집니다. Development Build가 아닌 DEV · QA 빌드는 HB_Cheat 릴리즈 가드(`Treat Non Development As Release`, 기본 켬)에 걸려 실패하니, 그런 칸은 표에서 끄거나 HB_Cheat 설정을 바꾸세요.

## 빌드 플래그

빌드마다 켜고 끄는 bool 값입니다 (예: `BuiltInTable`). 켠 플래그의 심볼을 빌드에 넣고, 커스텀 스텝은 값을 읽어 설정을 바꿀 수 있습니다.

- 플래그는 프로젝트에 하나인 정의 에셋(`HBBuildFlagSettings`)에 적습니다. 정의 편집은 그 에셋의 Inspector에서 합니다.
  - Build Manager 창 '빌드 플래그'에서 정의를 만들거나(`정의 만들기…`) 기존 정의를 등록합니다. 툴 심볼 표처럼 `EditorBuildSettings` config object(`com.hb.custombuild.build-flags`)로 등록하고, `Assets/` 안 · `Resources` 밖에 둡니다.
- 값은 프로필마다 정합니다 (창의 체크박스, `FlagValues`). CLI `-buildFlags` · Jenkins `FLAG_<이름>`이 덮어씁니다 ([CLI 빌드](cli.md#인자) · [Jenkins](jenkins.md#파라미터)).

| 정의 필드 | 설명 |
|---|---|
| `Name` | 영문자로 시작, 영문 · 숫자 · `_`. 대소문자 무시로 겹치면 안 됨 |
| `Symbol` | 켜면 넣을 Scripting Define Symbol. 비우면 심볼 없이 값만 (커스텀 스텝용) |
| `Description` | 창 · Jenkins 파라미터 설명 |

빌드할 때:

- 심볼 설정 스텝 마지막에 모든 플래그 심볼을 빼고 켠 플래그의 심볼을 넣습니다 (DefineContainer · 툴 심볼 표 결과 위에).
  - DefineContainer 항목에 플래그 심볼이 있으면 플래그 값이 이기고 경고합니다.
- 커스텀 스텝은 `context.GetFlag("BuiltInTable")`로 읽습니다 ([빌드 스텝](build-steps.md#buildcontext)). 값은 바꿀 수 없습니다.

| 조건 | 결과 |
|---|---|
| 등록된 정의 에셋이 없음 · `Assets/` 밖 · `Resources` 안 | 모든 빌드 실패 |
| 정의 오류 (이름 · 심볼 형식, 중복, 툴 심볼과 같은 심볼 — 툴 심볼 표의 설치 안 된 툴 심볼 포함) | 모든 빌드 실패 |
| 프로필에 정의에 없는 이름 | LIVE · 배치 실패, 로컬 DEV · QA 경고 (창에서 `제거`) |
| 프로필에 같은 이름 두 번 | 실패 |
| 심볼 설정 스텝을 끈 프로필에서 심볼 있는 플래그가 켜짐 | 실패 |
| 심볼 설정 스텝을 끈 프로필에서 꺼진 플래그의 심볼이 Player Settings에 남아 있음 | 경고 (심볼은 그대로 들어감) |
| 뒤 스텝 · Unity Build Profile · `extraScriptingDefines`가 플래그 심볼을 값과 다르게 바꿈 | 실패 |
| LIVE에서 CLI · Jenkins가 프로필 값과 다르게 덮어씀 | 경고 (Jenkins UNSTABLE) |

## 환경별 씬 제외 (`SceneDefine`)

빌드 타입마다 빌드에서 뺄 씬을 정합니다.

- 기본 위치는 `Assets/Editor/HBBuild/SceneDefine.asset`입니다.
- 프로필 슬롯이 비어 있으면 건너뜁니다.

| 필드 (`Data` 항목마다) | 설명 |
|---|---|
| `Type` | `DEV` · `QA` · `LIVE` (새 에셋은 세 항목으로 시작) |
| `IgnoreSceneList` | 뺄 씬 경로 (예: `Assets/Scenes/Debug.unity`). 씬 목록의 경로와 대소문자 무시로 비교합니다 |
