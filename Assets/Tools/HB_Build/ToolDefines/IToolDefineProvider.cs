using System.Collections.Generic;
using UnityEditor;

namespace HB.CustomBuild.Editor
{
    /// <summary> LIVE 빌드에서 툴을 켤 수 있는지 </summary>
    public enum EToolLivePolicy
    {
        /// <summary> LIVE에 절대 넣지 않는다 (DefineContainer LIVE 항목에 있으면 빌드 실패) </summary>
        Forbidden,
        /// <summary> 프로필의 Live Tool 목록에 넣으면 경고와 함께 허용 (산출물 이름 _DIAG) </summary>
        AllowWithWarning,
    }

    /// <summary> 툴이 HB_Build에 알리는 자기 빌드 심볼 </summary>
    public sealed class ToolDefineDeclaration
    {
        /// <summary> 고정 키 (보통 패키지 이름). 표 행 · 프로필 Live Tool 목록이 이 값으로 저장된다 </summary>
        public string ToolId;
        public string DisplayName;
        /// <summary> 핵심 심볼 (예: HB_PERF) </summary>
        public string Symbol;
        /// <summary> 조건과 무관하게 이 툴이 소유하는 짝 심볼 전체 (null = 없음). 빌드는 소유 심볼을 모두 빼고 표대로 다시 넣는다 </summary>
        public IReadOnlyList<string> AllCompanionSymbols;
        public EToolLivePolicy LivePolicy;
        /// <summary> 표에 이 툴의 행이 없을 때 DEV · QA 네 칸의 값 </summary>
        public bool DefaultOnInDevQa;
    }

    /// <summary>
    /// 툴이 자기 빌드 심볼을 선언한다. HB_Build가 TypeCache로 찾아 매개변수 없는 생성자로 만든다 (internal 클래스 · 생성자도 됨).
    /// 생성자에서는 필드 초기화만 한다 (에디터 API를 부르지 않음).
    /// </summary>
    public interface IToolDefineProvider
    {
        ToolDefineDeclaration Declaration { get; }

        /// <summary> 이번 대상에서 켤 때 같이 넣을 짝 심볼. AllCompanionSymbols의 부분집합이어야 한다 (null = 없음) </summary>
        IReadOnlyList<string> GetCompanionSymbols(BuildTarget target);
    }
}
