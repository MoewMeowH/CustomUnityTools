using System;
using System.Collections;
using UnityEngine;

namespace HB.UIResolution.CaptureHost
{
    /// <summary>
    /// Play 모드에서 렌더 프레임 수를 세고, 프레임 끝(WaitForEndOfFrame)에서 캡처한다.
    /// Editor 어셈블리에 둔 MonoBehaviour는 Play 중 AddComponent가 null을 돌려줘서(6000.3 실측) 이 어셈블리로 분리했다.
    /// <c>UNITY_EDITOR</c> 제약이라 플레이어 빌드에는 들어가지 않는다.
    /// </summary>
    [AddComponentMenu("")]
    public sealed class CaptureFrameHost : MonoBehaviour
    {
        private Func<int, bool> m_BeforeCapture;
        private Action<Texture2D, int> m_OnCaptured;
        private Action<Exception> m_OnError;

        /// <summary>프레임 끝을 지난 렌더 프레임 수. 에디터 업데이트 횟수와 다르다.</summary>
        public int RenderedFrames { get; private set; }

        /// <summary>마지막으로 프레임 끝을 지난 <see cref="Time.frameCount"/>.</summary>
        public int LastFrameCount { get; private set; } = -1;

        public bool HasPendingCapture => m_OnCaptured != null;

        public static CaptureFrameHost Create()
        {
            var go = new GameObject("HB_UIResolution_CaptureHost") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            return go.AddComponent<CaptureFrameHost>();
        }

        /// <summary>
        /// 다음 프레임 끝에서 <paramref name="beforeCapture"/>(같은 프레임의 화면 확인 · 레이아웃 수집)를 부른 뒤 화면을 찍는다.
        /// <paramref name="beforeCapture"/>가 false면 찍지 않고 <paramref name="onError"/>에 알린다 (불일치 화면을 찍는 비용을 아낀다).
        /// 텍스처 소유권은 <paramref name="onCaptured"/>로 넘어간다 — 받는 쪽이 Destroy한다.
        /// </summary>
        public void RequestCapture(Func<int, bool> beforeCapture, Action<Texture2D, int> onCaptured, Action<Exception> onError)
        {
            if (onCaptured == null)
                throw new ArgumentNullException(nameof(onCaptured));
            if (HasPendingCapture)
                throw new InvalidOperationException("이미 캡처 요청이 있다.");
            m_BeforeCapture = beforeCapture;
            m_OnCaptured = onCaptured;
            m_OnError = onError;
        }

        public void CancelCapture()
        {
            m_BeforeCapture = null;
            m_OnCaptured = null;
            m_OnError = null;
        }

        private IEnumerator Start()
        {
            var wait = new WaitForEndOfFrame();
            while (true)
            {
                yield return wait;
                RenderedFrames++;
                LastFrameCount = Time.frameCount;
                if (m_OnCaptured != null)
                    RunCapture();
            }
        }

        private void RunCapture()
        {
            Func<int, bool> before = m_BeforeCapture;
            Action<Texture2D, int> captured = m_OnCaptured;
            Action<Exception> error = m_OnError;
            CancelCapture();

            Texture2D texture = null;
            try
            {
                int frame = Time.frameCount;
                if (before != null && !before(frame))
                    throw new OperationCanceledException("캡처 직전 확인에서 멈췄다");
                texture = ScreenCapture.CaptureScreenshotAsTexture();
                if (texture == null)
                    throw new InvalidOperationException("CaptureScreenshotAsTexture가 null을 돌려줬다.");
                Texture2D handOver = texture;
                texture = null;
                captured(handOver, frame);
            }
            catch (Exception e)
            {
                if (texture != null)
                    Destroy(texture);
                error?.Invoke(e);
            }
        }
    }
}
