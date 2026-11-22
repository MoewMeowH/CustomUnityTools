# HB_PerfTools

실기기 · 긴 플레이에서 늘 켜 두는 가벼운 성능 녹화기(블랙박스)입니다. Unity 6.3 이상 (6 / 7).
Unity Profiler를 대신하지 않습니다. "문제가 난 그 순간"을 남겨 두는 것이 목적입니다.

| 할 수 있는 일 | 절 |
|---|---|
| 최근 60초를 전 해상도로 메모리에 두고, 1초 요약을 파일에 흘려 씀 | [기록되는 것](#기록되는-것) |
| 히치가 나면 앞 5초 · 뒤 3초 프레임과 작은 스크린샷을 자동 저장 | [히치](#히치) |
| `Perf.Mark` · 스코프 이벤트를 기록하고 Android ATrace(Perfetto)로도 내보냄 | [API](#api) |
| `Perf.SaveNow(메모)`로 지금 60초를 저장 (QA 버튼은 HB_Cheat 샘플) | [API](#api) · [HB_Cheat 샘플](#hb_cheat-샘플) |
| 강제 종료 · 크래시 뒤 다음 실행에서 "비정상 종료" 표시 | [비정상 종료](#비정상-종료) |
| `HB_PERF` 심볼 하나로 켜고 끔 (꺼지면 호출까지 컴파일에서 빠짐) | [켜기 · 끄기](#켜기--끄기) |

> 지금 판(0.1.0)은 1단계(녹화 코어)입니다. 에디터 뷰어 · adb 가져오기 · HTML · report.md는 2단계,
> 메모리 인구 조사(`Perf.Census`) · Android 발열 · 메모리 신호는 3단계에서 들어옵니다.

---

## 설치

```text
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_PerfTools
```

버전을 고정하려면 URL 끝에 `#<태그>` 또는 `#<전체 40자 커밋 해시>`를 붙입니다.

UPM 패키지는 읽기 전용입니다. 설정 에셋은 프로젝트 `Assets/Editor/HBPerfTools/`에 만듭니다.

### 선택 패키지

필수 의존 패키지는 없습니다.

| 패키지 | 켜지는 심볼 | 켜지는 기능 |
|---|---|---|
| `com.hb.ingameconsole` | `HB_PERF_HAS_HLOG` | HLog 경고 · 오류를 세션 이벤트로 (`HB.Perf.InGameConsole`) |

- 콘솔이 UPM 패키지가 아니라 `Assets` 안에 있으면 `versionDefines`가 걸리지 않습니다. 이때는 설정 창이 `HB_PERF`를 켜고 끌 때 `HB_PERF_HAS_HLOG`도 함께 넣고 뺍니다.

---

## 켜기 · 끄기

1. `Tools > HB > Perf Tools > Settings`를 엽니다.
2. **Recording Define**에서 플랫폼별 `Turn On`을 누릅니다. 심볼은 `HB_PERF` 하나입니다.
   - Development 빌드와 QA용 릴리즈(Development 아님) 빌드 모두에서 녹화합니다.
   - 활성 Build Profile의 Scripting Defines에 `HB_PERF`가 있으면 플랫폼 줄을 꺼도 그 프로필 빌드에서는 켜져 있습니다 (창에 경고).
3. 설정 에셋이 없으면 코드 기본값으로 녹화합니다. `Create Settings Asset`을 누르면 `Assets/Editor/HBPerfTools/HBPerfSettings.asset`이 생깁니다.
   - Editor 폴더라 빌드에 들어가지 않습니다. `HB_PERF`가 켜진 빌드에서만 빌드 처리기가 임시 `Resources` 사본을 만들어 넣고, 빌드가 끝나면(실패 포함) 지웁니다. `PlayerSettings`는 바꾸지 않습니다.
4. 에디터 Play Mode에서는 기본으로 녹화하지 않습니다. 설정의 `Record In Editor Play Mode`를 켜면 녹화합니다.

`HB_PERF`가 꺼지면:
- `Perf.*` 호출은 `[Conditional("HB_PERF")]`라 호출과 인자 계산이 모두 컴파일에서 빠집니다.
- 녹화 코드(`HB.Perf.Runtime`)와 HLog 연동이 컴파일되지 않습니다. 남는 것은 API 어셈블리(`HB.Perf.Api`, 빈 껍데기)와 에디터 코드뿐입니다.

### 출시 빌드

빌드의 유효 심볼(플랫폼 + 활성 Build Profile)에 `HB_PERF`와 `LIVE`가 **둘 다** 있으면 빌드 시작 때 경고합니다. 빌드는 막지 않습니다.
- Development가 아닌 것만으로는 경고하지 않습니다 (QA 릴리즈 빌드가 정상 사용).
- 출시 빌드를 `LIVE` 심볼로 표시하지 않는 팀은 경고가 뜨지 않습니다.

### HB_Build를 쓸 때

HB_Build는 빌드 때 DefineContainer 항목으로 심볼을 정합니다. 설정 창의 `Turn On`은 플랫폼 심볼만 바꾸므로 HB_Build 빌드에는 반영되지 않습니다.
- 녹화할 DEV · QA 항목에 `HB_PERF`를 넣고, LIVE 항목에서는 뺍니다.
- 콘솔(HB_InGameConsole)이 `Assets` 안에 있으면 `HB_PERF_HAS_HLOG`도 같은 항목에 넣어야 HLog 연동이 들어갑니다.

---

## API

```csharp
using HB.Perf;

Perf.Mark("BossSpawn");              // 순간 표시 (아무 스레드)
Perf.BeginScope("LoadInventory");    // 같은 스레드에서 EndScope와 짝 (아무 스레드, 깊이 32)
Perf.EndScope();
Perf.SaveNow("상점 열 때 끊김");     // 최근 60초 + 메모 저장 (메인 스레드)
Perf.Census("AfterLobby");           // 메모리 인구 조사 (메인 스레드) — 3단계에서 동작
```

- **스레드**: `Mark` · `BeginScope` · `EndScope`는 아무 스레드에서나 부를 수 있습니다. `SaveNow` · `Census`는 메인 스레드 전용이며, 다른 스레드에서 부르면 무시하고 세션에 한 번 경고합니다.
- **문자열**: 상수 문자열을 권장합니다. 보간 문자열(`$"..."`)은 `HB_PERF`가 켜진 빌드에서 호출하는 쪽에 할당을 만듭니다. 녹화기는 받은 문자열 참조만 들고 자르기(256자)는 쓰기 스레드에서 합니다.
- **시작 전 호출**: 녹화는 첫 씬 로드 직전(`BeforeSceneLoad`)에 시작합니다. 그 전에 부른 것은 기록되지 않습니다.
- **스코프**: `EndScope()`는 인자가 없어 "다른 스레드에서 닫으려 한 것"을 알 수 없습니다. 감지할 수 있는 불균형만 남깁니다.
  - 깊이 32를 넘으면 스택에 넣지 않고 `scope_overflow`를 한 번 남깁니다. 넘친 만큼의 `EndScope`는 상위 스코프를 닫지 않습니다.
  - 빈 스택에서 `EndScope` → `scope_unmatched_end`.
  - 예외로 닫히지 않은 스코프는 `SaveNow` · 히치 스냅샷 · 세션 종료 때 열린 스코프 목록(`exceptionSeen` 표시)에 남습니다. 여러 프레임에 걸친 스코프는 프레임 경계에서 강제로 닫지 않습니다.
  - 닫히지 않은 스코프는 회수하지 않습니다. 같은 스레드에서 32개가 쌓이면 그 세션 동안 그 스레드의 스코프가 기록되지 않으므로, 예외가 날 수 있는 구간은 `try/finally`로 닫으세요.

```csharp
Perf.BeginScope("LoadInventory");
try { LoadInventory(); }
finally { Perf.EndScope(); }
```
- **SaveNow**: 앞 요청을 아직 쓰는 중이면 거절합니다(`rejected_busy`, 메모는 합치지 않음). 결과는 `events.ndjson`의 `manual_save`(`accepted` → `written` / `failed:…`)로 확인합니다.

### Android ATrace

Android 플레이어에서는 `Perf.Mark`(시작 즉시 끝) · 스코프(같은 스레드 시작/끝) · 히치(`HBPerf.Hitch`) · 씬 전환 · `SaveNow`가 NDK `ATrace_*`로도 나갑니다. Perfetto · AGI 타임라인에서 호출한 원래 스레드에 보입니다.
- API 23 이상. 카운터(1초 평균 프레임 시간 µs · Resident KB · 히치 누계)는 API 29 이상. 미만이면 헤더 `features.androidTrace`에 "미지원"으로 남습니다.
- 트레이스가 꺼져 있으면 네이티브 호출을 하지 않습니다. 켜진 것은 프레임마다 한 번 확인하므로 켠 뒤 첫 마커까지 최대 한 프레임 늦습니다.
- 설정 `Export Android Trace`로 끌 수 있습니다.

---

## 기록되는 것

세션 폴더: `Application.persistentDataPath/HBPerf/<yyyyMMdd_HHmmss>_<id>/`
(Android: `/sdcard/Android/data/<앱 id>/files/HBPerf/`. 1단계에서는 `adb pull`로 직접 가져옵니다.)

| 파일 | 내용 |
|---|---|
| `header.json` | 스키마 판, 패키지 · Unity · 앱 판, 기기 · OS · 그래픽 API, 설정 전부, 카운터 목록과 Valid, 기능 지원 상태, 시계 기준. 정상 종료 때 `cleanExit: true` · 누락 합계로 교체 |
| `summary_1s.ndjson` | 1초마다 한 줄: 프레임 수 · 평균 · 최대 · 1% low, CPU 메인/렌더, GPU(유효 표본 수), Draw/SetPass, 메모리, GC, 히치 수, 누락, `paused` |
| `events.ndjson` | 마크 · 스코프 · 씬 · 일시정지/재개 · 품질 변경 · lowMemory · HLog · 히치 · 수동 저장 · 누락 · 쓰기 오류 |
| `hitches/<group>_<chunk>.ndjson` | 첫 줄 메타(그룹 · 청크 · 끝난 이유 · 스크린샷 상태 · 열린 스코프), 다음 줄부터 전 해상도 프레임 |
| `hitches/<group>.rgb` | 히치 스크린샷 원본 (긴 변 480px RGB24 + 머리). 2단계 뷰어가 PNG로 바꿉니다 |
| `manual/<id>.ndjson` | `SaveNow` 결과: 메모 · 담긴 초 · 열린 스코프 + 프레임 |
| `session.lock` | 시작 때 생기고 정상 종료 때 지워짐 |

- 카운터는 `ProfilerRecorder`로 릴리즈 플레이어에서 열리는 것만 씁니다. 값은 "마지막으로 끝난 측정값"이며 몇 프레임 늦은 값인지는 가정하지 않습니다 (`counterAttribution: "lastCompleted"`).
- GPU 시간은 값이 0인 프레임을 "표본 없음"으로 보고 통계에서 뺍니다 (`gpuValidN`). Frame Timing Stats는 도구가 켜지 않습니다.
- `gcUsedDelta`는 관리 힙 사용량의 순증감입니다. 할당량이 아니며 GC와 겹치면 0이나 음수가 됩니다.
- HLog 로그는 받은 시각으로 놓이고, 원래 시각은 `text2`에 문자열로 남습니다 (메인 스레드에서 늦게 전달될 수 있음).
- 저장은 전용 백그라운드 스레드가 합니다. 오래된 세션은 시작 때 폴더 단위로 지웁니다 (`Max Sessions` · `Max Storage MB`, 현재 세션 제외).
- 현재 세션의 저장 한도는 예산을 나눕니다. 큰 파일(히치 · 수동 저장 · 스크린샷)이 `Max Storage MB`를 넘으면 큰 파일만 멈춥니다 (`storage_limit`).
- 1초 기록(summary · events)도 따로 `Max Storage MB`까지 씁니다. 넘으면 Mark · 스코프 이벤트부터 버리고 누락 수만 남깁니다 (`storage_limit` text `journal` · `drop_notice` text `journal_limit`). 오류 · 씬 · 히치 · 수동 저장 이벤트와 1초 요약은 계속 씁니다.
- 그래서 한 세션은 최대 약 `Max Storage MB` × 2입니다.

### 히치

- 판정: 프레임 벽시계 간격 > max(`Hitch Absolute Ms` 50, 최근 유효 프레임 120개 중앙값 × `Hitch Multiplier` 2). 중앙값 표본이 30개 미만이면 50ms만 봅니다.
- 녹화기 자신이 큰 일을 한 프레임(스냅샷 복사 · 스크린샷), 시작 · 복귀 첫 프레임은 판정에서 뺍니다. 씬 로드 프레임은 빼지 않고 표시만 합니다.
- 중앙값 창에는 히치 프레임도 들어갑니다. 계속 느려지면 기준이 따라 올라가 히치가 그칩니다 — 지속적인 저하는 1초 요약에서 봅니다. 50ms를 넘는 프레임은 늘 히치입니다.
- 히치 그룹: 첫 히치 앞 5초부터, 히치가 이어지면 마지막 히치 뒤 3초까지. 30초를 넘으면 같은 그룹 번호로 청크를 나눠 이어 씁니다. 일시정지 · 종료가 먼저 오면 그때까지를 씁니다.
- 스크린샷: 히치 감지 **직후** 프레임을 비동기로 읽어 둡니다 (쿨다운 3초 · 세션 30장, 기기에서 인코딩하지 않음). 비동기 GPU 읽기를 못 하는 기기는 찍지 않습니다.

### 비정상 종료

- 1초 요약 · 이벤트는 1초마다 flush합니다. 강제 종료 · 크래시 때는 마지막 flush까지(최대 약 1초 손실) 남습니다. 메모리에만 있던 링 60초는 복구 대상이 아닙니다.
- 다음 실행 때 앞 세션에 `session.lock`이 남아 있으면 그 폴더에 `abnormal_exit.json`을 씁니다.
  - `backgroundEnd`: 마지막 요약 줄이 일시정지 중 — 백그라운드에서 끝남 (Android 최근 앱 밀기 등).
  - `foregroundAbnormal`: 그 밖 — 크래시 · 강제 종료 추정.
- 새 세션 `header.json`의 `previousSession`, `events.ndjson` 첫 줄 `previous_abnormal_exit`에도 남습니다.

---

## HB_Cheat 샘플

Package Manager의 HB_PerfTools 항목에서 **Samples > Perf Cheat**를 Import하면 HB_Cheat 패널에 `Perf/Save Now`(메모 입력)가 생깁니다.
- HB_Cheat 생성기는 `Assets` 밖 어셈블리의 치트를 받지 않습니다. 그래서 패키지 어셈블리가 아니라 샘플로 제공합니다. 패키지는 HB_Cheat에 의존하지 않습니다.
- `HB_CHEAT`가 켜졌을 때 컴파일됩니다 (HB_Cheat 레지스트리와 같은 조건). `HB_PERF`가 꺼져 있으면 항목은 남지만 `Perf.SaveNow` 호출이 컴파일에서 빠져 저장하지 않습니다.

---

## 설정

| 필드 | 기본값 | 뜻 |
|---|---|---|
| Record In Editor Play Mode | 끔 | 에디터 Play Mode에서도 녹화 |
| Hitch Absolute Ms | 50 | 이 값을 넘으면 늘 히치 |
| Hitch Multiplier | 2 | 최근 중앙값의 배수 |
| Ring Seconds | 60 | 메모리에 두는 최근 시간 |
| Expected Max Fps | 120 | 링 · 스냅샷 칸 크기 계산용. 실제 FPS가 더 높으면 60초보다 짧게 담기고, 담긴 초가 파일에 남습니다 |
| Hitch Pre / Post / Max Chunk Seconds | 5 / 3 / 30 | 히치 앞 · 뒤 · 청크 최대 길이 |
| Capture Hitch Screenshot | 켬 | 히치 스크린샷 |
| Screenshot Long Edge / Cooldown / Max Per Session | 480 / 3초 / 30 | |
| Census … | | 3단계 |
| Record HLog Warnings And Errors | 켬 | HLog 경고 이상을 이벤트로 |
| Export Android Trace | 켬 | ATrace 내보내기 |
| Max Sessions / Max Storage MB | 20 / 200 | 보관 세션 수 · 저장 한도 (큰 파일 · 1초 기록 각각) |

---

## 시험

`Tests/EditMode`(링 · 히치 · 1% low · 일시정지 시계 · 청크 · 큐 · 스코프 · 쓰기 · 복구 · 빌드 처리 · Play Mode 재진입)와 `Tests/PlayMode`(실제 프레임 루프)가 있습니다. 소비 프로젝트에서 돌리려면 `manifest.json`의 `testables`에 `com.hb.perftools`를 넣고 `HB_PERF`를 켭니다.
