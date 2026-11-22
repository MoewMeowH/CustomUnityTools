#if HB_CHEAT
using HB.Cheat;
using HB.Perf;

namespace PerfCheatSample
{
    /// <summary>
    /// HB_Cheat 패널의 "Perf/Save Now" 항목. 링의 최근 60초와 메모를 기기에 저장한다.
    /// Package Manager에서 이 샘플을 Import하면 Assets/Samples 아래로 들어와 HB_Cheat 생성기가 인식한다.
    /// </summary>
    public static class PerfCheats
    {
        [Cheat("perf.save_now", "Perf/Save Now")]
        public static string SaveNow([CheatArg("메모")] string memo)
        {
            Perf.SaveNow(memo);
            // 접수 메시지다. 파일이 확정됐는지는 세션 events 기록(manual_save written / failed / rejected_busy)에서 본다
            return "성능 기록 저장 요청";
        }
    }
}
#endif
