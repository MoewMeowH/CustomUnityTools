# Android 크래시 심볼

Android 네이티브 크래시 스택(`#00 pc 0000… libil2cpp.so`)을 함수 이름으로 풀려면 **그 빌드의** 심볼이 있어야 합니다.

- `libil2cpp.so`는 C# 코드가 바뀌면 빌드마다 달라집니다.
- `libunity.so`도 설정에 따라 빌드 때 새로 만들어집니다. Unity 6.3에서 심볼 수준이 `Full`이면 에디터 설치 폴더의 `libunity.sym.so`와 BuildId가 달라 그 파일로는 풀리지 않습니다 (`SymbolTable`일 때는 같았습니다). 수준과 상관없이 쓰려고 빌드마다 libunity 심볼도 같이 보관합니다.

그래서 HB_Build는 Android 빌드마다 symbols.zip을 모아 두고, 원하는 곳에 보관할 수 있게 합니다. 푸는 창은 [HB_CrashSymbolicator](../../HB_CrashSymbolicator/README.md)입니다.

## 흐름

| 순서 | 스텝 | 하는 일 |
|---|---|---|
| 31 | `PreBuildStep_AndroidSymbols` | 심볼 생성을 켭니다. 수준은 프로필 `Crash Symbols`, 형식은 지금 값에 Zip을 더합니다(켜 둔 IncludeInBundle은 그대로). 빌드가 끝나면 원래 설정으로 되돌립니다 |
| 110 | `PostBuildStep_CollectSymbols` | 산출물 옆의 `<산출물 이름>-*.symbols.zip`을 `BuildOutput/Android/Symbols/<산출물 이름>/`로 옮기고 `manifest.json`을 씁니다 |
| 120 | `PostBuildStep_SymbolsCopyToFolder` | `HB.Symbols.CopyTo`가 있으면 그 경로 아래로 폴더째 복사합니다 |
| 130 | `PostBuildStep_SymbolsUploadGDrive` | `HB.Symbols.GDriveFolderId`가 있으면 Google Drive 공유 드라이브에 올립니다 |

- 스텝마다 Build Manager 창의 스텝 목록에서 프로필별로 끌 수 있습니다.
- 모으기 · 복사 · 업로드가 실패해도 빌드는 실패하지 않습니다. 산출물은 이미 나온 뒤이므로 경고 파일에 남기고 Jenkins는 UNSTABLE로 표시합니다. 폴더는 손으로 옮기면 됩니다.
- 이번 빌드가 symbols.zip을 만들지 않았으면 복사 · 업로드는 건너뜁니다. 프로필 `Crash Symbols`가 `SymbolTable` · `Full`이면 경고로, `ProjectSetting`이면(수준이 None인 프로젝트 설정 · Mono) 로그만 남깁니다.

### 심볼 수준 (프로필 `Crash Symbols`)

| 값 | 내용 |
|---|---|
| `SymbolTable` (기본) | 함수 이름까지. 빈 프로젝트에서 zip이 약 20 MB입니다 |
| `Full` | `libil2cpp`는 파일:줄까지. 빈 프로젝트에서도 zip이 약 150 MB입니다 |
| `ProjectSetting` | 수준은 Player Settings 그대로 두고 형식에 Zip만 더합니다 |

- `libunity`는 `Full`이어도 파일:줄 없이 함수 이름만 나옵니다 (6000.3 기준).

### 심볼 폴더

```text
BuildOutput/Android/Symbols/<산출물 이름>/
  <산출물 이름>-<버전>-v<코드>-IL2CPP.symbols.zip
  manifest.json
```

- `manifest.json`에는 제품 · 버전 · versionCode · 빌드 타입 · 커밋 해시 · Jenkins 번호 · Unity 판 · 심볼 수준과 산출물 안 so마다 `abi` · `name` · `buildId`가 있습니다. 풀기 창은 크래시 줄의 BuildId로 보관본을 찾습니다.
- 같은 이름 폴더가 이미 있으면(같은 커밋을 다시 빌드) `<이름> (2)`로 만듭니다.
- 복사 · 업로드는 `manifest.json`을 마지막에 씁니다. `manifest.json`이 있으면 다 옮겨진 보관본입니다.
- `_BackUpThisFolder_ButDontShipItWithYourGame`(il2cpp가 만든 C++ 소스, 수백 MB)는 보관하지 않습니다. 필요하면 직접 짠 스텝으로 옮기세요.

## 공유 폴더 · Google Drive for desktop (`HB.Symbols.CopyTo`)

프로필 `CustomEntries`에 키 `HB.Symbols.CopyTo`, 값에 상위 경로를 넣습니다.

```text
HB.Symbols.CopyTo = \\buildserver\symbols\MyGame
HB.Symbols.CopyTo = G:\공유 드라이브\MyGame\Symbols
```

- 상대 경로는 프로젝트 루트 기준입니다.
- Google Drive for desktop 폴더에 복사하면 코드 없이 Drive에 올라갑니다. 다만 실제 업로드는 Drive 앱이 뒤에서 하므로, 빌드가 끝났을 때 아직 올라가는 중일 수 있습니다. 빌드 PC에 Drive 앱이 설치 · 로그인돼 있어야 합니다 (Jenkins 서비스 계정으로 도는 에이전트는 그 계정에서).

## Google Drive 직접 업로드 (`HB.Symbols.GDriveFolderId`)

Drive API로 직접 올립니다. 빌드가 끝나면 업로드도 끝나 있습니다. 외부 DLL을 쓰지 않습니다.

### 준비 (한 번)

1. Google Cloud 프로젝트에서 **Google Drive API**를 켭니다.
2. **서비스 계정**을 만들고 JSON 키를 발급합니다.
   - 조직 정책(`iam.disableServiceAccountKeyCreation`)이 키 발급을 막고 있으면 Workspace 관리자에게 요청하세요.
3. **공유 드라이브**에 보관 폴더를 만들고, 서비스 계정 이메일(`…@….iam.gserviceaccount.com`)을 **기여자**로 추가합니다.
   - 폴더 만들기 · 파일 올리기만 하므로 기여자면 됩니다. 키가 새어도 기존 보관본을 지우거나 옮길 수 없게 콘텐츠 관리자 이상은 주지 마세요. 보관 전용 공유 드라이브를 따로 두면 더 좋습니다.
   - 서비스 계정은 개인 드라이브 저장 용량이 없어서 "내 드라이브" 폴더에는 올릴 수 없습니다.
4. 폴더 주소 `https://drive.google.com/drive/folders/<폴더 ID>`의 `<폴더 ID>`를 프로필 `CustomEntries`의 `HB.Symbols.GDriveFolderId`에 넣습니다.
5. 빌드 PC에 환경 변수 `HB_GDRIVE_SA_KEY` = JSON 키 파일 경로를 둡니다.
   - Jenkins: 빌드 노드(에이전트)의 환경 변수로 두는 것이 가장 쉽습니다 (노드 설정 > Environment variables, 키 파일은 그 PC에).
   - Secret file 자격 증명을 쓰려면 Build 단계를 `withCredentials([file(credentialsId: '…', variable: 'HB_GDRIVE_SA_KEY')])`로 감싸야 합니다. 생성기는 이 코드를 넣지 않으므로, 손으로 고친 Jenkinsfile은 다시 생성하면 덮입니다.
   - 키 파일 · 경로를 프로필이나 저장소에 넣지 마세요 (프로필은 git에 올라갑니다).

### 동작

- 폴더 ID 아래에 `<산출물 이름>` 폴더를 만들고 파일을 올립니다.
- 8 MB 조각으로 나눠 올리는 resumable 업로드입니다. 서버 오류(5xx · 429)나 연결이 끊기면 대기했다가 서버가 받은 위치부터 이어 올립니다 (조각마다 5번까지).
- 권한(scope)은 `https://www.googleapis.com/auth/drive`입니다.

## 직접 짠 보관 스텝

다른 곳(S3 · 사내 서버 등)에 올리려면 `IPostBuildStep`을 만들고 `ExecutionOrder`를 110보다 크게 둡니다.

```csharp
using HB.CustomBuild.Editor;
using UnityEditor;

public class PostBuildStep_UploadSymbolsToMyServer : IPostBuildStep
{
    public string StepId => "MyGame.PostBuildStep_UploadSymbolsToMyServer";
    public int ExecutionOrder => 140;
    public string StepName => "심볼을 사내 서버에 올리기";

    public bool IsActive(BuildContext context) => context.Target == BuildTarget.Android;

    public void OnPostBuild(BuildContext context)
    {
        // 모으기 스텝이 만든 폴더. 이번 빌드에 심볼이 없으면 null
        string folder = context.GetCustomData<string>(SymbolsKeys.FOLDER);
        if (folder == null) return;

        // folder 안 파일을 올린다. manifest.json(SymbolsKeys.MANIFEST_FILE)은 마지막에.
        // 실패해도 빌드를 멈추지 않으려면 예외 대신 context.AddWarning(…)
    }
}
```

## Jenkins 아카이브

생성한 Jenkinsfile은 `BuildOutput/**`를 아카이브합니다. 창의 **아카이브에서 크래시 심볼 폴더 빼기**(기본 켬)가 켜져 있으면 `excludes: 'BuildOutput/*/Symbols/**'`를 붙입니다. 심볼을 Drive · 공유 폴더에 따로 보관하면 켜 두고, Jenkins를 보관처로 쓰려면 끄고 다시 생성하세요.

- Jenkinsfile은 빌드 전에 `BuildOutput`을 비웁니다(`Clean Build Output`). 빼기를 켜고 복사 · 업로드도 없으면 심볼은 다음 빌드 때 사라집니다.
