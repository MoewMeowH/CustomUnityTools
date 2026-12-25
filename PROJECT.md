# 프로젝트 전용 규칙

이 프로젝트에만 적용되는 규칙을 적는다. 공통 규칙은 `CLAUDE.md`에 있다. Sync는 이 파일이 없을 때만 만들고 덮지 않는다.

## 프로젝트 폴더 (계획서 · 작업 로그 자리)

계획서 · 짝 로그 · 색인은 저장소 루트의 `docs/`에 둔다. 한 저장소에 프로젝트가 여럿이면 여기에 폴더 목록을 적는다.

## 빌드 · 시험

* `EString/` · `UnityTestFrameWorkChecker/` — 패키지 `HB_E2String` · `HB_TestFrameworkHelper`에 넣는 Roslyn dll의 소스 (`Assets` 밖). 고치면 Release로 빌드해 패키지 `Plugins/`의 dll을 바꾸고 같이 커밋한다 (명령은 각 폴더 README). 시험은 없다.

## 그 밖의 규칙

(없으면 비워 둔다)
