using System.Text;
using HB.WatermarkCheck.Editor;
using NUnit.Framework;

namespace HB.WatermarkCheck.Tests
{
    internal sealed class WatermarkInspectorTests
    {
        [TestCase("trainedAlgorithmicMedia", true)]
        [TestCase("http://cv.iptc.org/newscodes/digitalsourcetype/trainedAlgorithmicMedia", true)]
        [TestCase("compositeWithTrainedAlgorithmicMedia", true)]
        [TestCase("ttrainedAlgorithmicMedia~", true)]
        [TestCase("trainedAlgorithmicMedi", false)]
        [TestCase("algorithmicMedia", false)]
        [TestCase("", false)]
        public void 기록_낱말을_찾는다(string text, bool expected)
        {
            Assert.That(WatermarkInspector.HasRecord(Encoding.ASCII.GetBytes(text)), Is.EqualTo(expected));
        }

        [TestCase(true, 0.80f, true)]
        [TestCase(true, 0.79f, false)]
        [TestCase(false, 0.90f, true)]
        [TestCase(false, 0.89f, false)]
        public void 기록이_있으면_낮은_기준을_쓴다(bool hasRecord, float score, bool expected)
        {
            var result = new WatermarkInspector.Result(hasRecord, new SparkleMatcher.Match(score, 0f, 0f, 48f));
            Assert.That(result.IsSuspect, Is.EqualTo(expected));
        }

        [TestCase("Assets/A/b.png", true)]
        [TestCase("Assets/A/b.PNG", true)]
        [TestCase("Assets/A/b.jpeg", true)]
        [TestCase("Assets/A/b.tga", true)]
        [TestCase("Assets/A/b.psd", true)]
        [TestCase("Assets/A/b.psb", false)]
        [TestCase("Assets/A/b.prefab", false)]
        [TestCase("Packages/com.x/b.png", false)]
        public void Assets_아래의_그림만_검사한다(string path, bool expected)
        {
            Assert.That(WatermarkInspector.IsTarget(path), Is.EqualTo(expected));
        }

        [TestCase("Assets/없는_그림.png")]
        [TestCase("Assets/없는_그림.tga")]
        public void 없는_파일은_읽지_못함이다(string path)
        {
            WatermarkInspector.Result result = WatermarkInspector.Prepare(path)();
            Assert.That(result.Readable, Is.False);
            Assert.That(result.IsSuspect, Is.False);
        }
    }
}
