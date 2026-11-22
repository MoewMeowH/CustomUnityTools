using System.Collections;
using UnityEngine;

namespace HB.Perf
{
    /// <summary>앱 일시정지 · 재개와 프레임 끝(스크린샷)을 받는 숨은 GameObject (DontDestroyOnLoad, HideAndDontSave).</summary>
    [AddComponentMenu("")]
    internal sealed class PerfLifecycleHook : MonoBehaviour
    {
        private readonly WaitForEndOfFrame m_EndOfFrame = new WaitForEndOfFrame();
        internal PerfSessionRuntime Owner;

        private void Start() => StartCoroutine(EndOfFrameLoop());

        private IEnumerator EndOfFrameLoop()
        {
            while (true)
            {
                yield return m_EndOfFrame;
                Owner?.OnEndOfFrame();
            }
        }

        private void OnApplicationPause(bool paused) => Owner?.OnApplicationPause(paused);
    }
}
