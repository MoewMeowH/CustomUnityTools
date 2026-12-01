using System.IO;
using HB.CustomBuild.Editor;
using NUnit.Framework;
using UnityEditor;

namespace HB.CustomBuild.Tests
{
    /// <summary> 빌드 성공 로그의 산출물 크기: 파일이면 그 크기, 폴더면 안의 파일 합, 없으면 -1 </summary>
    public class OutputSizeTests
    {
        string m_Root;

        [SetUp]
        public void SetUp()
        {
            m_Root = Path.Combine(Path.GetTempPath(), "HBBuildOutputSize_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_Root);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_Root)) Directory.Delete(m_Root, true);
        }

        [Test]
        public void File_ReturnsFileLength()
        {
            string apk = Path.Combine(m_Root, "game.apk");
            File.WriteAllBytes(apk, new byte[1234]);
            Assert.AreEqual(1234, BuildHelper.GetOutputSizeBytes(apk));
        }

        [Test]
        public void Directory_SumsNestedFiles()
        {
            string dir = Path.Combine(m_Root, "XcodeProject");
            Directory.CreateDirectory(Path.Combine(dir, "Sub"));
            File.WriteAllBytes(Path.Combine(dir, "a.bin"), new byte[100]);
            File.WriteAllBytes(Path.Combine(dir, "Sub", "b.bin"), new byte[50]);
            Assert.AreEqual(150, BuildHelper.GetOutputSizeBytes(dir));
        }

        [Test]
        public void Missing_ReturnsMinusOne()
        {
            Assert.AreEqual(-1, BuildHelper.GetOutputSizeBytes(Path.Combine(m_Root, "none.apk")));
            Assert.AreEqual(-1, BuildHelper.GetOutputSizeBytes(null));
            Assert.AreEqual(-1, BuildHelper.GetOutputSizeBytes(""));
        }

        [Test]
        public void SizePath_WindowsUsesBuildFolder_OthersUsePath()
        {
            string exe = Path.Combine(m_Root, "Game_v1", "Game_v1.exe");
            Assert.AreEqual(Path.Combine(m_Root, "Game_v1"), BuildHelper.GetOutputSizePath(BuildTarget.StandaloneWindows64, exe));
            Assert.AreEqual(Path.Combine(m_Root, "Game_v1"), BuildHelper.GetOutputSizePath(BuildTarget.StandaloneWindows, exe));
            string apk = Path.Combine(m_Root, "game.apk");
            Assert.AreEqual(apk, BuildHelper.GetOutputSizePath(BuildTarget.Android, apk));
            string xcode = Path.Combine(m_Root, "XcodeProject");
            Assert.AreEqual(xcode, BuildHelper.GetOutputSizePath(BuildTarget.iOS, xcode));
        }
    }
}
