using NUnit.Framework;
using UnityEngine;

namespace InGameConsoleSystem.Tests
{
    /// <summary>콘솔 기본 패널 배율: PC는 화면 너비 1200 기준, 모바일은 dpi/160 이상, UI Scale 배수 0.5~2</summary>
    public class ConsoleScaleTests
    {
        [Test]
        public void Desktop_UsesWidthOver1200()
        {
            Assert.That(InGameConsole.ComputePanelScale(1920, 96f, false, 1f), Is.EqualTo(1.6f).Within(1e-4f));
        }

        [Test]
        public void Desktop_IgnoresDpi()
        {
            Assert.That(InGameConsole.ComputePanelScale(1200, 400f, false, 1f), Is.EqualTo(1f).Within(1e-4f));
        }

        [Test]
        public void Mobile_PortraitUsesDpi()
        {
            // 폴드 커버 화면 실측값 1248 x 1972, 428 dpi
            Assert.That(InGameConsole.ComputePanelScale(1248, 428f, true, 1f), Is.EqualTo(428f / 160f).Within(1e-4f));
        }

        [Test]
        public void Mobile_WideScreenKeepsWidthScaleWhenLarger()
        {
            Assert.That(InGameConsole.ComputePanelScale(3200, 160f, true, 1f), Is.EqualTo(3200f / 1200f).Within(1e-4f));
        }

        [Test]
        public void Mobile_UnknownDpiFallsBackToWidth()
        {
            Assert.That(InGameConsole.ComputePanelScale(1080, 0f, true, 1f), Is.EqualTo(0.9f).Within(1e-4f));
        }

        [Test]
        public void Multiplier_IsClamped()
        {
            Assert.That(InGameConsole.ComputePanelScale(1200, 0f, false, 5f), Is.EqualTo(InGameConsole.MaxUiScale).Within(1e-4f));
            Assert.That(InGameConsole.ComputePanelScale(1200, 0f, false, 0.1f), Is.EqualTo(InGameConsole.MinUiScale).Within(1e-4f));
            Assert.That(InGameConsole.ComputePanelScale(1200, 0f, false, float.NaN), Is.EqualTo(1f).Within(1e-4f));
        }

        [Test]
        public void RenderDpi_ScalesDownWithLowerRenderResolution()
        {
            // 네이티브 1440x3120 · 560 dpi 기기를 720x1560으로 그리면 렌더 픽셀 기준 280 dpi
            Assert.That(InGameConsole.RenderDpi(560f, 720, 1560, 1440, 3120), Is.EqualTo(280f).Within(1e-3f));
        }

        [Test]
        public void RenderDpi_IgnoresOrientationDifference()
        {
            // 렌더는 가로, 네이티브 값은 세로로 보고돼도 긴 변끼리 비교
            Assert.That(InGameConsole.RenderDpi(428f, 1972, 1248, 1248, 1972), Is.EqualTo(428f).Within(1e-3f));
        }

        [Test]
        public void RenderDpi_UnknownNativeKeepsDpi()
        {
            Assert.That(InGameConsole.RenderDpi(400f, 1080, 2400, 0, 0), Is.EqualTo(400f).Within(1e-3f));
            Assert.That(InGameConsole.RenderDpi(0f, 1080, 2400, 1080, 2400), Is.EqualTo(0f));
        }

        [Test]
        public void ZeroWidth_DoesNotProduceZeroScale()
        {
            Assert.That(InGameConsole.ComputePanelScale(0, 0f, false, 1f), Is.GreaterThan(0f));
        }
    }
}
