#if USE_HLOG
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace InGameConsoleSystem.Editor
{
    /// <summary>
    /// 컴파일 경고 · 오류(Roslyn 분석기 진단 포함)를 Unity 콘솔처럼 HLog에 둔다: 컴파일이 끝날 때마다 바꿔 끼우고(쌓이지 않음), 도메인 리로드 너머로 남긴다.
    /// 어셈블리별로 SessionState에 두고, 컴파일이 끝날 때(실패하면 리로드가 없어 옛 도메인에서) · 리로드 직후 HLog에 넣는다.
    /// 다시 컴파일된 어셈블리의 목록만 바뀐다 (깨끗하면 비워진다). 로그 콜백으로 같은 글이 또 오는 것은 HLogCore가 거른다.
    /// 에디트 모드용이다: Play 진입 · Play 중 컴파일 · 리로드에는 넣지 않는다.
    /// </summary>
    [InitializeOnLoad]
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class HLogCompilerMessages
    {
        internal const string SessionKey = "HB.InGameConsole.CompilerMessages";

        [Serializable]
        internal sealed class Item
        {
            public string assembly;
            public string message;
            public LogType type;
        }

        [Serializable]
        private sealed class Store
        {
            public List<Item> items = new List<Item>();
        }

        static HLogCompilerMessages()
        {
            CompilationPipeline.assemblyCompilationFinished -= OnAssemblyCompilationFinished;
            CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompilationFinished;
            CompilationPipeline.compilationStarted -= OnCompilationStarted;
            CompilationPipeline.compilationStarted += OnCompilationStarted;
            CompilationPipeline.compilationFinished -= OnCompilationFinished;
            CompilationPipeline.compilationFinished += OnCompilationFinished;
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;

            // 지워졌거나 심볼로 빠진 어셈블리, 플레이어 빌드 컴파일 결과는 다시 컴파일되지 않아 목록이 바뀌지 않는다 → 여기서 버린다
            var items = KeepExisting(Load(), EditorOutputPaths());
            Save(items);
            Apply(items);
        }

        private static HashSet<string> EditorOutputPaths()
        {
            var paths = new HashSet<string>();
            foreach (var assembly in CompilationPipeline.GetAssemblies())
            {
                paths.Add(assembly.outputPath);
            }
            return paths;
        }

        // 이번 컴파일에서 다시 컴파일된 어셈블리 (출력 경로)
        private static readonly HashSet<string> s_CompiledThisPass = new HashSet<string>();

        private static void OnCompilationStarted(object context)
        {
            s_CompiledThisPass.Clear();
        }

        private static void OnAssemblyCompilationFinished(string assembly, CompilerMessage[] messages)
        {
            s_CompiledThisPass.Add(assembly);
            Save(Replace(Load(), assembly, messages));
        }

        // 어셈블리마다 넣지 않고 모두 끝난 뒤 한 번 (목록을 다시 채우는 이벤트가 한 번만 나게)
        private static void OnCompilationFinished(object context)
        {
            // 플레이어 빌드 컴파일 결과가 섞이지 않게 에디터 어셈블리 항목만 둔다.
            // 캐시로 고쳐지면 다시 컴파일된 어셈블리가 하나도 없을 수 있으므로 오류 지우기는 조건 없이 한다 (에디터 컴파일 오류가 있으면 플레이어 빌드는 막힌다)
            var items = DropErrorsNotCompiled(KeepExisting(Load(), EditorOutputPaths()), s_CompiledThisPass);
            Save(items);
            // Play 버튼이 띄운 컴파일이 실패하면 Play로 들어가지 않으므로 Play 진입 예정(isPlayingOrWillChangePlaymode)이 아니라 실제 Play 중만 거른다
            if (EditorApplication.isPlaying) return;
            Apply(items);
        }

        /// <summary>
        /// 이번에 다시 컴파일되지 않은 어셈블리의 오류를 뺀다 (경고는 둔다). 실패한 어셈블리는 컴파일마다 다시 컴파일되므로,
        /// 다시 컴파일되지 않았다면 고쳐진 것이다 — 마지막으로 성공했던 내용으로 되돌리면 캐시를 써서 컴파일 메시지가 오지 않는다.
        /// </summary>
        internal static List<Item> DropErrorsNotCompiled(List<Item> current, HashSet<string> compiledThisPass)
        {
            return current.FindAll(item => item.type != LogType.Error || compiledThisPass.Contains(item.assembly));
        }

        private static void Apply(List<Item> items)
        {
            HLogCore.SetCompilerMessages(items.ConvertAll(item => new KeyValuePair<string, LogType>(item.message, item.type)));
        }

        /// <summary>그 어셈블리의 항목을 이번 메시지(경고 · 오류만)로 바꾼다. 다른 어셈블리 항목은 그대로 둔다.</summary>
        internal static List<Item> Replace(List<Item> current, string assembly, CompilerMessage[] messages)
        {
            var result = new List<Item>(current.Count + messages.Length);
            foreach (var item in current)
            {
                if (item.assembly != assembly) result.Add(item);
            }
            foreach (var message in messages)
            {
                if (message.type == CompilerMessageType.Info) continue;
                result.Add(new Item
                {
                    assembly = assembly,
                    message = message.message,
                    type = message.type == CompilerMessageType.Error ? LogType.Error : LogType.Warning
                });
            }
            return result;
        }

        /// <summary>지금 에디터 컴파일 대상인 어셈블리(출력 경로)의 항목만 남긴다.</summary>
        internal static List<Item> KeepExisting(List<Item> current, HashSet<string> existingOutputPaths)
        {
            return current.FindAll(item => existingOutputPaths.Contains(item.assembly));
        }

        private static List<Item> Load()
        {
            string json = SessionState.GetString(SessionKey, string.Empty);
            if (string.IsNullOrEmpty(json)) return new List<Item>();
            return JsonUtility.FromJson<Store>(json).items;
        }

        private static void Save(List<Item> items)
        {
            if (items.Count == 0)
            {
                SessionState.EraseString(SessionKey);
                return;
            }
            SessionState.SetString(SessionKey, JsonUtility.ToJson(new Store { items = items }));
        }
    }
}
#endif
