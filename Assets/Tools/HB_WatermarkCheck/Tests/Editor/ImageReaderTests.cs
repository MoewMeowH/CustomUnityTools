using System;
using System.Text;
using HB.WatermarkCheck.Editor;
using NUnit.Framework;

namespace HB.WatermarkCheck.Tests
{
    internal sealed class ImageReaderTests
    {
        // 가로 · 세로가 다르고 투명한 곳과 반투명한 곳이 있는 그림
        private static TestImage Create() => new TestImage(90, 50).AddSparkle(60f, 20f, 30f, 0.5f).AddCircle(12f, 47f, 10f, 0.4f);

        [Test]
        public void PNG를_원본과_같게_읽는다()
        {
            var colors = ImageReader.DecodePngOrJpg(Create().ToPng(), out int width, out int height);
            AssertSame(ImageReader.FromColors(colors, width, height), 0);
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void TGA를_원본과_같게_읽는다(bool rle, bool topDown) => AssertSame(ImageReader.ReadTga(Create().ToTga(rle, topDown)), 0);

        [TestCase(8, false)]
        [TestCase(8, true)]
        [TestCase(24, false)]
        [TestCase(24, true)]
        public void 투명도가_없는_TGA를_원본과_같게_읽는다(int bits, bool rle)
        {
            TestImage source = Create().MakeOpaque(bits == 8);
            AssertSame(ImageReader.ReadTga(source.ToTga(rle, false, bits)), 0, source);
        }

        [Test]
        public void TGA의_설명_글과_색상표를_건너뛴다() => AssertSame(ImageReader.ReadTga(Create().ToTga(false, false, 32, true)), 0);

        [TestCase(false, 8, false)]
        [TestCase(true, 8, false)]
        [TestCase(false, 16, false)]
        [TestCase(true, 16, false)]
        [TestCase(true, 8, true)]
        public void PSD를_원본과_같게_읽는다(bool rle, int depth, bool matted) =>
            AssertSame(ImageReader.ReadPsd(Create().ToPsd(rle, depth, matted)), matted ? 2 : 0); // 흰 바탕을 빼며 반올림이 겹친다

        [TestCase(false)]
        [TestCase(true)]
        public void 회색_PSD를_원본과_같게_읽는다(bool rle)
        {
            TestImage source = Create().MakeOpaque(true);
            AssertSame(ImageReader.ReadPsd(source.ToPsd(rle, 8, false, true)), 0, source);
        }

        [Test]
        public void 확장자만_psd인_PSB는_읽지_않는다()
        {
            byte[] psb = Create().ToPsd(false);
            psb[5] = 2;
            Assert.That(ImageReader.ReadPsd(psb), Is.Null);
        }

        [Test]
        public void 잘린_파일은_읽지_않는다()
        {
            foreach (bool rle in new[] { false, true })
            {
                byte[] tga = Create().ToTga(rle, false), psd = Create().ToPsd(rle);
                foreach (float keep in new[] { 0f, 0.001f, 0.01f, 0.5f })
                {
                    Assert.That(ImageReader.ReadTga(Cut(tga, keep)), Is.Null, $"tga rle={rle} {keep}");
                    Assert.That(ImageReader.ReadPsd(Cut(psd, keep)), Is.Null, $"psd rle={rle} {keep}");
                }
            }
        }

        [Test]
        public void LFS_포인터는_읽지_않는다()
        {
            byte[] pointer = Encoding.ASCII.GetBytes("version https://git-lfs.github.com/spec/v1\noid sha256:" + new string('0', 64) + "\nsize 12345\n");
            Assert.That(ImageReader.DecodePngOrJpg(pointer, out _, out _), Is.Null);
            Assert.That(ImageReader.ReadTga(pointer), Is.Null);
            Assert.That(ImageReader.ReadPsd(pointer), Is.Null);
        }

        private static byte[] Cut(byte[] file, float keep)
        {
            var cut = new byte[(int)(file.Length * keep)];
            Array.Copy(file, cut, cut.Length);
            return cut;
        }

        private static void AssertSame(LuminanceImage actual, int tolerance, TestImage source = null)
        {
            source ??= Create();
            Assert.That(actual, Is.Not.Null);
            Assert.That((actual.Width, actual.Height), Is.EqualTo((source.Width, source.Height)));
            for (int i = 0; i < actual.Pixels.Length; i++)
            {
                var c = source.Pixels[i];
                int expected = LuminanceImage.Blend(c.r, c.g, c.b, c.a);
                if (Math.Abs(actual.Pixels[i] - expected) > tolerance)
                    Assert.Fail($"({i % source.Width}, {i / source.Width}) 기대 {expected}, 실제 {actual.Pixels[i]}");
            }
        }
    }
}
