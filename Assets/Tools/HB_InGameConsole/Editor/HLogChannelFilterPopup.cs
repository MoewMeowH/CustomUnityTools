#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace InGameConsoleSystem.Editor
{
    /// <summary>
    /// HLog Console의 채널 필터 드롭다운. 체크 = 보임, 해제 = 숨김 (숨긴 채널만 기억하므로 새 채널은 기본으로 보인다)
    /// </summary>
    internal sealed class HLogChannelFilterPopup : PopupWindowContent
    {
        private const float Width = 260f;
        private const float RowHeight = 20f;
        private const int MaxVisibleRows = 14;

        private readonly List<string> tags;
        private readonly HashSet<string> hiddenTags;
        private readonly Dictionary<string, int> counts;
        private readonly Action onChanged;

        private string search = string.Empty;
        private Vector2 scroll;
        private bool isSearchFocused;

        public HLogChannelFilterPopup(List<string> tags, HashSet<string> hiddenTags, Dictionary<string, int> counts, Action onChanged)
        {
            this.tags = tags;
            this.hiddenTags = hiddenTags;
            this.counts = counts;
            this.onChanged = onChanged;
        }

        public override Vector2 GetWindowSize()
        {
            int rows = Mathf.Clamp(tags.Count, 1, MaxVisibleRows);
            // 검색칸 + All/None 줄 + 목록 + 여백
            return new Vector2(Width, 24f + 24f + rows * RowHeight + 10f);
        }

        public override void OnGUI(Rect rect)
        {
            GUI.SetNextControlName("HLogChannelSearch");
            search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField);
            if (!isSearchFocused)
            {
                isSearchFocused = true;
                EditorGUI.FocusTextInControl("HLogChannelSearch");
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("All", EditorStyles.miniButtonLeft))
            {
                // 목록에 없는(지워진) 채널의 숨김 기록도 같이 지운다
                hiddenTags.Clear();
                onChanged();
            }
            if (GUILayout.Button("None", EditorStyles.miniButtonRight))
            {
                hiddenTags.UnionWith(tags);
                onChanged();
            }
            EditorGUILayout.EndHorizontal();

            scroll = EditorGUILayout.BeginScrollView(scroll);
            bool hasSearch = !string.IsNullOrEmpty(search);
            for (int i = 0; i < tags.Count; i++)
            {
                string tag = tags[i];
                if (hasSearch && tag.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;

                EditorGUILayout.BeginHorizontal(GUILayout.Height(RowHeight));
                bool isVisible = !hiddenTags.Contains(tag);
                counts.TryGetValue(tag, out int count);
                bool newVisible = EditorGUILayout.ToggleLeft($"{tag}  ({count})", isVisible);
                if (newVisible != isVisible)
                {
                    if (newVisible) hiddenTags.Remove(tag);
                    else hiddenTags.Add(tag);
                    onChanged();
                }
                if (GUILayout.Button(new GUIContent("Only", $"'{tag}'만 보이게 합니다"), EditorStyles.miniButton, GUILayout.Width(40)))
                {
                    hiddenTags.Clear();
                    hiddenTags.UnionWith(tags);
                    hiddenTags.Remove(tag);
                    onChanged();
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
        }
    }
}
#endif
