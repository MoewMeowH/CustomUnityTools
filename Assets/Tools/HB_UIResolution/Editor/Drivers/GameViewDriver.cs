namespace HB.UIResolution.Editor
{
    /// <summary>
    /// Game 뷰 사이즈로 해상도만 바꾼다. safe area · cutout은 흉내 내지 않는다 (결과의 safe area 검사 = 모름).
    /// Device Simulator가 깨졌을 때의 대비책이라 Simulator internal API가 없어도 돈다 (메인 뷰 전환만 못 한다).
    /// </summary>
    internal sealed class GameViewDriver : IDisplayDriver
    {
        private DisplaySpec m_Spec;
        private bool m_WasSimulator;
        private bool m_SimulatorApi;

        public DriverKind Kind => DriverKind.GameView;
        public bool SimulatesSafeArea => false;

        public void Begin()
        {
            m_SimulatorApi = DeviceSimulatorBridge.IsAvailable;
            if (m_SimulatorApi)
            {
                m_WasSimulator = DeviceSimulatorBridge.IsSimulatorMainView();
                DeviceSimulatorBridge.SetMainView(simulator: false);
            }
            // Simulator API가 없으면 메인 뷰가 Game 뷰가 아닐 때 GameViewResolution.Begin이 이유를 적어 실패한다.
            try
            {
                GameViewResolution.Begin();
            }
            catch
            {
                // 시작에 실패하면 바꾼 메인 뷰를 스스로 되돌린다 (러너는 End를 부르지 않는다).
                if (m_SimulatorApi && m_WasSimulator)
                    DeviceSimulatorBridge.SetMainView(simulator: true);
                throw;
            }
        }

        public void Apply(DisplaySpec spec)
        {
            m_Spec = spec;
            GameViewResolution.Set(spec.Width, spec.Height);
        }

        public void Tick() { }

        public bool Matches(in DisplayObservation observed, out string mismatch)
        {
            if (m_SimulatorApi && DeviceSimulatorBridge.IsSimulatorMainView())
            {
                mismatch = "메인 Play 뷰가 Device Simulator로 바뀌었다";
                return false;
            }
            return DriverMatch.Size(m_Spec, observed, out mismatch);
        }

        public bool End(out string detail)
        {
            try
            {
                bool restored = GameViewResolution.End();
                detail = restored ? null : "Game 뷰 원래 사이즈를 되돌리지 못하고 임시 슬롯만 지웠다";
                return restored;
            }
            finally
            {
                if (m_SimulatorApi && m_WasSimulator)
                    DeviceSimulatorBridge.SetMainView(simulator: true);
            }
        }
    }
}
