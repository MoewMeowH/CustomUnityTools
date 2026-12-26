using UnityEngine;

namespace HB.UIResolution.Editor.Flow
{
    /// <summary>플로우 창이 고치는 글. Undo가 되돌릴 것은 이 글뿐이라 창과 따로 둔다.</summary>
    internal sealed class FlowGraphState : ScriptableObject
    {
        public string text = string.Empty;
    }
}
