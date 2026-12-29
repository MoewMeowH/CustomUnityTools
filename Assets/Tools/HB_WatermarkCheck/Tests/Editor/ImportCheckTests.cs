using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HB.WatermarkCheck.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace HB.WatermarkCheck.Tests
{
    /// <summary>실제로 그림을 가져와 로그가 나오는지 본다</summary>
    internal sealed class ImportCheckTests
    {
        private const string FolderName = "__HB_WatermarkCheckTests";
        private const string Folder = "Assets/" + FolderName;

        private readonly List<string> m_Logs = new List<string>();
        private bool m_CheckOnImport;

        [SetUp]
        public void SetUp()
        {
            m_CheckOnImport = WatermarkMenu.CheckOnImport;
            WatermarkMenu.CheckOnImport = true;
            WatermarkImportQueue.AllowInBatchMode = true;
            AssetDatabase.CreateFolder("Assets", FolderName);
            m_Logs.Clear();
            Application.logMessageReceived += Collect;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= Collect;
            AssetDatabase.DeleteAsset(Folder);
            WatermarkImportQueue.Clear();
            WatermarkImportQueue.AllowInBatchMode = false;
            WatermarkMenu.CheckOnImport = m_CheckOnImport;
        }

        private void Collect(string message, string stackTrace, LogType type)
        {
            if (message.StartsWith(WatermarkInspector.LogHead) && message.Contains(Folder))
                m_Logs.Add(type + " " + message);
        }

        private static TestImage Marked() => new TestImage(512, 512).AddSparkle(450f, 440f, 48f, 0.5f);

        private static void Import(params (string name, byte[] file)[] images)
        {
            foreach ((string name, byte[] file) in images) File.WriteAllBytes(Folder + "/" + name, file);
            AssetDatabase.Refresh();
        }

        private static IEnumerator WaitForQueue()
        {
            double limit = EditorApplication.timeSinceStartup + 30;
            while (!WatermarkImportQueue.IsEmpty && EditorApplication.timeSinceStartup < limit) yield return null;
            Assert.That(WatermarkImportQueue.IsEmpty, "30초 안에 검사가 끝나지 않음");
        }

        [UnityTest]
        public IEnumerator 표시가_있는_그림만_경고한다()
        {
            Import(
                ("mark.png", Marked().ToPng()), ("mark.jpg", Marked().ToJpg()),
                ("mark_t.tga", Marked().ToTga(true, false)), ("mark_p.psd", Marked().ToPsd(true)),
                ("clean.png", new TestImage(512, 512).ToPng()));
            Assert.That(WatermarkImportQueue.IsEmpty, Is.False);
            yield return WaitForQueue();

            Assert.That(m_Logs, Has.Count.EqualTo(4), string.Join("\n", m_Logs));
            Assert.That(m_Logs, Has.All.StartsWith("Warning "));
            foreach (string name in new[] { "mark.png", "mark.jpg", "mark_t.tga", "mark_p.psd" })
                Assert.That(m_Logs.Count(log => log.Contains(Folder + "/" + name)), Is.EqualTo(1), name);
        }

        [UnityTest]
        public IEnumerator 임포트_크기_제한으로_줄어도_원본에서_찾는다()
        {
            Import(("small.tga", Marked().ToTga(false, false)));
            yield return WaitForQueue();
            m_Logs.Clear();

            var importer = (TextureImporter)AssetImporter.GetAtPath(Folder + "/small.tga");
            importer.maxTextureSize = 64;
            importer.SaveAndReimport();
            yield return WaitForQueue();
            Assert.That(m_Logs, Has.Count.EqualTo(1), string.Join("\n", m_Logs));
        }

        [UnityTest]
        public IEnumerator 기록이_있으면_기록_있음으로_적는다()
        {
            // PNG는 끝 표시 뒤에 붙은 바이트를 무시한다
            byte[] record = Encoding.ASCII.GetBytes("digitalSourceType: trainedAlgorithmicMedia");
            Import(("record.png", Marked().ToPng().Concat(record).ToArray()));
            yield return WaitForQueue();
            Assert.That(m_Logs, Has.Count.EqualTo(1));
            Assert.That(m_Logs[0], Does.Contain("AI 생성 기록 있음"));
        }

        [UnityTest]
        public IEnumerator 검사를_기다리는_동안_다른_폴더로_옮긴_그림은_새_자리로_알린다()
        {
            // 이름을 바꾸면 Unity가 다시 가져오지만, 폴더만 옮기면 다시 가져오지 않는다
            AssetDatabase.CreateFolder(Folder, "Moved");
            Import(("mark.png", Marked().ToPng()));
            Assert.That(AssetDatabase.MoveAsset(Folder + "/mark.png", Folder + "/Moved/mark.png"), Is.Empty);
            yield return WaitForQueue();
            Assert.That(m_Logs, Has.Count.EqualTo(1), string.Join("\n", m_Logs));
            Assert.That(m_Logs[0], Does.Contain(Folder + "/Moved/mark.png"));
        }

        [Test]
        public void 창_없는_에디터에서는_가져올_때_검사하지_않는다()
        {
            WatermarkImportQueue.AllowInBatchMode = false;
            Import(("mark.png", Marked().ToPng()));
            Assert.That(WatermarkImportQueue.IsEmpty, Is.EqualTo(Application.isBatchMode));
        }

        [Test]
        public void 끄면_가져올_때_검사하지_않는다()
        {
            WatermarkMenu.CheckOnImport = false;
            Import(("mark.png", Marked().ToPng()));
            Assert.That(WatermarkImportQueue.IsEmpty);
        }

        [Test]
        public void 전체_검사는_가져올_때_검사를_꺼도_찾는다()
        {
            WatermarkMenu.CheckOnImport = false;
            Import(("mark.png", Marked().ToPng()), ("clean.png", new TestImage(512, 512).ToPng()));
            WatermarkMenu.CheckAll();
            Assert.That(m_Logs, Has.Count.EqualTo(1), string.Join("\n", m_Logs));
            Assert.That(m_Logs[0], Does.Contain(Folder + "/mark.png"));
        }
    }
}
