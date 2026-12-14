#if USE_HLOG
using System;
using System.Collections.Generic;
using InGameConsoleSystem.Editor;
using NUnit.Framework;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.TestTools;

namespace InGameConsoleSystem.Tests
{
    /// <summary>컴파일 메시지를 어셈블리별로 바꿔 두는 규칙, 바깥 기록 넣기</summary>
    public class HLogCompilerMessagesTests
    {
        private const string AsmA = "Library/ScriptAssemblies/A.dll";
        private const string AsmB = "Library/ScriptAssemblies/B.dll";

        private static CompilerMessage Message(CompilerMessageType type, string text) =>
            new CompilerMessage { type = type, message = text };

        private static HLogCompilerMessages.Item Item(string assembly, string text) =>
            new HLogCompilerMessages.Item { assembly = assembly, message = text, type = LogType.Warning };

        [Test]
        public void Replace_KeepsWarningsAndErrors_SkipsInfo()
        {
            var result = HLogCompilerMessages.Replace(new List<HLogCompilerMessages.Item>(), AsmA, new[]
            {
                Message(CompilerMessageType.Warning, "w"),
                Message(CompilerMessageType.Error, "e"),
                Message(CompilerMessageType.Info, "i")
            });

            Assert.AreEqual(2, result.Count);
            Assert.AreEqual(LogType.Warning, result[0].type);
            Assert.AreEqual("w", result[0].message);
            Assert.AreEqual(LogType.Error, result[1].type);
            Assert.AreEqual(AsmA, result[1].assembly);
        }

        [Test]
        public void Replace_SameAssembly_DropsOldMessages_KeepsOtherAssemblies()
        {
            var current = new List<HLogCompilerMessages.Item> { Item(AsmA, "old a"), Item(AsmB, "b") };

            var result = HLogCompilerMessages.Replace(current, AsmA, new[] { Message(CompilerMessageType.Warning, "new a") });

            CollectionAssert.AreEqual(new[] { "b", "new a" }, result.ConvertAll(i => i.message));
        }

        [Test]
        public void Replace_CleanCompile_RemovesThatAssembly()
        {
            var current = new List<HLogCompilerMessages.Item> { Item(AsmA, "a"), Item(AsmB, "b") };

            var result = HLogCompilerMessages.Replace(current, AsmA, new CompilerMessage[0]);

            CollectionAssert.AreEqual(new[] { "b" }, result.ConvertAll(i => i.message));
        }

        [Test]
        public void KeepExisting_DropsAssembliesNoLongerCompiled()
        {
            var current = new List<HLogCompilerMessages.Item> { Item(AsmA, "a"), Item(AsmB, "b") };

            var result = HLogCompilerMessages.KeepExisting(current, new HashSet<string> { AsmB });

            CollectionAssert.AreEqual(new[] { "b" }, result.ConvertAll(i => i.message));
        }

        [Test]
        public void DropErrorsNotCompiled_DropsStaleErrors_KeepsWarnings()
        {
            var current = new List<HLogCompilerMessages.Item>
            {
                new HLogCompilerMessages.Item { assembly = AsmA, message = "a error", type = LogType.Error },
                new HLogCompilerMessages.Item { assembly = AsmB, message = "b error", type = LogType.Error },
                new HLogCompilerMessages.Item { assembly = AsmB, message = "b warning", type = LogType.Warning },
            };

            var result = HLogCompilerMessages.DropErrorsNotCompiled(current, new HashSet<string> { AsmA });

            CollectionAssert.AreEqual(new[] { "a error", "b warning" }, result.ConvertAll(i => i.message),
                "다시 컴파일되지 않은 어셈블리의 오류는 고쳐진 것 (캐시), 경고는 그대로");
        }

        [Test]
        public void AddExternalEntry_RaisesLogAddedWithType()
        {
            // 사용자 HLog 상태(꺼짐 · 링 가득 참)에 기대지 않도록 개수 대신 이벤트로 받은 항목을 본다
            const string text = "HLogCompilerMessagesTests: test external entry";
            bool wasEnabled = HLogCore.IsLogEnabled;
            HLogCore.LogEntry received = null;
            Action<HLogCore.LogEntry> handler = e => { if (e.RawMessage == text) received = e; };
            HLogCore.OnLogAdded += handler;
            try
            {
                HLogCore.IsLogEnabled = true;
                HLogCore.AddExternalEntry(text, LogType.Warning);
            }
            finally
            {
                HLogCore.OnLogAdded -= handler;
                HLogCore.IsLogEnabled = wasEnabled;
            }

            Assert.IsNotNull(received);
            Assert.AreEqual(LogType.Warning, received.LogType);
        }

        // ---- HLogCore.SetCompilerMessages: 바꿔 끼우기 · Clear 뒤 남김 · 콜백 중복 거르기 ----

        private const string ErrA = "Assets/HLogTest.cs(1,1): error CS0103: HLogCompilerMessagesTests A";
        private const string ErrB = "Assets/HLogTest.cs(2,1): error CS0103: HLogCompilerMessagesTests B";
        private const string WarnA = "Assets/HLogTest.cs(3,1): warning CS0168: HLogCompilerMessagesTests W";

        private static KeyValuePair<string, LogType> Msg(string text, LogType type) => new KeyValuePair<string, LogType>(text, type);

        private static int CountOf(string text)
        {
            int n = 0;
            foreach (var entry in HLogCore.History) if (entry.RawMessage == text) n++;
            return n;
        }

        private List<KeyValuePair<string, LogType>> m_SavedCompilerMessages;
        private bool m_WasEnabled;

        [SetUp]
        public void SaveCompilerState()
        {
            // 지금 에디터의 컴파일 메시지를 시험 뒤 되돌린다
            var field = typeof(HLogCore).GetField("s_CompilerEntries", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            m_SavedCompilerMessages = new List<KeyValuePair<string, LogType>>();
            foreach (var entry in (HLogCore.LogEntry[])field.GetValue(null)) m_SavedCompilerMessages.Add(Msg(entry.RawMessage, entry.LogType));
            m_WasEnabled = HLogCore.IsLogEnabled;
            HLogCore.IsLogEnabled = true;
        }

        [TearDown]
        public void RestoreCompilerState()
        {
            HLogCore.SetCompilerMessages(m_SavedCompilerMessages);
            HLogCore.IsLogEnabled = m_WasEnabled;
        }

        [Test]
        public void SetCompilerMessages_ReplacesInsteadOfAppending()
        {
            HLogCore.SetCompilerMessages(new[] { Msg(ErrA, LogType.Error) });
            HLogCore.SetCompilerMessages(new[] { Msg(ErrA, LogType.Error) });
            Assert.AreEqual(1, CountOf(ErrA), "같은 컴파일 오류는 쌓이지 않음");

            HLogCore.SetCompilerMessages(new[] { Msg(ErrB, LogType.Error) });
            Assert.AreEqual(0, CountOf(ErrA), "고친 오류는 빠짐");
            Assert.AreEqual(1, CountOf(ErrB));

            HLogCore.SetCompilerMessages(new KeyValuePair<string, LogType>[0]);
            Assert.AreEqual(0, CountOf(ErrB), "깨끗하게 컴파일되면 비워짐");
        }

        private static HLogCore.LogEntry FindEntry(string text)
        {
            foreach (var entry in HLogCore.History) if (entry.RawMessage == text) return entry;
            return null;
        }

        [Test]
        public void SetCompilerMessages_SameMessage_KeepsEntryAndPosition()
        {
            HLogCore.SetCompilerMessages(new[] { Msg(ErrA, LogType.Error) });
            var first = FindEntry(ErrA);
            HLogCore.AddExternalEntry("HLogCompilerMessagesTests after", LogType.Log);

            HLogCore.SetCompilerMessages(new[] { Msg(ErrA, LogType.Error), Msg(ErrB, LogType.Error) });

            Assert.AreSame(first, FindEntry(ErrA), "그대로인 컴파일 오류는 같은 항목 (선택이 풀리지 않음)");
            var history = new List<HLogCore.LogEntry>(HLogCore.History);
            Assert.Less(history.IndexOf(first), history.FindIndex(e => e.RawMessage == "HLogCompilerMessagesTests after"), "자리도 그대로 (끝으로 옮기지 않음)");
            Assert.AreEqual(1, CountOf(ErrB), "새 오류만 뒤에 붙음");
        }

        [Test]
        public void SetCompilerMessages_SameWarningAfterClear_AddedBack()
        {
            HLogCore.SetCompilerMessages(new[] { Msg(WarnA, LogType.Warning) });
            HLogCore.Clear();
            Assert.AreEqual(0, CountOf(WarnA));

            HLogCore.SetCompilerMessages(new[] { Msg(WarnA, LogType.Warning) });
            Assert.AreEqual(1, CountOf(WarnA), "같은 항목을 그대로 쓰더라도 기록에서 빠졌으면 다시 넣음");
        }

        [Test]
        public void SetCompilerMessages_RaisesHistoryReplaced()
        {
            int raised = 0;
            Action handler = () => raised++;
            HLogCore.OnHistoryReplaced += handler;
            try
            {
                HLogCore.SetCompilerMessages(new[] { Msg(ErrA, LogType.Error) });
            }
            finally
            {
                HLogCore.OnHistoryReplaced -= handler;
            }
            Assert.AreEqual(1, raised);
        }

        [Test]
        public void Clear_KeepsCompilerErrors_DropsCompilerWarnings()
        {
            HLogCore.SetCompilerMessages(new[] { Msg(ErrA, LogType.Error), Msg(WarnA, LogType.Warning) });
            HLogCore.AddExternalEntry("HLogCompilerMessagesTests runtime", LogType.Error);

            HLogCore.Clear();

            Assert.AreEqual(1, CountOf(ErrA), "Unity 콘솔처럼 컴파일 오류는 Clear 뒤에도 남음");
            Assert.AreEqual(0, CountOf(WarnA), "컴파일 경고는 지움");
            Assert.AreEqual(0, CountOf("HLogCompilerMessagesTests runtime"), "런타임 에러는 지움");
        }

        [Test]
        public void UnityLogCallback_SameTextAsCompilerMessage_NotAddedAgain()
        {
            bool wasRunning = HLogCore.IsInitialized;
            HLogCore.Initialize();
            try
            {
                HLogCore.SetCompilerMessages(new[] { Msg(ErrA, LogType.Error) });
                LogAssert.Expect(LogType.Error, ErrA);
                Debug.LogError(ErrA); // 컴파일이 끝난 뒤 Unity가 콜백으로 같은 글을 또 보내는 것과 같음
                Assert.AreEqual(1, CountOf(ErrA));
            }
            finally
            {
                if (!wasRunning) HLogCore.Shutdown();
            }
        }

        [Test]
        public void SetCompilerMessages_RemovesSameTextThatArrivedByCallbackFirst()
        {
            bool wasRunning = HLogCore.IsInitialized;
            HLogCore.Initialize();
            try
            {
                HLogCore.SetCompilerMessages(new KeyValuePair<string, LogType>[0]);
                LogAssert.Expect(LogType.Error, ErrB);
                Debug.LogError(ErrB); // 콜백이 먼저 온 경우
                Assert.AreEqual(1, CountOf(ErrB));

                HLogCore.SetCompilerMessages(new[] { Msg(ErrB, LogType.Error) });
                Assert.AreEqual(1, CountOf(ErrB), "콜백으로 먼저 들어온 같은 글은 빼고 컴파일 메시지로 한 번만");
            }
            finally
            {
                if (!wasRunning) HLogCore.Shutdown();
            }
        }
    }
}
#endif
