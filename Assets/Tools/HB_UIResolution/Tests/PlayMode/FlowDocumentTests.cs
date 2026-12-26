using System.Collections.Generic;
using System.Linq;
using HB.UIResolution.Flow;
using NUnit.Framework;

namespace HB.UIResolution.Tests
{
    /// <summary>플로우 글 고치기: 건드린 줄만 바뀌고, 고친 글을 다시 읽으면 그대로인지.</summary>
    public class FlowDocumentTests
    {
        private const string k_Shop = "# 상점\n# 하나 사기\ntimeout 5\n\nwait  Lobby/Shop\ntap Lobby/Shop\n# 사기\nshot open | 이름\ngone Shop\n";

        private static FlowDocument Doc(string text) => new FlowDocument(text);

        [Test]
        public void Items_AreStepsAndBrokenLines_InFileOrder_WithComments()
        {
            FlowDocument doc = Doc("# 상점\ntimeout 5\ntap A\nclick B\n# 위\n\n# 아래\nshot open\nshot open\ntimeout 9");
            CollectionAssert.AreEqual(new[] { 3, 4, 8, 9, 10 }, doc.Items.Select(i => i.Line));
            CollectionAssert.AreEqual(new[] { true, false, true, false, false }, doc.Items.Select(i => i.Step != null));
            CollectionAssert.AreEqual(new[] { "상점", "", "위\n아래", "", "" }, doc.Items.Select(i => i.Comment));
            StringAssert.Contains("모르는 말", doc.Items[1].Error);
            StringAssert.Contains("두 번", doc.Items[3].Error);
            Assert.AreEqual(5f, doc.TimeoutSeconds);
        }

        [Test]
        public void Insert_PutsLineRightAfterPreviousItem()
        {
            FlowDocument doc = Doc(k_Shop);
            Assert.AreEqual(k_Shop.Replace("\n\nwait", "\n\ntap X\nwait"), doc.Insert(0, "tap X"));
            Assert.AreEqual(k_Shop.Replace("tap Lobby/Shop\n", "tap Lobby/Shop\ntap X\n"), doc.Insert(2, "tap X"));
            Assert.AreEqual(k_Shop + "tap X\n", doc.Insert(4, "tap X"));
        }

        [TestCase("", "tap X\n")]
        [TestCase("# 제목", "# 제목\ntap X")]
        [TestCase("# 제목\ntimeout 3\n\n\n", "# 제목\ntimeout 3\ntap X\n\n\n")]
        [TestCase("tap A", "tap A\ntap X")]
        [TestCase("tap A\r\ntap B", "tap A\r\ntap B\r\ntap X")]
        public void Insert_AtEnd_KeepsLineEndings(string before, string after)
        {
            FlowDocument doc = Doc(before);
            Assert.AreEqual(after, doc.Insert(doc.Items.Count, "tap X"));
        }

        [Test]
        public void Insert_AfterBrokenLineAboveTimeout_StaysBelowTimeout()
        {
            Assert.AreEqual("click B\ntimeout 5\ntap X\ntap A", Doc("click B\ntimeout 5\ntap A").Insert(1, "tap X"));
            Assert.AreEqual("click B\ntimeout 5\ntap X", Doc("click B\ntimeout 5").Insert(1, "tap X"));
        }

        [Test]
        public void ReplaceAndRemove_LeaveOtherLinesAlone()
        {
            FlowDocument doc = Doc(k_Shop);
            Assert.AreEqual(k_Shop.Replace("tap Lobby/Shop", "tap Other"), doc.Replace(1, "tap Other"));
            Assert.AreEqual(k_Shop.Replace("shot open | 이름\n", ""), doc.Remove(new[] { 2 }));
            Assert.AreEqual(k_Shop.Replace("wait  Lobby/Shop\n", "").Replace("gone Shop\n", ""), doc.Remove(new[] { 0, 3 }));
            Assert.AreEqual("tap A", Doc("tap A\ntap B").Remove(new[] { 1 }));
            Assert.AreEqual("", Doc("tap A\ntap B").Remove(new[] { 0, 1 }));
        }

        [TestCase(new[] { 0 }, 3, "# 1\nB\nC\nA\n# 2\nD\n")]
        [TestCase(new[] { 0 }, 4, "# 1\nB\nC\n# 2\nD\nA\n")]
        [TestCase(new[] { 3 }, 0, "# 1\nD\nA\nB\nC\n# 2\n")]
        [TestCase(new[] { 3, 1 }, 1, "# 1\nA\nB\nD\nC\n# 2\n")]
        [TestCase(new[] { 0, 1 }, 2, "# 1\nA\nB\nC\n# 2\nD\n")]
        [TestCase(new[] { 1 }, 1, "# 1\nA\nB\nC\n# 2\nD\n")]
        public void Move_KeepsCommentsInPlace(int[] moved, int to, string expected)
        {
            FlowDocument doc = Doc("# 1\nA\nB\nC\n# 2\nD\n".Replace("\n", "\r\n"));
            Assert.AreEqual(expected.Replace("\n", "\r\n"), doc.Move(moved, to));
        }

        [Test]
        public void SetTimeout_ReplacesOrInserts()
        {
            Assert.AreEqual(k_Shop.Replace("timeout 5", "timeout 2.5"), Doc(k_Shop).SetTimeout(2.5f));
            Assert.AreEqual("# 상점\ntimeout 20\ntap A", Doc("# 상점\ntap A").SetTimeout(20f));
        }

        [TestCase("Lobby/Shop")]
        [TestCase("Lobby/Shop Button")]
        [TestCase("열기/닫기")]
        [TestCase("A=B")]
        public void Format_ThenParse_KeepsPath(string path)
        {
            foreach (FlowCommand command in new[] { FlowCommand.Wait, FlowCommand.Gone, FlowCommand.Tap, FlowCommand.Text })
            {
                FlowStep step = Doc(FlowScript.Format(command, path, "1")).Items.Single().Step;
                Assert.AreEqual(command, step.Command);
                Assert.AreEqual(path, step.Path.Text);
            }
        }

        [TestCase("")]
        [TestCase("1,000 = G")]
        [TestCase("  앞뒤 빈칸 ")]
        [TestCase("\"따옴표\"")]
        [TestCase("\"")]
        [TestCase("불꽃의 검\\n100골드")]
        public void Format_ThenParse_KeepsText(string value) =>
            Assert.AreEqual(value, Doc(FlowScript.Format(FlowCommand.Text, "Gold", value)).Items.Single().Step.Value);

        [Test]
        public void Format_ThenParse_KeepsShot()
        {
            FlowStep step = Doc(FlowScript.Format(FlowCommand.Shot, "shop_1", "이름 | 가격")).Items.Single().Step;
            Assert.AreEqual("shop_1", step.ShotName);
            Assert.AreEqual("이름 | 가격", step.Value);
            Assert.AreEqual("shot shop_1", FlowScript.Format(FlowCommand.Shot, "shop_1"));
        }

        [Test]
        public void Format_EmptyPath_BecomesBrokenLine() =>
            StringAssert.Contains("경로가 없다", Doc(FlowScript.Format(FlowCommand.Tap, " ")).Items.Single().Error);
    }
}
