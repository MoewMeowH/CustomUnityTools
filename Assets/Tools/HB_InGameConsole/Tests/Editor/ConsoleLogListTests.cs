using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace InGameConsoleSystem.Tests
{
    /// <summary>인게임 콘솔 로그 목록: 링 목록 · 필터(레벨 · 숨긴 태그 · 검색) · 상한으로 밀려남 · 한 줄 메시지 · 코어 상한</summary>
    public class ConsoleLogListTests
    {
        private static HLogCore.LogEntry Entry(string message, LogType type = LogType.Log) => new HLogCore.LogEntry(message, string.Empty, type);

        [Test]
        public void Ring_PushBeyondCapacity_EvictsOldest()
        {
            var ring = new LogRing(3);
            var a = Entry("a");
            Assert.IsNull(ring.Push(a));
            ring.Push(Entry("b"));
            ring.Push(Entry("c"));
            Assert.AreSame(a, ring.Push(Entry("d")));
            Assert.AreEqual(3, ring.Count);
            Assert.AreEqual("b", ring[0].Message);
            Assert.AreEqual("d", ring.Last.Message);
            Assert.AreEqual(3, ((IList)ring).Count, "ListView가 쓰는 IList.Count");
            Assert.AreEqual("c", ((HLogCore.LogEntry)((IList)ring)[1]).Message);
        }

        [Test]
        public void Ring_ResizeKeepsNewest()
        {
            var ring = new LogRing(5);
            for (int i = 0; i < 5; i++) ring.Push(Entry("m" + i));
            ring.Resize(2);
            Assert.AreEqual(2, ring.Count);
            Assert.AreEqual("m3", ring[0].Message);
            Assert.AreEqual("m4", ring[1].Message);
        }

        [Test]
        public void Filter_LevelTagSearch()
        {
            var list = new ConsoleLogList(10);
            list.Add(Entry("#Net# connected"));
            list.Add(Entry("#Ui# button warn", LogType.Warning));
            list.Add(Entry("plain error", LogType.Error));
            list.Add(Entry("assert failed", LogType.Assert));
            Assert.AreEqual(4, list.Visible.Count);

            list.SetLevel(ConsoleLevelFilter.Error);
            Assert.AreEqual(2, list.Visible.Count, "Error에는 Assert · Exception 포함");

            list.SetLevel(ConsoleLevelFilter.All);
            list.SetTagHidden("Net", true);
            Assert.AreEqual(3, list.Visible.Count);
            list.SetTagHidden(ConsoleLogList.UntaggedKey, true);
            Assert.AreEqual(1, list.Visible.Count, "태그 없는 로그는 [Untagged]로 숨김");
            Assert.AreEqual("Ui", list.Visible[0].Tag);

            list.ShowAllTags();
            list.SetSearch("!error");
            Assert.AreEqual(3, list.Visible.Count, "!단어는 제외 검색");
            list.SetSearch("  BUTTON ");
            Assert.AreEqual(1, list.Visible.Count, "대소문자 무시 · 앞뒤 공백 무시");
        }

        [Test]
        public void HiddenTag_NewLogsOfThatTagStayHidden_NewTagsVisible()
        {
            var list = new ConsoleLogList(10);
            list.SetTagHidden("Net", true);
            Assert.IsFalse(list.Add(Entry("#Net# a")).AddedToVisible);
            Assert.IsTrue(list.Add(Entry("#Audio# b")).AddedToVisible, "숨긴 태그만 기억하므로 새 태그는 보임 (에디터 창과 같음)");
        }

        [Test]
        public void Evicted_VisibleFrontRemoved_OnlyWhenItWasVisible()
        {
            var list = new ConsoleLogList(3);
            list.SetLevel(ConsoleLevelFilter.Warning);
            list.Add(Entry("w1", LogType.Warning));
            list.Add(Entry("i1"));
            list.Add(Entry("i2"));

            var r = list.Add(Entry("i3"));
            Assert.AreEqual("w1", r.Evicted.Message);
            Assert.AreEqual(1, r.RemovedFromVisibleFront, "보이던 로그가 밀려나면 보이는 목록 앞에서 빠짐");
            Assert.AreEqual(0, list.Visible.Count);

            r = list.Add(Entry("i4"));
            Assert.AreEqual("i1", r.Evicted.Message);
            Assert.AreEqual(0, r.RemovedFromVisibleFront, "안 보이던 로그가 밀려나면 보이는 목록은 그대로");
            Assert.AreEqual(3, list.TotalCount);
        }

        [Test]
        public void ResetFrom_TakesNewestUpToCapacity_AndAppliesFilter()
        {
            var history = new List<HLogCore.LogEntry>();
            for (int i = 0; i < 8; i++) history.Add(Entry("m" + i, i % 2 == 0 ? LogType.Log : LogType.Warning));
            var list = new ConsoleLogList(5);
            list.SetLevel(ConsoleLevelFilter.Warning);
            list.ResetFrom(history, 5);
            Assert.AreEqual(5, list.TotalCount);
            Assert.AreEqual(3, list.Visible.Count, "최신 5개 m3..m7 중 Warning은 m3 · m5 · m7");
            Assert.AreEqual("m3", list.Visible[0].Message);
        }

        [Test]
        public void SetCapacity_TrimsAndReturnsChanged()
        {
            var list = new ConsoleLogList(5);
            for (int i = 0; i < 5; i++) list.Add(Entry("m" + i));
            var before = list.Visible;
            Assert.IsTrue(list.SetCapacity(2));
            Assert.AreEqual(2, list.TotalCount);
            Assert.AreEqual("m3", list.Visible[0].Message);
            Assert.AreNotSame(before, list.Visible, "보이는 목록이 새 객체 → UI가 itemsSource를 다시 건다");
            Assert.IsFalse(list.SetCapacity(2));
        }

        [Test]
        public void LevelMask_EditorToggles()
        {
            var list = new ConsoleLogList(10);
            list.Add(Entry("i"));
            list.Add(Entry("w", LogType.Warning));
            list.Add(Entry("e", LogType.Exception));
            list.SetLevelMask(true, false, true);
            Assert.AreEqual(2, list.Visible.Count);
            list.SetLevelMask(false, false, false);
            Assert.AreEqual(0, list.Visible.Count);
            list.SetLevel(ConsoleLevelFilter.All);
            Assert.AreEqual(3, list.Visible.Count, "인게임 한 개 고르기가 토글 셋을 덮음");
            list.SetLevel((ConsoleLevelFilter)99);
            Assert.AreEqual(3, list.Visible.Count, "범위 밖 값은 거르지 않음 (공개 SetFilter(int))");
        }

        [Test]
        public void SearchNarrowing_SameResultAsFullFilter()
        {
            var a = new ConsoleLogList(50);
            var b = new ConsoleLogList(50);
            string[] words = { "alpha", "alphabet", "beta", "ALPHA beta", "gamma alp" };
            for (int i = 0; i < 40; i++)
            {
                var e = Entry(words[i % words.Length] + " " + i);
                a.Add(e);
                b.Add(e);
            }
            a.SetSearch("al");
            var before = a.Visible;
            a.SetSearch("alph");
            Assert.AreSame(before, a.Visible, "좁히기는 보이는 목록 안에서 당겨 채움 (새 배열 없음)");
            b.SetSearch("alph");
            CollectionAssert.AreEqual(b.Visible, a.Visible, "보이는 목록만 거른 결과 = 전체를 거른 결과");

            a.SetSearch("!alph");
            b.SetSearch("!alph");
            CollectionAssert.AreEqual(b.Visible, a.Visible);
            Assert.IsTrue(a.IsSameSearch(" !alph "));
            Assert.IsFalse(a.IsSameSearch("alph"));
        }

        [Test]
        public void Ring_IsReadOnlyList_ForEditorSelection()
        {
            var ring = new LogRing(3);
            ring.Push(Entry("a"));
            ring.Push(Entry("b"));
            IReadOnlyList<HLogCore.LogEntry> list = ring;
            Assert.AreEqual(2, list.Count);
            var set = new HashSet<HLogCore.LogEntry>(list);
            Assert.AreEqual(2, set.Count);
        }

        [Test]
        public void ConfigureThenReset_AppliesAllFilters()
        {
            var history = new List<HLogCore.LogEntry> { Entry("#Net# a"), Entry("#Ui# b", LogType.Warning), Entry("plain c") };
            var list = new ConsoleLogList(10);
            list.Configure(true, false, true, new[] { "Net" }, "  c ");
            list.ResetFrom(history, 10);
            Assert.AreEqual(1, list.Visible.Count);
            Assert.AreEqual("plain c", list.Visible[0].Message);
            list.SetHiddenTags(new List<string>());
            list.SetSearch(string.Empty);
            Assert.AreEqual(2, list.Visible.Count, "Warning은 꺼 둔 채");
        }

        [Test]
        public void ShowOnly_HidesOthers()
        {
            var list = new ConsoleLogList(10);
            list.Add(Entry("#Net# a"));
            list.Add(Entry("#Ui# b"));
            list.Add(Entry("c"));
            list.ShowOnly("Ui", new[] { ConsoleLogList.UntaggedKey, "Net", "Ui" });
            Assert.AreEqual(1, list.Visible.Count);
            Assert.AreEqual("Ui", list.Visible[0].Tag);
            Assert.IsTrue(list.IsTagHidden(ConsoleLogList.UntaggedKey));
        }

        [Test]
        public void CountByTag_CountsAllReceived()
        {
            var list = new ConsoleLogList(10);
            list.SetLevel(ConsoleLevelFilter.Error);
            list.Add(Entry("#Net# a"));
            list.Add(Entry("#net# b"));
            list.Add(Entry("c"));
            var counts = list.CountByTag();
            Assert.AreEqual(2, counts["Net"], "필터와 무관 · 대소문자 무시");
            Assert.AreEqual(1, counts[ConsoleLogList.UntaggedKey]);
        }

        [Test]
        public void SingleLineMessage_FirstLineAndLength()
        {
            Assert.AreEqual("short", HLogCore.LogEntry.MakeSingleLine("short"));
            Assert.AreEqual("line1 ...", HLogCore.LogEntry.MakeSingleLine("line1\nline2"));
            Assert.AreEqual("line1 ...", HLogCore.LogEntry.MakeSingleLine("line1\r\nline2"));
            Assert.AreEqual("=== Report === ...", HLogCore.LogEntry.MakeSingleLine("\n  === Report ===\nrow1"), "앞쪽 빈 줄은 건너뜀");
            Assert.AreEqual("trimmed", HLogCore.LogEntry.MakeSingleLine("\r\n trimmed"));
            Assert.AreEqual(string.Empty, HLogCore.LogEntry.MakeSingleLine(" \n "));
            string longText = new string('x', 500);
            Assert.AreEqual(304, HLogCore.LogEntry.MakeSingleLine(longText).Length, "300자 + \" ...\"");
        }

        [Test]
        public void ClampMaxLogCount_Range()
        {
            Assert.AreEqual(HLogCore.MinMaxLogCount, HLogCore.ClampMaxLogCount(0));
            Assert.AreEqual(HLogCore.MaxMaxLogCount, HLogCore.ClampMaxLogCount(1000000));
            Assert.AreEqual(5000, HLogCore.ClampMaxLogCount(5000));
            Assert.AreEqual(5000, HLogCore.DefaultMaxLogCount);
        }

#if USE_HLOG
        [Test]
        public void Core_MaxLogCount_CodeValueWinsOverSettingsOnInitialize()
        {
            int original = HLogCore.MaxLogCount;
            var applied = typeof(HLogCore).GetField("s_CapacityFromSettingsApplied", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(applied);
            bool wasApplied = (bool)applied.GetValue(null);
            bool wasRunning = HLogCore.IsInitialized;
            try
            {
                // 세션 첫 Initialize 전 상태를 만든 뒤 코드로 값을 넣는다
                applied.SetValue(null, false);
                HLogCore.MaxLogCount = 321;
                if (wasRunning) HLogCore.Shutdown();
                HLogCore.Initialize();
                Assert.AreEqual(321, HLogCore.MaxLogCount, "코드로 넣은 값은 첫 Initialize가 설정 값으로 덮지 않음");
            }
            finally
            {
                if (!wasRunning) HLogCore.Shutdown();
                applied.SetValue(null, wasApplied);
                HLogCore.MaxLogCount = original;
                applied.SetValue(null, wasApplied);
            }
        }

        [Test]
        public void Core_MaxLogCount_TrimsHistoryAndCapsNewLogs()
        {
            int original = HLogCore.MaxLogCount;
            try
            {
                HLogCore.Clear();
                HLogCore.MaxLogCount = 150;
                for (int i = 0; i < 150; i++) HLogCore.AddExternalEntry("m" + i, LogType.Log);
                HLogCore.MaxLogCount = 1; // 범위 밖 → 100
                Assert.AreEqual(100, HLogCore.MaxLogCount);
                Assert.AreEqual(100, HLogCore.HistoryCount, "줄이면 오래된 것부터 버림");
                Assert.AreEqual("m50", HLogCore.History[0].Message);

                HLogCore.AddExternalEntry("new", LogType.Warning);
                Assert.AreEqual(100, HLogCore.HistoryCount);
                Assert.AreEqual("m51", HLogCore.History[0].Message);
                HLogCore.GetLogTypeCounts(out int info, out int warning, out _);
                Assert.AreEqual(99, info, "버린 로그는 개수에서도 빠짐");
                Assert.AreEqual(1, warning);
            }
            finally
            {
                HLogCore.MaxLogCount = original;
                HLogCore.Clear();
            }
        }
#endif
    }
}
