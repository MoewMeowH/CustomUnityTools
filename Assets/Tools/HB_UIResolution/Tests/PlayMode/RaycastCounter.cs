using UnityEngine;

namespace HB.UIResolution.Tests
{
    /// <summary>이 요소가 레이캐스트에 몇 번 맞았는지 센다.</summary>
    internal sealed class RaycastCounter : MonoBehaviour, ICanvasRaycastFilter
    {
        public int Count { get; private set; }

        public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
        {
            Count++;
            return true;
        }
    }
}
