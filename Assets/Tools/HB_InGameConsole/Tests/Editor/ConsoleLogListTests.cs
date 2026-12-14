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
            Assert.AreEqual(0, r.RemovedVisibleIndex, "보이던 로그가 밀려나면 보이는 목록에서 빠짐");
            Assert.AreEqual(0, list.Visible.Count);

            r = list.Add(Entry("i4"));
            Assert.AreEqual("i1", r.Evicted.Message);
            Assert.AreEqual(-1, r.RemovedVisibleIndex, "안 보이던 로그가 밀려나면 보이는 목록은 그대로");
            Assert.AreEqual(3, list.TotalCount);
        }

        [Test]
        public void Ring_Full_EvictsOldestNonErrorFirst_ErrorsKeepOrder()
        {
            var ring = new LogRing(4);
            ring.Push(Entry("e1", LogType.Error));
            ring.Push(Entry("x1", LogType.Exception));
            var w = Entry("w1", LogType.Warning);
            ring.Push(w);
            ring.Push(Entry("i1"));

            Assert.AreSame(w, ring.Push(Entry("i2")), "앞쪽 에러는 건너뛰고 가장 오래된 비에러를 버림");
            CollectionAssert.AreEqual(new[] { "e1", "x1", "i1", "i2" }, Messages(ring), "에러는 순서 그대로 남음");

            ring.Push(Entry("i3"));
            CollectionAssert.AreEqual(new[] { "e1", "x1", "i2", "i3" }, Messages(ring));
        }

        [Test]
        public void Ring_ErrorsAcrossArrayEnd_ShiftKeepsOrder()
        {
            // 링이 배열 끝을 넘은 상태에서 앞쪽 에러 묶음을 옮겨도 순서가 맞는지 (Array.Copy를 나눠 옮기는 길)
            var ring = new LogRing(5);
            for (int i = 0; i < 3; i++) ring.Push(Entry("old" + i));
            ring.Push(Entry("e1", LogType.Error));
            ring.Push(Entry("e2", LogType.Error));
            ring.Push(Entry("i1")); // old0 버림 → 시작 칸이 1
            ring.Push(Entry("i2")); // old1
            ring.Push(Entry("i3")); // old2 → 시작 칸 3, e1 e2가 배열 끝에 걸침
            CollectionAssert.AreEqual(new[] { "e1", "e2", "i1", "i2", "i3" }, Messages(ring));

            for (int i = 4; i < 12; i++) ring.Push(Entry("i" + i));
            CollectionAssert.AreEqual(new[] { "e1", "e2", "i9", "i10", "i11" }, Messages(ring), "어느 시작 칸에서도 에러는 앞에 그대로");

            ring.Push(Entry("e3", LogType.Error));
            ring.Push(Entry("e4", LogType.Error));
            ring.Push(Entry("e5", LogType.Error));
            CollectionAssert.AreEqual(new[] { "e1", "e2", "e3", "e4", "e5" }, Messages(ring));
            ring.Push(Entry("i12"));
            CollectionAssert.AreEqual(new[] { "e2", "e3", "e4", "e5", "i12" }, Messages(ring), "모두 에러면 가장 오래된 에러를 버림");
        }

        [Test]
        public void Ring_AllErrors_EvictsOldestError()
        {
            var ring = new LogRing(2);
            var e1 = Entry("e1", LogType.Error);
            ring.Push(e1);
            ring.Push(Entry("a1", LogType.Assert));
            Assert.AreSame(e1, ring.Push(Entry("i1")));
            CollectionAssert.AreEqual(new[] { "a1", "i1" }, Messages(ring));
        }

        [Test]
        public void Ring_RemoveAt_KeepsOrder()
        {
            var ring = new LogRing(4);
            for (int i = 0; i < 4; i++) ring.Push(Entry("m" + i));
            ring.RemoveAtIndex(2);
            CollectionAssert.AreEqual(new[] { "m0", "m1", "m3" }, Messages(ring));
            ring.Push(Entry("m4"));
            CollectionAssert.AreEqual(new[] { "m0", "m1", "m3", "m4" }, Messages(ring));
        }

        [Test]
        public void Ring_ErrorsPiledUp_InfoEvictedFromBack_KeepsOrder()
        {
            // 에러가 앞에 쌓이고 비에러가 끝 가까이에만 있으면 뒤쪽을 당기는 길로 버린다
            var ring = new LogRing(5);
            for (int i = 1; i <= 4; i++) ring.Push(Entry("e" + i, LogType.Error));
            ring.Push(Entry("i1"));
            for (int i = 2; i <= 6; i++)
            {
                Assert.AreEqual("i" + (i - 1), ring.Push(Entry("i" + i)).Message);
                CollectionAssert.AreEqual(new[] { "e1", "e2", "e3", "e4", "i" + i }, Messages(ring));
            }
        }

        [Test]
        public void Ring_RandomOps_MatchReferenceList()
        {
            // 시작 칸 · 배열 끝 걸침 · 앞뒤 옮기기 길을 고루 지나도록 무작위로 넣고 빼서 단순 목록과 비교한다
            var random = new System.Random(12345);
            var types = new[] { LogType.Log, LogType.Warning, LogType.Error, LogType.Exception };
            for (int capacity = 1; capacity <= 9; capacity++)
            {
                var ring = new LogRing(capacity);
                var expected = new List<HLogCore.LogEntry>();
                for (int step = 0; step < 400; step++)
                {
                    if (expected.Count > 0 && random.Next(5) == 0)
                    {
                        int index = random.Next(expected.Count);
                        ring.RemoveAtIndex(index);
                        expected.RemoveAt(index);
                    }
                    else
                    {
                        var entry = Entry("s" + step, types[random.Next(types.Length)]);
                        HLogCore.LogEntry evicted = null;
                        if (expected.Count == capacity)
                        {
                            int victim = expected.FindIndex(e => !LogRing.IsError(e.LogType));
                            if (victim < 0) victim = 0;
                            evicted = expected[victim];
                            expected.RemoveAt(victim);
                        }
                        expected.Add(entry);
                        Assert.AreSame(evicted, ring.Push(entry), $"capacity {capacity} step {step}");
                    }
                    CollectionAssert.AreEqual(expected, ring, $"capacity {capacity} step {step}");
                }
            }
        }

        [Test]
        public void Evicted_FromMiddleOfVisible_ReportsIndex()
        {
            var list = new ConsoleLogList(3);
            list.Add(Entry("e1", LogType.Error));
            list.Add(Entry("i1"));
            list.Add(Entry("i2"));

            var r = list.Add(Entry("i3"));
            Assert.AreEqual("i1", r.Evicted.Message, "에러는 남기고 가장 오래된 Info를 버림");
            Assert.AreEqual(1, r.RemovedVisibleIndex);
            CollectionAssert.AreEqual(new[] { "e1", "i2", "i3" }, Messages(list.Visible));
        }

        private static string[] Messages(LogRing ring)
        {
            var result = new string[ring.Count];
            for (int i = 0; i < ring.Count; i++) result[i] = ring[i].Message;
            return result;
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
            Assert.AreEqual(10000, HLogCore.DefaultMaxLogCount);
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

        [Test]
        public void Core_Full_KeepsErrors_DropsInfoFirst()
        {
            int original = HLogCore.MaxLogCount;
            bool wasEnabled = HLogCore.IsLogEnabled;
            try
            {
                HLogCore.IsLogEnabled = true;
                HLogCore.MaxLogCount = 100;
                HLogCore.Clear();
                // 컴파일 오류가 남아 있으면 Clear 뒤에도 있으므로 그만큼 뺀 자리에서 센다
                HLogCore.GetLogTypeCounts(out _, out _, out int baseErrors);
                HLogCore.AddExternalEntry("core error", LogType.Error);
                for (int i = 0; i < 300; i++) HLogCore.AddExternalEntry("m" + i, LogType.Log);

                Assert.AreEqual(100, HLogCore.HistoryCount);
                var history = HLogCore.History;
                Assert.AreEqual("core error", history[baseErrors].Message, "Info가 쏟아져도 에러는 남음");
                Assert.AreEqual("m299", history[99].Message);
                HLogCore.GetLogTypeCounts(out int info, out _, out int error);
                Assert.AreEqual(baseErrors + 1, error);
                Assert.AreEqual(99 - baseErrors, info);
            }
            finally
            {
                HLogCore.MaxLogCount = original;
                HLogCore.Clear();
                HLogCore.IsLogEnabled = wasEnabled;
            }
        }
#endif
    }
}
