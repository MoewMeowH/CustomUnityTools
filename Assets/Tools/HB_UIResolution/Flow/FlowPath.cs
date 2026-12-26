using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HB.UIResolution.Flow
{
    /// <summary>
    /// 플로우 파일에 적는 요소 경로. 계층 경로의 뒷부분이 맞으면 같은 요소로 본다 (<c>ShopPopup/BuyButton</c>).
    /// <c>(Clone)</c>은 떼고 비교하고, <c>이름[n]</c>은 같은 부모 아래 같은 이름 중 n번째(0부터) — 힌트의 요소 키와 같은 규칙.
    /// </summary>
    internal sealed class FlowPath
    {
        private const string k_Clone = "(Clone)";

        private readonly struct Segment
        {
            public readonly string Name;
            public readonly string IndexedName;
            public readonly int Index;

            public Segment(string text)
            {
                Name = Normalize(text);
                IndexedName = null;
                Index = -1;
                int open = text.LastIndexOf('[');
                if (open > 0 && text[text.Length - 1] == ']' && int.TryParse(text.Substring(open + 1, text.Length - open - 2), out int n) && n >= 0)
                {
                    IndexedName = Normalize(text.Substring(0, open));
                    Index = n;
                }
            }
        }

        private readonly Segment[] m_Segments;

        internal string Text { get; }

        /// <summary>DontDestroyOnLoad 씬. <see cref="SceneManager"/> 목록에 없어서 그 안에 사는 실행기가 알려 준다.</summary>
        internal static Scene PersistentScene { get; set; }

        private FlowPath(string text, Segment[] segments)
        {
            Text = text;
            m_Segments = segments;
        }

        /// <summary>빈 이름이 끼어 있으면 null.</summary>
        internal static FlowPath Parse(string text)
        {
            string[] parts = text.Trim().Split('/');
            var segments = new Segment[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0)
                    return null;
                segments[i] = new Segment(part);
            }
            return new FlowPath(text.Trim(), segments);
        }

        internal bool Matches(Transform transform)
        {
            Transform t = transform;
            for (int end = m_Segments.Length; end > 0;)
            {
                int used = t == null ? 0 : MatchName(t, end);
                if (used == 0)
                    return false;
                end -= used;
                t = t.parent;
            }
            return true;
        }

        /// <summary>경로 앞부분은 보지 않고 마지막 이름만 같은가 (못 찾았을 때 비슷한 것을 알려 주는 용도).</summary>
        internal bool MatchesLastName(Transform transform) => MatchName(transform, m_Segments.Length) > 0;

        /// <summary><paramref name="end"/> 앞의 칸들이 이 오브젝트 이름이면 쓴 칸 수, 아니면 0. 이름에 <c>/</c>가 있으면(<c>열기/닫기</c>) 칸을 여럿 쓴다.</summary>
        private int MatchName(Transform t, int end)
        {
            string name = Normalize(t.name);
            string last = name;
            int used = 1;
            if (name.IndexOf('/') >= 0)
            {
                string[] parts = name.Split('/');
                used = parts.Length;
                if (used > end)
                    return 0;
                for (int i = 0; i < used - 1; i++)
                {
                    if (parts[i].Trim() != m_Segments[end - used + i].Name)
                        return 0;
                }
                last = parts[used - 1].Trim();
            }
            Segment segment = m_Segments[end - 1];
            if (last == segment.Name)
                return used;
            return segment.Index >= 0 && last == segment.IndexedName && IndexAmongSameName(t, name) == segment.Index ? used : 0;
        }

        private static int IndexAmongSameName(Transform t, string name)
        {
            int index = 0;
            foreach (Transform c in Siblings(t))
            {
                if (c == t)
                    break;
                if (Normalize(c.name) == name)
                    index++;
            }
            return index;
        }

        /// <summary>자신을 포함한 형제. 맨 위 오브젝트는 열린 씬 순서대로 모든 씬의 맨 위 오브젝트를 형제로 보고, DontDestroyOnLoad가 맨 뒤다.</summary>
        private static List<Transform> Siblings(Transform t)
        {
            var siblings = new List<Transform>();
            if (t.parent != null)
            {
                foreach (Transform c in t.parent)
                    siblings.Add(c);
                return siblings;
            }
            for (int i = 0; i < SceneManager.sceneCount; i++)
                AddRoots(SceneManager.GetSceneAt(i), siblings);
            AddRoots(PersistentScene, siblings);
            return siblings;
        }

        private static void AddRoots(Scene scene, List<Transform> into)
        {
            if (!scene.isLoaded)
                return;
            foreach (GameObject root in scene.GetRootGameObjects())
                into.Add(root.transform);
        }

        private static string Normalize(string name)
        {
            name = name.Trim();
            while (name.EndsWith(k_Clone, StringComparison.Ordinal))
                name = name.Substring(0, name.Length - k_Clone.Length).TrimEnd();
            return name;
        }

        /// <summary>실패 설명에 적는 전체 경로. 같은 이름 형제가 있으면 순번을 붙이고 빈칸이 있으면 큰따옴표로 감싸, 그대로 플로우에 옮겨 쓸 수 있다.</summary>
        internal static string Describe(Transform t)
        {
            string path = string.Join("/", Names(t, true));
            foreach (char c in path)
            {
                if (char.IsWhiteSpace(c))
                    return "\"" + path + "\"";
            }
            return path;
        }

        /// <summary>맨 위부터 이 오브젝트까지의 이름. <paramref name="indexed"/>면 같은 이름 형제가 있는 것에 순번을 붙인다.</summary>
        internal static List<string> Names(Transform t, bool indexed)
        {
            var names = new List<string>(8);
            for (; t != null; t = t.parent)
            {
                string name = Normalize(t.name);
                if (indexed && HasSameNameSibling(t, name))
                    name += "[" + IndexAmongSameName(t, name) + "]";
                names.Add(name);
            }
            names.Reverse();
            return names;
        }

        private static bool HasSameNameSibling(Transform t, string name)
        {
            foreach (Transform c in Siblings(t))
            {
                if (c != t && Normalize(c.name) == name)
                    return true;
            }
            return false;
        }
    }
}
