using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace HB.UIResolution.Tests
{
    /// <summary>누르는 순간(떼기 전에) 할 일이 있는 것.</summary>
    internal sealed class DownAction : MonoBehaviour, IPointerDownHandler
    {
        public Action OnDown;
        public void OnPointerDown(PointerEventData eventData) => OnDown?.Invoke();
    }
}
