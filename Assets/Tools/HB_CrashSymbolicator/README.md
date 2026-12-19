# HB_CrashSymbolicator

Android 네이티브 크래시 스택(logcat · tombstone · Play Console)을 붙여 넣으면, 크래시 줄의 BuildId로 그 빌드의 심볼 보관본을 찾아 함수 이름 · 파일:줄로 풉니다.

```text
#00 pc 0000000001a7173c  /data/app/…/lib/arm64/libil2cpp.so (BuildId: 0c07…)
    => il2cpp_object_new (…/il2cpp-api.cpp:1068)
```

---

## 설치

```text
https://github.com/MoewMeowH/CustomUnityTools.git?path=Assets/Tools/HB_CrashSymbolicator
```

- 패키지 이름은 `com.hb.crashsymbolicator`이고, Unity 6.3(`6000.3`) 이상을 지원합니다.
- 에디터 전용 어셈블리 `HB.CrashSymbolicator.Editor` 하나로 구성됩니다. 다른 패키지에 의존하지 않습니다.
- Android Build Support(NDK)가 설치된 에디터가 필요합니다. NDK의 `llvm-symbolizer`로 풉니다.

## 보관본

HB_Build가 Android 빌드마다 남기는 심볼 폴더를 읽습니다 ([HB_Build 크래시 심볼](../HB_Build/manual/symbols.md)).

```text
<검색 폴더>/…/<산출물 이름>/
  <산출물 이름>-<버전>-v<코드>-IL2CPP.symbols.zip
  manifest.json
```

- HB_Build를 쓰지 않아도, 같은 형식의 `manifest.json`(`"format": "hb-android-symbols"`)과 Unity symbols.zip을 두면 찾습니다.
- 공유 폴더 · Google Drive for desktop 폴더를 검색 폴더로 넣을 수 있습니다. Drive 웹에만 있는 보관본은 받아서 검색 폴더에 넣으세요.
- 공유 폴더의 manifest가 경로를 바꾸지 못하게, `symbolsZip` · 라이브러리 이름이 파일 이름이 아니거나 abi가 알려진 값(arm64-v8a · armeabi-v7a · x86 · x86_64)이 아니거나 BuildId가 hex가 아니면 그 보관본은 건너뛰고 창에 경고로 보입니다.

## 사용

`Tools > HB > Crash Symbolicator`

1. **보관본 검색 폴더**를 넣습니다. 하위 폴더의 `manifest.json`까지 찾습니다. 처음 값은 프로젝트의 `BuildOutput`입니다 (에디터 설정에 저장, 프로젝트 공통).
2. 크래시 로그를 붙여 넣고 **풀기**를 누릅니다.
3. 결과에서 풀린 줄 끝에 `=> 함수 (파일:줄)`이 붙습니다. 인라인된 함수는 `←`로 잇습니다. **복사** · **저장…**으로 가져갑니다.

- 줄 해석: `#NN pc <주소> <경로>.so … (BuildId: …)`. 앞 공백 · `0x` 유무 · 전체 경로 · `base.apk!lib….so` · BuildId 없는 줄을 받습니다. abi는 경로(`/lib/arm64/`) 또는 로그의 `ABI: 'arm64'`에서 얻습니다.
- 로그 줄에 BuildId가 없으면 **BuildId 없는 줄**에서 고른 보관본을 라이브러리 이름으로 씁니다. abi도 모르는데 그 보관본에 여러 abi가 있으면 `[ABI를 몰라 고를 수 없음: …]`으로 표시하고 풀지 않습니다.
- 보관본에 있는 라이브러리인데 BuildId가 맞는 보관본이 없으면 `[이 BuildId의 보관본 없음]`으로 표시하고, 상태 칸에 그 BuildId를 보입니다 (다른 빌드의 심볼로 잘못 풀지 않습니다).
- 시스템 라이브러리(`libc.so` 등)처럼 보관본에 없는 줄은 그대로 둡니다.
- 꺼낸 심볼 파일은 `Library/HBCrashSymbolicator/<BuildId>/`에 캐시합니다. 지워도 다시 꺼냅니다.
- NDK는 Preferences > External Tools의 Android NDK 경로를 먼저, 없으면 이 에디터에 설치된 NDK를 씁니다.
