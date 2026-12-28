using HB.WatermarkCheck.Editor;
using NUnit.Framework;

namespace HB.WatermarkCheck.Tests
{
    internal sealed class SparkleMatcherTests
    {
        [TestCase(512, 512, 48f, 0.5f)]
        [TestCase(1024, 1024, 48f, 0.35f)]
        [TestCase(1024, 1024, 96f, 0.5f)]
        [TestCase(700, 300, 60f, 0.5f)]
        [TestCase(300, 700, 77f, 0.8f)]
        public void 표시가_있으면_점수가_높고_자리와_크기가_맞는다(int width, int height, float size, float opacity)
        {
            float x = width - size * 1.2f, y = height - size * 1.4f;
            SparkleMatcher.Match match = SparkleMatcher.Find(new TestImage(width, height).AddSparkle(x, y, size, opacity).ToLuminance());

            Assert.That(match.Score, Is.GreaterThanOrEqualTo(WatermarkInspector.ThresholdWithoutRecord));
            Assert.That(match.X, Is.EqualTo(x).Within(size * 0.1f));
            Assert.That(match.Y, Is.EqualTo(y).Within(size * 0.1f));
            Assert.That(match.Size, Is.EqualTo(size).Within(size * 0.15f));
        }

        [Test]
        public void 투명한_자리에_얹힌_표시도_찾는다()
        {
            SparkleMatcher.Match match = SparkleMatcher.Find(new TestImage(1024, 1024).AddSparkle(100f, 975f, 48f, 0.5f).ToLuminance());
            Assert.That(match.Score, Is.GreaterThanOrEqualTo(WatermarkInspector.ThresholdWithoutRecord));
            Assert.That(match.X, Is.EqualTo(100f).Within(5f));
        }

        [Test]
        public void 무늬만_있으면_기준보다_낮다()
        {
            SparkleMatcher.Match match = SparkleMatcher.Find(new TestImage(1024, 1024).ToLuminance());
            Assert.That(match.Score, Is.LessThan(WatermarkInspector.ThresholdWithRecord));
        }

        [Test]
        public void 원이_많아도_기록이_없을_때의_기준보다_낮고_표시를_얹으면_찾는다()
        {
            // 정밀하게 보는 후보 수(24)보다 닮은 무늬가 많은 그림
            var image = new TestImage(1024, 1024);
            for (int i = 0; i < 48; i++) image.AddCircle(80f + i % 8 * 120f, 80f + i / 8 * 120f, 44f + i % 5 * 12f, 0.6f);
            Assert.That(SparkleMatcher.Find(image.ToLuminance()).Score, Is.LessThan(WatermarkInspector.ThresholdWithoutRecord));

            SparkleMatcher.Match match = SparkleMatcher.Find(image.AddSparkle(940f, 930f, 48f, 0.5f).ToLuminance());
            Assert.That(match.Score, Is.GreaterThanOrEqualTo(WatermarkInspector.ThresholdWithoutRecord));
            Assert.That(match.X, Is.EqualTo(940f).Within(5f));
            Assert.That(match.Y, Is.EqualTo(930f).Within(5f));
        }

        [TestCase(79, 79)]
        [TestCase(2000, 40)]
        [TestCase(1, 1)]
        public void 짧은_변이_표시_두_배보다_작으면_보지_않는다(int width, int height)
        {
            Assert.That(SparkleMatcher.Find(new TestImage(width, height).ToLuminance()).Score, Is.Zero);
        }

        [Test]
        public void 한_가지_색이면_0점이다()
        {
            Assert.That(SparkleMatcher.Find(new LuminanceImage(256, 256)).Score, Is.Zero);
        }
    }
}
