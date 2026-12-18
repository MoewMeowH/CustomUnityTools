# 지휘자가 자주 하는 실수 (이 프로젝트)

- 환경 변수 · 설정이 "안 보이는" 원인을 다른 변수와의 차이(이름 등)로 단정하지 말 것 → 먼저 도구 셸의 부모 프로세스 계보와 시작 시각을 보고, 실행 중인 claude.exe가 변수를 넣기 전에 떴는지부터 확인한다 (2026-10-27, sub_self 키 — 이름 필터로 잘못 판단해 사용자가 변수 이름을 두 번 바꿈)
- 에디터 API(`SerializedProperty` ID · 폐기 예정 API 등)를 새로 쓸 때 한 버전만 보고 넣지 말 것 → 저장소에서 같은 API를 먼저 grep해 6.3 / 7.0 분기가 이미 있는지 보고 따른다 (2026-11-18, HB_Build `objectReferenceInstanceIDValue` — Unity 7에서 CS0619, HB_TestFrameworkHelper에 분기가 이미 있었음)
- 도구를 여러 번 쓴 긴 조사 · 작업 뒤 보고를 영어로 쓰지 말 것 → 사용자에게 보이는 답은 늘 한국어로, 보내기 전에 언어를 한 번 확인한다 (2026-11-26, HB_Lint Rider 조사 — 두 번 "한글로 해주라"를 들음 / 2026-11-30 회사 훅 보고에서 또 — 긴 코드 조사 뒤 마지막 보고 본문이 영어)
- 실측 전용 Unity 프로젝트(`C:\Project_ForAI\Client`)를 `git clean -fd`로 되돌리고 끝내지 말 것 → 짝 `.meta`만 git에 있는 빈 폴더 5개도 지워지므로, clean 뒤 `<폴더>.meta`가 있는 지워진 폴더를 빈 폴더로 다시 만든다. 이름은 짐작하지 말고 clean 출력의 `Removing …/` 줄에서 옮긴다 (`Assets/Resources/Map/Dungeon` · `Assets/Resources_Ref/Map/00_Ref_Map_Template/Tile_Name_Asset` · `…/Tile_Name_Prop` · `…/Tile_Name_Tile` · `Assets/Resources_Ref/UI/Texture/UI_Skill` — 2026-12-14 `Prop` · `Tile`로 잘못 써 둘이 빠짐) (2026-12-08, HB_PerfTools 1.2.0 시험 — 2026-12-03 C:\Project 세션들에 이어 세 번째)
