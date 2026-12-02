using System;
using System.Diagnostics;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace HB.Perf
{
    /// <summary>
    /// 히치 스크린샷 (메인 스레드). 한 번에 한 건: Idle → Scheduled → ReadingBack → Writing → Idle.
    /// 히치 감지 프레임에 예약 → 프레임 끝(WaitForEndOfFrame)에서 화면 크기 임시 RT로 캡처 → 긴 변 480px 축소 RT로 Blit →
    /// AsyncGPUReadback(RGBA32, 동기 읽기 없음) → 콜백에서 미리 만든 버퍼로 복사 → 쓰기 스레드 (기기에서 인코딩하지 않음).
    /// 캡처한 것은 "히치 감지 직후 프레임"이다. 수동 저장(SaveNow)도 같은 길로 한 장 찍는다 (쿨다운 · 세션 상한 공유) —
    /// 그때는 "저장을 받은 프레임"이고 manual/&lt;id&gt;.rgb에 쓴다.
    /// </summary>
    internal sealed class PerfScreenshot : IDisposable
    {
        private enum State
        {
            Idle,
            Scheduled,
            ReadingBack,
            Writing
        }

        // 설정은 세션 시작 때 한 번 복사한다 (에디터에서는 원본 에셋이라 Play 중 설정 창으로 바뀔 수 있음)
        private readonly bool m_Enabled;
        private readonly int m_MaxShots;
        private readonly double m_CooldownMs;
        private readonly PerfRecorder m_Recorder;
        private readonly IRecorderOutput m_Output;
        private readonly Func<int> m_CurrentFrameIndex;
        private readonly ScreenshotBuffer m_Buffer;
        private readonly Action<AsyncGPUReadbackRequest> m_OnReadback;
        private readonly int m_LongEdge;
        private readonly int m_Generation;

        private State m_State;
        private RenderTexture m_Small;
        private int m_GroupId;
        private bool m_Manual;
        private int m_Taken;
        private double m_LastScheduledActive = double.NegativeInfinity;
        private int m_PendingWidth, m_PendingHeight;
        private bool m_Disposed;

        public const string StateScheduled = "scheduled";

        /// <summary>수동 저장 스크린샷이 파일까지 가지 못하고 끝났을 때 (requestId, 이유). 메인 스레드.</summary>
        public Action<int, string> ManualShotFailed;

        public PerfScreenshot(HBPerfSettings settings, PerfRecorder recorder, IRecorderOutput output, int generation, Func<int> currentFrameIndex)
        {
            m_Enabled = settings.CaptureHitchScreenshot;
            m_MaxShots = settings.MaxScreenshotsPerSession;
            m_CooldownMs = settings.ScreenshotCooldownSeconds * 1000.0;
            m_Recorder = recorder;
            m_Output = output;
            m_Generation = generation;
            m_CurrentFrameIndex = currentFrameIndex;
            m_LongEdge = Mathf.Clamp(settings.ScreenshotLongEdge, 16, 2048);
            Supported = SystemInfo.supportsAsyncGPUReadback;
            if (m_Enabled && Supported) m_Buffer = new ScreenshotBuffer(m_LongEdge * m_LongEdge);
            m_OnReadback = OnReadback;
        }

        /// <summary>세션 시작 때 한 번 판정 (헤더에 기록)</summary>
        public bool Supported { get; }

        public static string StatusFor(HBPerfSettings settings) =>
            !settings.CaptureHitchScreenshot ? "disabled (settings)" : SystemInfo.supportsAsyncGPUReadback ? "enabled" : "unsupported (no AsyncGPUReadback)";

        /// <summary>히치 그룹 시작 프레임에서 부른다. 히치 메타 screenshot 칸에 들어갈 상태를 돌려준다.</summary>
        public string TrySchedule(int groupId, double activeMs) => Schedule(groupId, false, activeMs);

        /// <summary>수동 저장을 받은 프레임에서 부른다. 수동 저장 메타 screenshot 칸에 들어갈 상태를 돌려준다.</summary>
        public string TryScheduleManual(int requestId, double activeMs) => Schedule(requestId, true, activeMs);

        private string Schedule(int id, bool manual, double activeMs)
        {
            if (!m_Enabled) return "disabled";
            if (!Supported) return "unsupported";
            if (m_State == State.Writing && !m_Buffer.InUse) m_State = State.Idle;
            if (m_State != State.Idle) return "skipped(busy)";
            if (m_Taken >= m_MaxShots) return "skipped(limit)";
            if (activeMs - m_LastScheduledActive < m_CooldownMs) return "skipped(cooldown)";

            m_State = State.Scheduled;
            m_GroupId = id;
            m_Manual = manual;
            m_LastScheduledActive = activeMs;
            return StateScheduled;
        }

        /// <summary>프레임 끝 (훅 코루틴). 예약이 있으면 캡처한다.</summary>
        public void OnEndOfFrame()
        {
            if (m_Disposed || m_State != State.Scheduled) return;

            var sw = Stopwatch.StartNew();
            int screenW = Math.Max(1, Screen.width), screenH = Math.Max(1, Screen.height);
            float scale = Math.Min(1f, m_LongEdge / (float)Math.Max(screenW, screenH));
            int w = Math.Max(1, (int)(screenW * scale)), h = Math.Max(1, (int)(screenH * scale));

            RenderTexture full = null;
            try
            {
                EnsureSmall(w, h);
                full = RenderTexture.GetTemporary(screenW, screenH, 0);
                ScreenCapture.CaptureScreenshotIntoRenderTexture(full);
                Graphics.Blit(full, m_Small);
            }
            catch (Exception e)
            {
                m_State = State.Idle;
                NotifyFailed("capture:" + e.GetType().Name);
                return;
            }
            finally
            {
                if (full != null) RenderTexture.ReleaseTemporary(full);
            }

            m_PendingWidth = w;
            m_PendingHeight = h;
            m_State = State.ReadingBack;
            m_Taken++;
            AsyncGPUReadback.Request(m_Small, 0, TextureFormat.RGBA32, m_OnReadback);
            sw.Stop();

            if (!m_Manual) m_Recorder.SetCaptureResult(m_GroupId, m_CurrentFrameIndex(), (float)sw.Elapsed.TotalMilliseconds);
            m_Recorder.AddPendingFlags(PerfFrameFlags.SelfCostScreenshot);
        }

        private void EnsureSmall(int w, int h)
        {
            // 화면 크기 · 방향이 바뀌면 다시 만든다
            if (m_Small != null && m_Small.width == w && m_Small.height == h) return;
            ReleaseSmall();
            var readWrite = QualitySettings.activeColorSpace == ColorSpace.Linear ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear;
            m_Small = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, readWrite)
            {
                name = "HBPerf.Screenshot",
                hideFlags = HideFlags.HideAndDontSave
            };
            m_Small.Create();
        }

        private void OnReadback(AsyncGPUReadbackRequest request)
        {
            // 늦게 온 콜백(세션이 바뀌거나 끝남)은 버린다
            if (m_Disposed || m_Generation != PerfSession.Generation || m_State != State.ReadingBack)
            {
                if (!m_Disposed) m_State = State.Idle;
                return;
            }
            if (request.hasError || !m_Buffer.TryRent())
            {
                m_State = State.Idle;
                NotifyFailed(request.hasError ? "readback_error" : "buffer_busy");
                return;
            }

            int bytes = m_PendingWidth * m_PendingHeight * 4;
            var data = request.GetData<byte>();
            if (data.Length < bytes)
            {
                m_Buffer.Release();
                m_State = State.Idle;
                NotifyFailed("readback_short");
                return;
            }
            NativeArray<byte>.Copy(data, 0, m_Buffer.Rgba, 0, bytes);
            m_Buffer.Width = m_PendingWidth;
            m_Buffer.Height = m_PendingHeight;
            m_Buffer.GroupId = m_GroupId;
            m_Buffer.Manual = m_Manual;
            m_Buffer.UvStartsAtTop = SystemInfo.graphicsUVStartsAtTop;
            m_State = State.Writing;
            m_Output.SubmitScreenshot(m_Buffer);
        }

        private void NotifyFailed(string reason)
        {
            if (m_Manual) ManualShotFailed?.Invoke(m_GroupId, "failed:" + reason);
        }

        private void ReleaseSmall()
        {
            if (m_Small == null) return;
            m_Small.Release();
            if (Application.isPlaying) UnityEngine.Object.Destroy(m_Small);
            else UnityEngine.Object.DestroyImmediate(m_Small);
            m_Small = null;
        }

        public void Dispose()
        {
            if (m_Disposed) return;
            m_Disposed = true;
            ReleaseSmall();
        }
    }
}
