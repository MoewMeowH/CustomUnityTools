# Custom Unity Tools

Unity 프로젝트 개발 생산성, 로깅, 최적화, 자동화 및 QA 검증을 위한 커스텀 패키지 도구 모음입니다.  
각 툴은 Unity Package Manager (UPM)의 Git URL을 통해 프로젝트에 독립적으로 임포트하여 사용할 수 있습니다.

## 저장소의 의의

AI 에 익숙해지고 익숙해지는 김에 평소 필요하다 느꼈던 툴이나 만들까? 가 점점 커져버림 
오케스트레이션을 구축하면서 방향과 위험사항, 사용 사례등을 내가 정리하고 그에 대한 생성을 오케스트레이션이 함

---

## 도구 목록

| 도구 | 패키지 | 버전 | 한 줄 설명 |
| :--- | :--- | :---: | :--- |
| [HB_InGameConsole](Assets/Tools/HB_InGameConsole/README.md) | `com.hb.ingameconsole` | 1.3.0 | 런타임 인게임 콘솔과 `HLog` 로깅 · Watch · Report |
| [HB_Cheat](Assets/Tools/HB_Cheat/README.md) | `com.hb.cheat` | 2.0.1 | 개발 · QA용 치트 패널과 Unity CLI 자동화 |
| [HB_E2String](Assets/Tools/HB_E2String/README.md) | `com.hb.e2string` | 1.0.0 | 할당 없는 Enum ↔ 문자열 변환 Source Generator |
| [HB_Build](Assets/Tools/HB_Build/README.md) | `com.hb.custombuild` | 1.4.0 | 멀티 플랫폼 빌드 매니저와 Jenkinsfile 생성기 |
| [HB_TestFrameworkHelper](Assets/Tools/HB_TestFrameworkHelper/README.md) | `com.hb.testframeworkhelper` | 1.0.0 | 인스펙터 슬롯 · 에셋 건강 검사 QA 헬퍼와 테스트 작성 도우미 |
| [HB_ScreenRecorder](Assets/Tools/HB_ScreenRecorder/README.md) | `com.hb.screenrecorder` | 1.0.0 | GameView 녹화 · 스크린샷과 진단 데이터 덤프 |
| [HB_FrameInspector](Assets/Tools/HB_FrameInspector/README.md) | `com.hb.frameinspector` | 1.0.0 | 오버드로우 · 프레임 시간 · 패스별 GPU · 렌더 그래프 리포트, 전후 비교 · 회귀 검사, AI용 내보내기 |
| [HB_PerfTools](Assets/Tools/HB_PerfTools/README.md) | `com.hb.perftools` | 1.1.0 | 실기기 · QA 빌드용 성능 블랙박스 — 60초 링 · 히치 자동 저장 · ATrace 마커 · 비정상 종료 표시 · 뷰어 · adb 가져오기 · HTML / report.md · 메모리 인구 조사 · Android 발열 · 메모리 신호 · PC 원격 명령 · 실시간 감시 |
| [HB_CrashSymbolicator](Assets/Tools/HB_CrashSymbolicator/README.md) | `com.hb.crashsymbolicator` | 1.0.0 | Android 네이티브 크래시 스택을 BuildId로 찾은 심볼 보관본과 NDK llvm-symbolizer로 풀기 |
| [HB_WatermarkCheck](Assets/Tools/HB_WatermarkCheck/README.md) | `com.hb.watermarkcheck` | 0.1.0 | 그림에 남은 AI 워터마크(✦)를 찾아 로그로 알림 |

도구 이름을 누르면 상세 문서로 갑니다. 도구마다 할 수 있는 일은 [도구별 기능](#도구별-기능)에 있습니다.

---

## 설치

1. Unity 에디터 메뉴에서 **Window > Package Manager**를 엽니다.
2. 왼쪽 위 `+` 버튼을 누르고 **`Add package from git URL...`**을 고릅니다.
3. 아래 URL 중 원하는 도구의 URL을 붙여 넣고 **`Add`**를 누릅니다.

```text
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_InGameConsole
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_Cheat
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_E2String
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_Build
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_TestFrameworkHelper
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_ScreenRecorder
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_FrameInspector
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_PerfTools
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_CrashSymbolicator
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_WatermarkCheck
```

- 지원 버전은 **Unity 6.3 (6000.3) 이상**입니다.
- 버전을 고정하려면 URL 끝에 `#<태그>` 또는 `#<전체 40자 커밋 해시>`를 붙입니다.
  짧은 해시(예: `#869e2614`)는 UPM이 받지 않습니다.
  ```text
  https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_Cheat#<40자 커밋 해시>
  ```
- 버전을 고정하지 않으면 처음 설치할 때의 커밋이 `packages-lock.json`에 고정됩니다.
  그 뒤로는 자동으로 올라가지 않습니다.

---

## 도구별 기능

### HB_InGameConsole

- UI Toolkit 기반 런타임 인게임 콘솔과 고성능 `HLog` 로깅 · Watch · Report 툴킷입니다.
- 다중 채널 필터링, 실시간 람다 Watch를 지원합니다.
- 조건부 Pause(`BreakWhen` · `ReportWhen`)와 스냅샷 리포트를 남깁니다.
- 에디터 콘솔 창에서 로그 여러 줄을 선택해 복사할 수 있습니다.
- `USE_HLOG` 심볼 하나로 호출까지 제거합니다.
  처음 설치하면 `USE_HLOG`를 자동으로 켜고, 릴리즈 빌드에 켜져 있으면 경고합니다.

### HB_Cheat

- UI Toolkit 기반 개발 · QA용 치트 패널입니다 (모바일 우선).
- 치트는 어트리뷰트로 정의하고, 서버 치트 문자열을 조합해 전송합니다.
- 릴리즈 빌드에서는 엄격하게 제외됩니다.
- Unity CLI 자동화(`cheat` 그룹 명령, JSON 결과)를 지원합니다.
- InGameConsole이 있으면 콘솔 탭으로 들어갑니다.

### HB_E2String

- Roslyn Source Generator로 Enum ↔ 문자열 변환을 할당 없이(Zero-Allocation) 만듭니다.
- 관리용 에디터 창이 있습니다.

### HB_Build

- 멀티 플랫폼 커스텀 빌드 매니저입니다.
  빌드 프로필, 확장 가능한 빌드 스텝, 환경별 심볼, 씬 제외, iOS Xcode 설정 에셋을 다룹니다.
- Jenkins CI/CD 파이프라인(Groovy Jenkinsfile)을 생성합니다.
  소스는 job의 SCM으로 받거나, 빌드 PC의 고정 작업 폴더를 git으로 갱신해 받습니다.
- 빌드 뒤 설정을 복원하고, LIVE 검증 · 경고 파일을 남기고, 빌드 중 바뀐 파일을 보고합니다.
- 산출물 이름에 커밋 해시와 Jenkins 빌드 번호를 붙여, 이름만으로 어느 빌드인지 찾을 수 있습니다.
- 로컬 빌드 전에 작업 폴더를 현재 커밋 상태로 되돌리는 옵션이 있습니다 (커밋 안 한 변경 없는 빌드).
- Android 빌드마다 크래시 심볼(symbols.zip)과 BuildId 목록을 모으고, 공유 폴더 복사 · Google Drive 업로드 · 직접 짠 스텝으로 보관합니다.

### HB_TestFrameworkHelper

- 프리팹 인스펙터 슬롯 누락(`[NeedSlotNullCheck]`)과 Missing Script를 검증하는 QA 헬퍼입니다.
- 검증 시점은 컴파일(분석기) · 테스트(Test Runner) · 빌드(HB_Build 빌드 스텝)입니다.
- 에셋 건강 검사로 씬 · ScriptableObject · 머티리얼 · 일반 Missing 참조까지 넓혀 검사합니다 (Project Settings에서 검사마다 켜고 끔).
- 에디터 검사 창이 있습니다.
- 테스트 작성 도우미(`TestScope` · `HBTestFixture` · `HBAssert` · `HBWait` · 임시 폴더 · 임시 씬)로 테스트 준비 · 정리 코드를 줄입니다.

### HB_ScreenRecorder

- Unity Recorder 기반으로 GameView 화면을 MP4로 녹화하고 스크린샷을 찍습니다.
- 녹화 · 캡처 때 시스템 진단 데이터와 로그를 자동으로 덤프하는 QA 도구입니다.

### HB_FrameInspector

- 에디터 Play 모드에서 버튼 한 번으로 오버드로우 · 프레임 시간(CPU/GPU) · 렌더 패스별 GPU 시간 · 렌더링 · 메모리 카운터 · 드로우 목록 · 셰이더 정보 · 렌더 그래프 지표(URP 17.7+)를 모아 창에 보여 줍니다. 선택하면 Profiler 녹화(`profiler.data`)도 함께 남깁니다.
- 저장하면 `report.md` · `report.json` · 오버드로우 색 그림이 남고, `report.md`는 다른 AI에게 그대로 넘겨도 읽히게 뜻 · 단위 · 한계를 함께 적습니다 ([AI용 복사] 버튼).
- 저장된 리포트 두 개를 비교해 `compare.md`(나빠진 것 · 좋아진 것 · 조건 차이)를 만들고, 기준 리포트 · 허용치로 성능 회귀를 검사하는 API(`FrameReportComparer.Check`)가 있습니다.
- 스크립트 · AI 에이전트용 입구 `FrameInspectorApi.CaptureAndSaveAsync()` · `CompareAndSave()`가 있습니다.

### HB_PerfTools

- `HB_PERF` 심볼 하나로 켜는 성능 블랙박스입니다. Development · QA 릴리즈 빌드 모두에서 동작하고, 꺼지면 `Perf.*` 호출까지 컴파일에서 빠집니다.
- 최근 60초를 전 해상도로 메모리에 두고 1초 요약을 파일에 흘려 씁니다. 히치가 나면 앞 5초 · 뒤 3초 프레임과 작은 스크린샷을 자동 저장합니다.
- `Perf.Mark` · `BeginScope/EndScope`(아무 스레드)는 Android에서 NDK ATrace로도 나가 Perfetto 타임라인에 보입니다. `Perf.SaveNow(메모)`로 지금 60초를 저장합니다 (HB_Cheat 샘플 제공).
- 강제 종료 · 크래시 뒤 다음 실행에서 "비정상 종료"를 표시합니다.
- 에디터 뷰어(`Tools > HB > Perf Tools > Viewer`)로 타임라인 · 히치 상세 · 이벤트를 보고, Android 기기 세션은 adb로 가져옵니다. 세션을 단독 HTML 한 장 · AI용 report.md로 내보냅니다.
- 씬 전환 뒤 · `Perf.Census(라벨)`로 메모리 인구 조사를 남기고 같은 라벨끼리 늘어난 객체(누수 후보)를 비교합니다. Android에서는 발열 상태 · 발열 여유 · 시스템 메모리 · 배터리를 1초 요약에 같이 기록합니다.
- 개발 빌드에서는 PC가 adb로 붙어 실행 중에 저장 · 인구 조사 · 메모리 스냅샷을 명령하고, Python 감시 스크립트가 1초 요약을 실시간으로 읽어 메모리 증가 · 과부하 때 자동으로 저장합니다.

### HB_CrashSymbolicator

- logcat · tombstone · Play Console의 네이티브 스택을 붙여 넣으면 크래시 줄의 BuildId로 그 빌드의 심볼 보관본을 찾아 함수 이름 · 파일:줄로 풉니다.
- 보관본은 HB_Build가 남기는 `manifest.json` + symbols.zip 폴더이고, 공유 폴더 · Drive for desktop 폴더를 검색 폴더로 넣을 수 있습니다.
- BuildId가 맞는 보관본이 없으면 다른 빌드 심볼로 풀지 않고 없다고 표시합니다.

### HB_WatermarkCheck

- 프로젝트에 들어온 그림에 눈에 보이는 AI 워터마크(✦)가 남아 있으면 콘솔에 경고를 남깁니다. 가져오기를 막거나 그림을 고치지 않습니다.
- 파일 안의 AI 생성 기록(C2PA)과 ✦ 모양 점수를 함께 봅니다.
- 그림을 가져올 때 그 그림만 검사하고(메뉴로 끌 수 있음), 메뉴로 전체를 검사할 수도 있습니다.

---

## 도구 간 연동

모두 선택 사항입니다. 상대 패키지가 없으면 그 연동만 빠지고 나머지는 그대로 동작합니다.

| 도구 | 함께 쓰는 패키지 | 연동 내용 |
| :--- | :--- | :--- |
| HB_Cheat | `com.hb.ingameconsole` | 치트 패널이 인게임 콘솔의 `Cheat` 탭으로 들어감 |
| HB_Cheat | `com.unity.pipeline` | Unity CLI 명령(`cheat list` · `cheat run` 등). 1.0.0-pre.1 이상 |
| HB_ScreenRecorder | `com.hb.ingameconsole` | 녹화 · 스크린샷 진단 파일에 HLog 기록을 함께 덤프 (리플렉션, 컴파일 참조 없음) |
| HB_TestFrameworkHelper | `com.hb.custombuild`(HB_Build) | 빌드 시작 전에 켜진 검사(프리팹 슬롯 · 에셋 건강 검사)를 실제 빌드 씬으로 도는 스텝이 더해짐 |
| HB_TestFrameworkHelper | `com.unity.test-framework` | 프리팹 · 에셋 건강 검사 테스트가 Test Runner에 보이고, 테스트 작성 도우미를 쓸 수 있음 (설치한 프로젝트는 `testables` 등록 필요) |
| HB_InGameConsole | HB_Build | DefineContainer의 LIVE 항목에서 `USE_HLOG`를 빼면 출시 빌드에서 HLog가 꺼짐 (켜진 채 릴리즈 빌드하면 InGameConsole이 경고) |
| HB_FrameInspector | `com.unity.render-pipelines.universal` | URP가 활성 파이프라인이면 오버드로우를 잼 (없으면 오버드로우 절만 빠짐) |
| HB_FrameInspector | `com.unity.pipeline` | 함께 저장한 `profiler.data`를 Unity CLI `diagnostics profiler_session`(1.0.0 이상)으로 열어 함수 단위 CPU 원인 분석 (컴파일 참조 없음) |
| HB_PerfTools | `com.hb.ingameconsole` | HLog 경고 · 오류를 성능 세션 이벤트로 남김 (콘솔이 Assets 안이면 `HB_PERF_HAS_HLOG` 함께) |
| HB_PerfTools | `com.hb.cheat` | 샘플 Import로 치트 `Perf/Save Now` |
| HB_PerfTools | HB_Build | DEV · QA DefineContainer 항목에 `HB_PERF`를 넣고 LIVE에서 빼기 (LIVE와 같이 켜지면 빌드 때 경고) |
| HB_CrashSymbolicator | HB_Build | HB_Build가 Android 빌드마다 남기는 심볼 폴더(`manifest.json` 형식)를 읽음 (컴파일 참조 없음) |

Unity CLI 명령을 새로 만들 때는 [CLI 명령 규칙](CLI_COMMANDS.md)을 따릅니다.

---

## 분석기 · 생성기 소스

패키지 안의 Roslyn dll을 만드는 소스는 `Assets` 밖에 있습니다. 패키지를 설치해 쓰기만 할 때는 필요 없습니다.

| 폴더 | 종류 | dll이 들어가는 패키지 |
| :--- | :--- | :--- |
| [EString](EString/README.md) | 소스 생성기 | `HB_E2String` |
| [UnityTestFrameWorkChecker](UnityTestFrameWorkChecker/README.md) | 분석기 · 코드 수정 | `HB_TestFrameworkHelper` |

빌드에는 .NET SDK 6 이상이 필요합니다. 소스를 고친 뒤 패키지의 dll을 바꾸는 방법은 각 폴더의 문서에 있습니다.

---

## 라이선스

본 저장소의 모든 도구는 상업적 및 비상업적 프로젝트에서 자유롭게 사용할 수 있습니다.
