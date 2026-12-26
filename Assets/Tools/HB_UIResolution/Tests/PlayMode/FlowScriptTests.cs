using System.Collections.Generic;
using System.Linq;
using HB.UIResolution.Flow;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HB.UIResolution.Tests
{
    /// <summary>플로우 파일 읽기와 경로 비교. Input System이 없는 프로젝트의 EditMode 테스트가 깨지지 않게 이 어셈블리에 둔다.</summary>
    public class FlowScriptTests
    {
        private readonly List<GameObject> m_Created = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in m_Created)
                Object.DestroyImmediate(go);
            m_Created.Clear();
        }

        private static FlowScript ParseOk(string text)
        {
            var errors = new List<FlowError>();
            FlowScript script = FlowScript.Parse(text, errors);
            Assert.IsEmpty(errors);
            return script;
        }

        private static string ParseError(string text)
        {
            var errors = new List<FlowError>();
            FlowScript.Parse(text, errors);
            Assert.AreEqual(1, errors.Count, string.Join("\n", errors));
            return errors[0].ToString();
        }

        private Transform Create(string name, Transform parent = null)
        {
            var go = new GameObject(name);
            m_Created.Add(go);
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        [Test]
        public void Parse_ReadsEveryCommand_AndKeepsLineNumbers()
        {
            FlowScript script = ParseOk("# 상점\r\ntimeout 2.5\r\n\r\nwait  Lobby/Shop\r\ntap Lobby/Shop\r\nshot shop_open | 이름 | 가격\r\ntext Lobby/Gold = 1,000 = G\r\ngone Shop\r\nshot last");
            Assert.AreEqual(2.5f, script.TimeoutSeconds);
            CollectionAssert.AreEqual(
                new[] { FlowCommand.Wait, FlowCommand.Tap, FlowCommand.Shot, FlowCommand.Text, FlowCommand.Gone, FlowCommand.Shot },
                script.Steps.Select(s => s.Command));
            CollectionAssert.AreEqual(new[] { 4, 5, 6, 7, 8, 9 }, script.Steps.Select(s => s.Line));
            Assert.AreEqual("Lobby/Shop", script.Steps[1].Path.Text);
            Assert.AreEqual("shop_open", script.Steps[2].ShotName);
            Assert.AreEqual("이름 | 가격", script.Steps[2].Value);
            Assert.AreEqual("1,000 = G", script.Steps[3].Value);
            Assert.AreEqual(string.Empty, script.Steps[5].Value);
        }

        [Test]
        public void Parse_QuotedPathAndValue_KeepSpaces()
        {
            FlowScript script = ParseOk("tap \"Shop Popup/Buy Button\"\ntext \"Gold Text\" = \" 900 \"\ntext Memo =");
            Assert.AreEqual("Shop Popup/Buy Button", script.Steps[0].Path.Text);
            Assert.AreEqual("Gold Text", script.Steps[1].Path.Text);
            Assert.AreEqual(" 900 ", script.Steps[1].Value);
            Assert.AreEqual(string.Empty, script.Steps[2].Value);
        }

        [TestCase("click Shop", "모르는 말")]
        [TestCase("tap", "경로가 없다")]
        [TestCase("tap Shop//Buy", "빈 이름")]
        [TestCase("tap Buy Button", "큰따옴표로 감싼다")]
        [TestCase("tap \"Buy Button", "닫히지 않았다")]
        [TestCase("text Gold 900", "text 경로 = 값")]
        [TestCase("shot | 봐줄 것", "이름을 적는다")]
        [TestCase("shot a/b", "파일 이름")]
        [TestCase("shot a\nshot A", "두 번 썼다")]
        [TestCase("timeout 0\nshot a", "0보다 큰 초")]
        [TestCase("shot a\ntimeout 3", "맨 위에")]
        [TestCase("# 주석만", "한 줄도 없다")]
        public void Parse_WrongLine_SaysWhy(string text, string expected) => StringAssert.Contains(expected, ParseError(text));

        [Test]
        public void Parse_ReportsAllWrongLines_WithNumbers()
        {
            var errors = new List<FlowError>();
            FlowScript.Parse("click A\ntap B\nshot", errors);
            Assert.AreEqual(2, errors.Count);
            StringAssert.StartsWith("1번째 줄", errors[0].ToString());
            StringAssert.StartsWith("3번째 줄", errors[1].ToString());
        }

        [Test]
        public void Path_MatchesTail_AndIgnoresClone()
        {
            Transform canvas = Create("Canvas");
            Transform popup = Create("ShopPopup(Clone)", canvas);
            Transform buy = Create("BuyButton", popup);
            Assert.IsTrue(FlowPath.Parse("BuyButton").Matches(buy));
            Assert.IsTrue(FlowPath.Parse("ShopPopup/BuyButton").Matches(buy));
            Assert.IsTrue(FlowPath.Parse("ShopPopup(Clone)/BuyButton").Matches(buy));
            Assert.IsTrue(FlowPath.Parse("Canvas/ShopPopup/BuyButton").Matches(buy));
            Assert.IsFalse(FlowPath.Parse("Canvas/BuyButton").Matches(buy));
            Assert.IsFalse(FlowPath.Parse("Root/Canvas/ShopPopup/BuyButton").Matches(buy));
            Assert.IsFalse(FlowPath.Parse("Popup/BuyButton").Matches(buy));
        }

        [Test]
        public void Path_Index_PicksAmongSameNameSiblings()
        {
            Transform list = Create("List");
            Create("Header", list);
            Transform first = Create("Slot(Clone)", list);
            Transform second = Create("Slot(Clone)", list);
            Transform buy = Create("Buy", second);
            Assert.IsTrue(FlowPath.Parse("Slot").Matches(first));
            Assert.IsTrue(FlowPath.Parse("Slot").Matches(second));
            Assert.IsFalse(FlowPath.Parse("Slot[1]").Matches(first));
            Assert.IsTrue(FlowPath.Parse("Slot[1]/Buy").Matches(buy));
            Assert.AreEqual("List/Slot[1]/Buy", FlowPath.Describe(buy));
        }

        [Test]
        public void Path_SameNameRoots_AreNumbered_PersistentLast()
        {
            Transform persistent = Create("Buy", Create("Root"));
            Object.DontDestroyOnLoad(persistent.root.gameObject);
            Transform first = Create("Buy", Create("Root"));
            Transform second = Create("Buy", Create("Root"));
            Scene before = FlowPath.PersistentScene;
            FlowPath.PersistentScene = persistent.gameObject.scene;
            try
            {
                Assert.AreEqual("Root[0]/Buy", FlowPath.Describe(first));
                Assert.AreEqual("Root[1]/Buy", FlowPath.Describe(second));
                Assert.AreEqual("Root[2]/Buy", FlowPath.Describe(persistent));
                Assert.IsTrue(FlowPath.Parse("Root[1]/Buy").Matches(second));
                Assert.IsFalse(FlowPath.Parse("Root[1]/Buy").Matches(first));
                Assert.IsTrue(FlowPath.Parse("Root[2]/Buy").Matches(persistent));
            }
            finally
            {
                FlowPath.PersistentScene = before;
            }
        }

        [Test]
        public void Describe_WithSpaces_CanBePastedIntoFlow()
        {
            Transform buy = Create("Buy Button", Create("Shop Popup"));
            string path = FlowPath.Describe(buy);
            Assert.AreEqual("\"Shop Popup/Buy Button\"", path);
            Assert.IsTrue(ParseOk("tap " + path).Steps[0].Path.Matches(buy));
        }

        [Test]
        public void Path_NameWithSlash_MatchesAsWritten()
        {
            Transform bar = Create("Bar", Create("Canvas"));
            Transform toggle = Create("열기/닫기", bar);
            Transform icon = Create("Icon", toggle);
            Assert.IsTrue(FlowPath.Parse("열기/닫기").Matches(toggle));
            Assert.IsTrue(FlowPath.Parse("Canvas/Bar/열기/닫기").Matches(toggle));
            Assert.IsTrue(FlowPath.Parse("열기/닫기/Icon").Matches(icon));
            Assert.IsFalse(FlowPath.Parse("닫기").Matches(toggle));
            Assert.IsFalse(FlowPath.Parse("Foo/열기/닫기").Matches(toggle));
            Assert.IsTrue(FlowPath.Parse("Foo/열기/닫기").MatchesLastName(toggle));
            Assert.AreEqual("Canvas/Bar/열기/닫기/Icon", FlowPath.Describe(icon));
        }

        [Test]
        public void Path_NameWithSlash_CanBeNumberedAndSpaced()
        {
            Transform bar = Create("Bar");
            Transform first = Create("On / Off", bar);
            Transform second = Create("On / Off(Clone)", bar);
            string path = FlowPath.Describe(second);
            Assert.AreEqual("\"Bar/On / Off[1]\"", path);
            FlowPath parsed = ParseOk("tap " + path).Steps[0].Path;
            Assert.IsTrue(parsed.Matches(second));
            Assert.IsFalse(parsed.Matches(first));
        }

        [Test]
        public void Path_NameWithBrackets_MatchesAsWritten()
        {
            Transform slot = Create("Slot[3]");
            Assert.IsTrue(FlowPath.Parse("Slot[3]").Matches(slot));
        }
    }
}
