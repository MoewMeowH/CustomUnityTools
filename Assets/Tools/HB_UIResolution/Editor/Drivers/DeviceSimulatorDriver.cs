using System;
using System.Collections.Generic;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// 메인 Play 뷰를 Device Simulator로 두고 프로젝트 <c>.device</c> 기기 · 화면을 바꾼다. Screen · safeArea · cutouts가 기기 값이 된다.
    /// 기기는 목록 순번이 아니라 에셋 경로로 찾는다 (내장 기기와 이름순으로 섞여 순번이 바뀐다).
    /// </summary>
    internal sealed class DeviceSimulatorDriver : IDisplayDriver
    {
        private DisplaySpec m_Spec;
        private int m_SpecDeviceIndex = -1;
        private bool m_WasSimulator;
        private int m_OriginalDeviceIndex = -1;
        private int m_OriginalScreenIndex;
        private int m_ScreenRequestedForDevice = -1;
        private IReadOnlyList<string> m_DevicePaths;

        public DriverKind Kind => DriverKind.DeviceSimulator;
        public bool SimulatesSafeArea => true;

        public void Begin()
        {
            m_WasSimulator = DeviceSimulatorBridge.IsSimulatorMainView();
            if (m_WasSimulator)
            {
                m_OriginalDeviceIndex = DeviceSimulatorBridge.DeviceIndex();
                m_OriginalScreenIndex = DeviceSimulatorBridge.ScreenIndex();
            }
            DeviceSimulatorBridge.SetMainView(simulator: true);
        }

        public void Apply(DisplaySpec spec)
        {
            m_Spec = spec;
            m_SpecDeviceIndex = FindDevice(spec.DeviceAssetPath);
            if (DeviceSimulatorBridge.DeviceIndex() != m_SpecDeviceIndex)
                DeviceSimulatorBridge.SetDeviceIndex(m_SpecDeviceIndex);
            m_ScreenRequestedForDevice = -1;
            // 화면 번호는 Tick에서 맞춘다 — 기기를 바꾸면 화면 시뮬레이션이 새로 만들어진다.
        }

        public void Tick()
        {
            // 화면 전환을 이미 요청했으면 리플렉션 조회 없이 끝낸다.
            if (m_Spec == null || m_ScreenRequestedForDevice == m_SpecDeviceIndex)
                return;
            if (!DeviceSimulatorBridge.IsSimulatorMainView() || DeviceSimulatorBridge.DeviceIndex() != m_SpecDeviceIndex)
                return;
            int current = DeviceSimulatorBridge.ScreenIndex();
            if (current < 0)
                return; // 기기를 바꾼 직후 — 화면 시뮬레이션이 준비되면 다음 Tick에서
            if (current != m_Spec.ScreenIndex)
                DeviceSimulatorBridge.ChangeScreen(m_Spec.ScreenIndex);
            // 화면 전환은 한 번만 요청한다 (반영은 2 렌더 프레임 뒤).
            m_ScreenRequestedForDevice = m_SpecDeviceIndex;
        }

        public bool Matches(in DisplayObservation observed, out string mismatch)
        {
            if (!DeviceSimulatorBridge.IsSimulatorMainView())
            {
                mismatch = "메인 Play 뷰가 Device Simulator가 아니다";
                return false;
            }
            if (DeviceSimulatorBridge.DeviceIndex() != m_SpecDeviceIndex || DeviceSimulatorBridge.ScreenIndex() != m_Spec.ScreenIndex)
            {
                mismatch = "Simulator 기기 · 화면 번호가 아직 바뀌지 않았다";
                return false;
            }
            if (!DriverMatch.Size(m_Spec, observed, out mismatch))
                return false;
            if (m_Spec.HasExpectedSafeArea && observed.safeArea != m_Spec.ExpectedSafeArea)
            {
                mismatch = $"safe area {observed.safeArea} (기대 {m_Spec.ExpectedSafeArea})";
                return false;
            }
            return true;
        }

        public bool End(out string detail)
        {
            detail = null;
            bool ok = true;
            if (m_WasSimulator)
            {
                if (DeviceSimulatorBridge.IsSimulatorMainView() && m_OriginalDeviceIndex >= 0)
                {
                    if (DeviceSimulatorBridge.DeviceIndex() != m_OriginalDeviceIndex)
                        DeviceSimulatorBridge.SetDeviceIndex(m_OriginalDeviceIndex);
                    // 기기를 바꾸면 화면 시뮬레이션이 바로 새로 만들어진다 (6000.3 실측: safe area가 같은 호출 안에서 바뀜).
                    int current = DeviceSimulatorBridge.ScreenIndex();
                    if (current >= 0 && current != m_OriginalScreenIndex)
                    {
                        DeviceSimulatorBridge.ChangeScreen(m_OriginalScreenIndex);
                    }
                    else if (current < 0 && m_OriginalScreenIndex > 0)
                    {
                        detail = "원래 기기로 되돌렸지만 화면 번호는 되돌리지 못했다";
                        ok = false;
                    }
                }
            }
            else
            {
                DeviceSimulatorBridge.SetMainView(simulator: false);
            }
            return ok;
        }

        /// <summary>기기 목록은 실행 중 한 번 읽어 두고, 못 찾을 때만 다시 읽는다.</summary>
        private int FindDevice(string assetPath)
        {
            if (m_DevicePaths != null)
            {
                int cached = IndexOf(m_DevicePaths, assetPath);
                if (cached >= 0)
                    return cached;
            }
            m_DevicePaths = DeviceSimulatorBridge.DeviceAssetPaths();
            int found = IndexOf(m_DevicePaths, assetPath);
            if (found < 0)
                throw new InvalidOperationException($"Device Simulator 기기 목록에 없다: {assetPath} (에셋을 막 넣었으면 Simulator 창 기기 목록을 한 번 열어 갱신한다)");
            return found;
        }

        private static int IndexOf(IReadOnlyList<string> paths, string assetPath)
        {
            int found = -1;
            for (int i = 0; i < paths.Count; i++)
            {
                if (paths[i] != assetPath)
                    continue;
                if (found >= 0)
                    throw new InvalidOperationException($"기기 목록에 같은 에셋이 두 번 있다: {assetPath}");
                found = i;
            }
            return found;
        }
    }
}
