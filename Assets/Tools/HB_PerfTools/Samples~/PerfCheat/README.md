# Perf Cheat 샘플

HB_Cheat 패널에 **Perf/Save Now** 항목을 더합니다. 누르면 `Perf.SaveNow(메모)`를 불러 링의 최근 60초 프레임과 메모를 기기의 세션 폴더 `manual/`에 저장합니다.

- 필요: HB_Cheat 패키지와 플랫폼 심볼 `HB_CHEAT`. `HB_PERF`가 꺼져 있으면 항목은 보이지만 저장하지 않습니다 (`Perf.SaveNow` 호출이 컴파일에서 빠짐).
- HB_Cheat가 만드는 레지스트리가 `#if HB_CHEAT`만 쓰므로 이 파일도 같은 조건입니다. 다른 심볼을 더 걸면 그 심볼만 끈 빌드에서 레지스트리가 깨집니다.
- Import한 뒤 HB_Cheat 생성기가 레지스트리를 다시 만들면 패널에 보입니다.
- 패널에 뜨는 "성능 기록 저장 요청"은 접수 메시지입니다. 실제로 저장됐는지는 세션 `events.ndjson`의 `manual_save` 상태(`written` · `failed` · `rejected_busy`)로 확인합니다.
