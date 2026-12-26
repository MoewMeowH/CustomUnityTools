using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// Game 뷰 해상도를 바꾸고 되돌린다. Unity internal API를 리플렉션으로 부르는 곳은 이 클래스뿐이다 —
    /// Unity 버전이 바뀌어 멤버가 없어지면 <see cref="FindMissingMembers"/>와 그 검사 테스트가 알린다.
    /// <para>
    /// Game 뷰 사이즈 목록(GameViewSizes)은 모든 프로젝트 · Unity 버전이 같이 쓰는 사용자 전역 파일에 바로 저장된다.
    /// 그래서 이름 붙은 임시 슬롯 하나만 쓰고(<c>SetCustomResolution</c>은 같은 이름이면 슬롯을 재사용한다) <see cref="End"/>에서 지운다.
    /// </para>
    /// <para>
    /// 원래 선택은 SessionState에 둔다 — Begin 뒤 Play 모드 진입으로 도메인이 다시 로드돼도 End가 되돌릴 수 있게.
    /// 사이즈 목록은 빌드 타깃별 그룹으로 나뉘므로 그룹 종류도 함께 둔다. Begin 뒤 빌드 타깃이 바뀌면 End는 원래 그룹의 슬롯만 지우고 선택은 되돌리지 않는다.
    /// </para>
    /// </summary>
    internal static class GameViewResolution
    {
        internal const string SlotName = "HB_UIResolution";

        private const string k_OriginalIndexKey = "HB.UIResolution.OriginalSizeIndex";
        private const string k_GroupTypeKey = "HB.UIResolution.SizeGroupType";
        private const string k_OriginalTextKey = "HB.UIResolution.OriginalSizeText";
        private const BindingFlags k_All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private sealed class Api
        {
            public Type GameView;
            public MethodInfo GetMainPlayModeView;
            public MethodInfo SetCustomResolution;
            public PropertyInfo SelectedSizeIndex;
            public MethodInfo SizeSelectionCallback;
            public PropertyInfo SizesInstance;
            public PropertyInfo CurrentGroup;
            public PropertyInfo CurrentGroupType;
            public MethodInfo GetGroup;
            public MethodInfo Save;
            public MethodInfo GetBuiltinCount;
            public MethodInfo GetCustomCount;
            public MethodInfo GetGameViewSize;
            public MethodInfo RemoveCustomSize;
            public PropertyInfo BaseText;
        }

        private static Api s_Api;

        /// <summary>이 클래스가 쓰는 internal 타입 · 멤버 중 이 Unity 버전에서 못 찾은 것. 비어 있으면 지원된다.</summary>
        internal static IReadOnlyList<string> FindMissingMembers()
        {
            var missing = new List<string>();
            Resolve(missing);
            return missing;
        }

        /// <summary>Begin 뒤 End 전인가 (도메인 다시 로드를 넘어 유지된다).</summary>
        internal static bool IsActive => SessionState.GetInt(k_OriginalIndexKey, -1) >= 0;

        /// <summary>
        /// 지금 선택된 Game 뷰 사이즈를 기억한다. 앞 실행이 끝나지 못해 남은 임시 슬롯이 있으면 먼저 지운다.
        /// </summary>
        internal static void Begin()
        {
            Api api = RequireApi();
            if (IsActive)
                throw new InvalidOperationException("GameViewResolution.Begin이 이미 불렸다. End를 먼저 부른다 (앞 실행의 End가 예외로 끝났다면 End를 다시 부르면 풀린다).");

            EditorWindow view = MainGameView(api);
            int index = (int)api.SelectedSizeIndex.GetValue(view);
            object sizes = api.SizesInstance.GetValue(null);
            object group = api.CurrentGroup.GetValue(sizes);
            int adjusted = RemoveSlots(api, group, index, out int removed);
            if (adjusted != index)
                Select(api, view, adjusted);
            if (removed > 0)
                api.Save.Invoke(sizes, new object[] { true });
            SessionState.SetInt(k_GroupTypeKey, Convert.ToInt32(api.CurrentGroupType.GetValue(sizes)));
            SessionState.SetString(k_OriginalTextKey, SizeText(api, group, adjusted));
            SessionState.SetInt(k_OriginalIndexKey, adjusted);
        }

        /// <summary>Game 뷰를 고정 해상도 <paramref name="width"/>×<paramref name="height"/>로 바꾼다. <c>Screen</c> 값은 다음 프레임에 바뀐다.</summary>
        internal static void Set(int width, int height)
        {
            if (width <= 0 || height <= 0)
                throw new ArgumentOutOfRangeException(nameof(width), $"해상도는 1 이상이어야 한다: {width}x{height}");
            Api api = RequireApi();
            if (!IsActive)
                throw new InvalidOperationException("GameViewResolution.Set 전에 Begin을 부른다.");
            int groupType = SessionState.GetInt(k_GroupTypeKey, -1);
            int current = Convert.ToInt32(api.CurrentGroupType.GetValue(api.SizesInstance.GetValue(null)));
            if (current != groupType)
                throw new InvalidOperationException($"Begin 뒤 Game 뷰 사이즈 그룹(빌드 타깃)이 바뀌었다 ({groupType} → {current}). End로 정리한 뒤 다시 시작한다.");

            EditorWindow view = MainGameView(api);
            api.SetCustomResolution.Invoke(view, new object[] { new Vector2(width, height), SlotName });
        }

        /// <summary>
        /// 원래 선택으로 되돌리고 임시 슬롯을 지운 뒤 저장한다. Begin 상태가 아니면 아무것도 하지 않고 true.
        /// 선택까지 되돌렸으면 true. 메인 Play 뷰가 Game 뷰가 아니거나(예: Device Simulator), Begin 뒤 사이즈 그룹이 바뀌었거나,
        /// 원래 선택한 사이즈를 찾지 못하면 임시 슬롯만 지우고 false — 이때도 Begin 상태는 풀린다.
        /// 저장 중 예외가 나면 Begin 상태가 남는다 (원인을 고친 뒤 End를 다시 부르면 된다).
        /// </summary>
        internal static bool End()
        {
            int original = SessionState.GetInt(k_OriginalIndexKey, -1);
            if (original < 0)
                return true;

            Api api = RequireApi();
            EditorWindow view = TryMainGameView(api);
            object sizes = api.SizesInstance.GetValue(null);
            int groupType = SessionState.GetInt(k_GroupTypeKey, -1);
            Type groupEnum = api.GetGroup.GetParameters()[0].ParameterType;
            object group = api.GetGroup.Invoke(sizes, new[] { Enum.ToObject(groupEnum, groupType) });
            bool restored = false;
            if (view != null && Convert.ToInt32(api.CurrentGroupType.GetValue(sizes)) == groupType)
            {
                int target = FindOriginal(api, group, original, SessionState.GetString(k_OriginalTextKey, null));
                if (target >= 0)
                {
                    // 슬롯을 먼저 지우면 Game 뷰가 선택 인덱스를 스스로 당겨 놓아, 같은 인덱스를 고르는 콜백이 크기를 갱신하지 않는다 (6.3 실측).
                    // 그래서 지우기 전 목록 기준으로 먼저 고르고, 지워서 인덱스가 당겨졌을 때만 다시 고른다.
                    Select(api, view, target);
                    int after = RemoveSlots(api, group, target, out _);
                    if (after != target)
                        Select(api, view, after);
                    restored = true;
                }
                else
                {
                    RemoveSlots(api, group, 0, out _);
                }
            }
            else
            {
                RemoveSlots(api, group, original, out _);
            }
            api.Save.Invoke(sizes, new object[] { true });
            SessionState.EraseInt(k_OriginalIndexKey);
            SessionState.EraseInt(k_GroupTypeKey);
            SessionState.EraseString(k_OriginalTextKey);
            if (view != null)
                view.Repaint();
            return restored;
        }

        /// <summary>
        /// Begin 때 고른 사이즈의 지금 인덱스. 인덱스 자리의 표시 이름이 같으면 그대로, 아니면 이름으로 찾는다.
        /// 임시 슬롯이거나 못 찾으면 -1 — 다른 사이즈를 원래 선택으로 착각해 고르지 않는다.
        /// </summary>
        private static int FindOriginal(Api api, object group, int index, string text)
        {
            int total = (int)api.GetBuiltinCount.Invoke(group, null) + (int)api.GetCustomCount.Invoke(group, null);
            if (string.IsNullOrEmpty(text))
                return index >= 0 && index < total && !IsSlot(api, group, index) ? index : -1;
            if (index >= 0 && index < total && SizeText(api, group, index) == text && !IsSlot(api, group, index))
                return index;
            for (int i = 0; i < total; i++)
            {
                if (!IsSlot(api, group, i) && SizeText(api, group, i) == text)
                    return i;
            }
            return -1;
        }

        private static string SizeText(Api api, object group, int index)
        {
            int total = (int)api.GetBuiltinCount.Invoke(group, null) + (int)api.GetCustomCount.Invoke(group, null);
            if (index < 0 || index >= total)
                return null;
            object size = api.GetGameViewSize.Invoke(group, new object[] { index });
            return size.ToString() + "|" + (string)api.BaseText.GetValue(size);
        }

        /// <summary>지금 사이즈 그룹에 남아 있는 임시 슬롯 수.</summary>
        internal static int SlotCount()
        {
            Api api = RequireApi();
            object group = api.CurrentGroup.GetValue(api.SizesInstance.GetValue(null));
            int builtin = (int)api.GetBuiltinCount.Invoke(group, null);
            int custom = (int)api.GetCustomCount.Invoke(group, null);
            int count = 0;
            for (int i = 0; i < custom; i++)
            {
                if (IsSlot(api, group, builtin + i))
                    count++;
            }
            return count;
        }

        /// <summary>
        /// 임시 슬롯을 모두 지우고, 지운 만큼 당겨진 <paramref name="selectedIndex"/>를 돌려준다.
        /// 선택이 지운 슬롯이었으면 0(첫 기본 사이즈). <paramref name="removed"/>는 지운 슬롯 수.
        /// </summary>
        private static int RemoveSlots(Api api, object group, int selectedIndex, out int removed)
        {
            int builtin = (int)api.GetBuiltinCount.Invoke(group, null);
            int custom = (int)api.GetCustomCount.Invoke(group, null);
            int result = selectedIndex;
            removed = 0;
            for (int i = custom - 1; i >= 0; i--)
            {
                int total = builtin + i;
                if (!IsSlot(api, group, total))
                    continue;
                api.RemoveCustomSize.Invoke(group, new object[] { total });
                removed++;
                if (total == selectedIndex)
                    result = 0;
                else if (total < selectedIndex && result > 0)
                    result--;
            }
            return result;
        }

        /// <summary>
        /// 사이즈 드롭다운에서 고른 것과 같은 경로로 선택한다. <c>selectedSizeIndex</c> setter는 값만 바꾸고
        /// 렌더 크기는 다음 OnGUI까지 이전 값으로 남는다 (6.3 실측).
        /// </summary>
        private static void Select(Api api, EditorWindow view, int index)
        {
            api.SizeSelectionCallback.Invoke(view, new object[] { index, null });
        }

        private static bool IsSlot(Api api, object group, int totalIndex)
        {
            object size = api.GetGameViewSize.Invoke(group, new object[] { totalIndex });
            return (string)api.BaseText.GetValue(size) == SlotName;
        }

        /// <summary>메인 Game 뷰가 같은 자리의 다른 탭에 가려졌으면 앞으로 꺼낸다. 가려진 동안에는 그려지지 않아 찍을 수 없다 (6.3 실측).</summary>
        internal static void Show() => MainGameView(RequireApi()).ShowTab();

        /// <summary>메인 Play 뷰가 Game 뷰면 그 창, 아니면(Device Simulator 등) null. 메인 뷰가 없으면 Game 뷰를 연다.</summary>
        private static EditorWindow TryMainGameView(Api api)
        {
            var view = api.GetMainPlayModeView.Invoke(null, null) as EditorWindow;
            if (view == null)
                view = EditorWindow.GetWindow(api.GameView);
            return api.GameView.IsInstanceOfType(view) ? view : null;
        }

        private static EditorWindow MainGameView(Api api)
        {
            var view = api.GetMainPlayModeView.Invoke(null, null) as EditorWindow;
            if (view == null)
                view = EditorWindow.GetWindow(api.GameView);
            if (!api.GameView.IsInstanceOfType(view))
                throw new InvalidOperationException($"메인 Play 뷰가 Game 뷰가 아니다 ({view.GetType().Name}). Device Simulator라면 Game 뷰 탭으로 바꾼 뒤 다시 실행한다.");
            return view;
        }

        private static Api RequireApi()
        {
            if (s_Api != null)
                return s_Api;
            var missing = new List<string>();
            Api api = Resolve(missing);
            if (missing.Count > 0)
                throw new NotSupportedException($"이 Unity 버전({Application.unityVersion})에서 Game 뷰 internal API를 찾지 못했다: {string.Join(", ", missing)}");
            s_Api = api;
            return api;
        }

        private static Api Resolve(List<string> missing)
        {
            Assembly editor = typeof(EditorWindow).Assembly;
            Type gameView = Need(editor.GetType("UnityEditor.GameView"), "UnityEditor.GameView", missing);
            Type playModeView = Need(editor.GetType("UnityEditor.PlayModeView"), "UnityEditor.PlayModeView", missing);
            Type sizes = Need(editor.GetType("UnityEditor.GameViewSizes"), "UnityEditor.GameViewSizes", missing);
            Type group = Need(editor.GetType("UnityEditor.GameViewSizeGroup"), "UnityEditor.GameViewSizeGroup", missing);
            Type size = Need(editor.GetType("UnityEditor.GameViewSize"), "UnityEditor.GameViewSize", missing);

            return new Api
            {
                GameView = gameView,
                GetMainPlayModeView = Need(playModeView?.GetMethod("GetMainPlayModeView", k_All, null, Type.EmptyTypes, null), "PlayModeView.GetMainPlayModeView()", missing),
                SetCustomResolution = Need(gameView?.GetMethod("SetCustomResolution", k_All, null, new[] { typeof(Vector2), typeof(string) }, null), "GameView.SetCustomResolution(Vector2, string)", missing),
                SelectedSizeIndex = Need(gameView?.GetProperty("selectedSizeIndex", k_All), "GameView.selectedSizeIndex", missing),
                SizeSelectionCallback = Need(gameView?.GetMethod("SizeSelectionCallback", k_All, null, new[] { typeof(int), typeof(object) }, null), "GameView.SizeSelectionCallback(int, object)", missing),
                SizesInstance = Need(sizes?.BaseType?.GetProperty("instance", k_All), "ScriptableSingleton<GameViewSizes>.instance", missing),
                CurrentGroup = Need(sizes?.GetProperty("currentGroup", k_All), "GameViewSizes.currentGroup", missing),
                CurrentGroupType = Need(sizes?.GetProperty("currentGroupType", k_All), "GameViewSizes.currentGroupType", missing),
                GetGroup = Need(sizes?.GetMethod("GetGroup", k_All), "GameViewSizes.GetGroup(GameViewSizeGroupType)", missing),
                Save = Need(sizes?.BaseType?.GetMethod("Save", k_All, null, new[] { typeof(bool) }, null), "ScriptableSingleton<GameViewSizes>.Save(bool)", missing),
                GetBuiltinCount = Need(group?.GetMethod("GetBuiltinCount", k_All, null, Type.EmptyTypes, null), "GameViewSizeGroup.GetBuiltinCount()", missing),
                GetCustomCount = Need(group?.GetMethod("GetCustomCount", k_All, null, Type.EmptyTypes, null), "GameViewSizeGroup.GetCustomCount()", missing),
                GetGameViewSize = Need(group?.GetMethod("GetGameViewSize", k_All, null, new[] { typeof(int) }, null), "GameViewSizeGroup.GetGameViewSize(int)", missing),
                RemoveCustomSize = Need(group?.GetMethod("RemoveCustomSize", k_All, null, new[] { typeof(int) }, null), "GameViewSizeGroup.RemoveCustomSize(int)", missing),
                BaseText = Need(size?.GetProperty("baseText", k_All), "GameViewSize.baseText", missing),
            };
        }

        private static T Need<T>(T member, string name, List<string> missing) where T : class
        {
            if (member == null)
                missing.Add(name);
            return member;
        }
    }
}
