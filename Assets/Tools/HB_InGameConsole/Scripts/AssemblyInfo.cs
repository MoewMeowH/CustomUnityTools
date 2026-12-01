using System.Runtime.CompilerServices;
using UnityEngine.Scripting;

// 게임 코드가 HLog를 부르지 않고 콘솔로 Debug.Log만 보는 프로젝트에서는 아무도 이 어셈블리를 참조하지 않는다.
// IL2CPP 코드 스트리핑이 통째로 지우면 콘솔이 오류 없이 사라지므로 남긴다
[assembly: AlwaysLinkAssembly]

[assembly: InternalsVisibleTo("HB.InGameConsole.Editor")]
[assembly: InternalsVisibleTo("HB.InGameConsole.Tests.Editor")]
