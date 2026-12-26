using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;

namespace HB.UIResolution.Flow
{
    /// <summary>
    /// 켜져 있는 동안 어디를 눌러도 게임 UI 대신 맞는다. 투명한 Canvas로 덮으면 정렬 값이 같은 게임 Canvas에 질 수 있어 직접 맨 앞에 선다.
    /// 게임에서 선택된 것이 풀리거나 Esc · 방향키가 가지도 않게 한다.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class FlowBlocker : BaseRaycaster
    {
        private EventSystem m_EventSystem;
        private InputSystemUIInputModule m_Module;
        private bool m_SendNavigation;
        private bool m_Deselect;

        public override Camera eventCamera => null;
        public override int sortOrderPriority => int.MaxValue;
        public override int renderOrderPriority => int.MaxValue;

        public override void Raycast(PointerEventData eventData, List<RaycastResult> resultAppendList) =>
            resultAppendList.Add(new RaycastResult { gameObject = gameObject, module = this, index = resultAppendList.Count, screenPosition = eventData.position });

        protected override void OnEnable()
        {
            base.OnEnable();
            m_EventSystem = EventSystem.current;
            if (m_EventSystem == null)
                return;
            m_SendNavigation = m_EventSystem.sendNavigationEvents;
            m_EventSystem.sendNavigationEvents = false;
            m_Module = m_EventSystem.currentInputModule as InputSystemUIInputModule;
            if (m_Module == null)
                return;
            m_Deselect = m_Module.deselectOnBackgroundClick;
            m_Module.deselectOnBackgroundClick = false;
        }

        protected override void OnDisable()
        {
            if (m_EventSystem != null)
                m_EventSystem.sendNavigationEvents = m_SendNavigation;
            if (m_Module != null)
                m_Module.deselectOnBackgroundClick = m_Deselect;
            base.OnDisable();
        }
    }
}
