using System.Runtime.CompilerServices;
using UnityEngine.Scripting;

// 게임 코드 · Api는 이 어셈블리를 참조하지 않는다 (Api는 등록으로만 연결, 참조는 InGameConsole 연동뿐). IL2CPP 코드 스트리핑이 통째로 지우지 않게 한다
[assembly: AlwaysLinkAssembly]

[assembly: InternalsVisibleTo("HB.Perf.InGameConsole")]
[assembly: InternalsVisibleTo("HB.Perf.Tests.EditMode")]
[assembly: InternalsVisibleTo("HB.Perf.Tests.PlayMode")]
