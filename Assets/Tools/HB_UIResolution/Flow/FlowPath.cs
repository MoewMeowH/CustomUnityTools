using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HB.UIResolution.Flow
{
    /// <summary>
    /// 플로우 파일에 적는 요소 경로. 계층 경로의 뒷부분이 맞으면 같은 요소로 본다 (<c>ShopPopup/BuyButton</c>).
    /// <c>(Clone)</c>은 떼고 비교하고, <c>이름[n]</c>은 같은 부모 아래 같은 이름 중 n번째(0부터) — 힌트의 요소 키와 같은 규칙.
    /// <c>이름{글자}</c>는 안에 그 글자(TMP · Text)가 있는 것. 목록이 칸을 돌려써 순번이 바뀌어도 같은 칸을 고른다.
    /// </summary>
    internal sealed class FlowPath
    {
        private const string k_Clone = "(Clone)";

        private readonly struct Segment
        {
            public readonly string Name;
            public readonly string IndexedName;
            public readonly int Index;
            public readonly string LabeledName;
            /// <summary>줄바꿈은 파일에 적은 <c>\n</c> 두 글자 그대로.</summary>
            public readonly string Label;

            public Segment(string text)
            {
                Name = Normalize(text);
                IndexedName = LabeledName = Label = null;
                Index = -1;
                int open = text.LastIndexOf('[');
                if (open > 0 && text[text.Length - 1] == ']' && int.TryParse(text.Substring(open + 1, text.Length - open - 2), out int n) && n >= 0)
                {
                    IndexedName = Normalize(text.Substring(0, open));
                    Index = n;
                }
                open = text.IndexOf('{');
                if (open > 0 && open < text.Length - 2 && text[text.Length - 1] == '}')
                {
                    LabeledName = Normalize(text.Substring(0, open));
                    Label = text.Substring(open + 1, text.Length - open - 2);
                }
            }
        }

        private readonly Segment[] m_Segments;
        /// <summary>부모 아래 같은 이름 중 n번째인 것. 요소마다 다시 세면 500칸 목록에서 1초가 걸려, 한 프레임에는 부모마다 한 번만 센다.</summary>
        private readonly Dictionary<(Transform Parent, string Name, int Index), Transform> m_Nth = new Dictionary<(Transform, string, int), Transform>();
        private int m_NthFrame;

        internal string Text { get; }
        internal int Count => m_Segments.Length;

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
            List<string> parts = Split(text);
            var segments = new Segment[parts.Count];
            for (int i = 0; i < segments.Length; i++)
            {
                if (parts[i].Length == 0)
                    return null;
                segments[i] = new Segment(parts[i]);
            }
            return new FlowPath(text.Trim(), segments);
        }

        /// <summary><c>/</c>로 나눈다. <c>이름{글자}</c>의 글자 속 <c>/</c>에서는 나누지 않는다 — 글자는 바로 뒤가 <c>/</c>이거나 끝인 첫 <c>}</c>에서 끝난다.</summary>
        private static List<string> Split(string text)
        {
            var parts = new List<string>(4);
            text = text.Trim();
            int start = 0;
            for (int i = 0; i <= text.Length; i++)
            {
                if (i == text.Length || text[i] == '/')
                {
                    parts.Add(text.Substring(start, i - start).Trim());
                    start = i + 1;
                }
                else if (text[i] == '{')
                {
                    int close = i;
                    do
                        close = text.IndexOf('}', close + 1);
                    while (close >= 0 && close + 1 < text.Length && text[close + 1] != '/');
                    if (close >= 0)
                        i = close;
                }
            }
            return parts;
        }

        internal bool Matches(Transform transform) => Matches(transform, m_Segments.Length, false);

        /// <summary>경로의 앞 <paramref name="count"/>칸만 본다. <paramref name="anyOfLast"/>면 그 끝 칸은 순번 · 글자가 달라도 이름만 같으면 된다.</summary>
        internal bool Matches(Transform transform, int count, bool anyOfLast)
        {
            Transform t = transform;
            for (int end = count; end > 0;)
            {
                int used = t == null ? 0 : MatchName(t, end, anyOfLast && end == count);
                if (used == 0)
                    return false;
                end -= used;
                t = t.parent;
            }
            return true;
        }

        /// <summary>경로 앞부분 · 순번 · 글자는 보지 않고 마지막 이름만 같은가 (못 찾았을 때 비슷한 것을 알려 주는 용도).</summary>
        internal bool MatchesLastName(Transform transform) => MatchName(transform, m_Segments.Length, true) > 0;

        /// <summary>
        /// <paramref name="end"/> 앞의 칸들이 이 오브젝트 이름이면 쓴 칸 수, 아니면 0. 이름에 <c>/</c>가 있으면(<c>열기/닫기</c>) 칸을 여럿 쓴다.
        /// <paramref name="nameOnly"/>면 순번 · 글자는 달라도 된다.
        /// </summary>
        private int MatchName(Transform t, int end, bool nameOnly)
        {
            string name = Normalize(t.name);
            string last = name;
            int used = 1;
            if (name.IndexOf('/') >= 0)
            {
                List<string> parts = Split(name);
                used = parts.Count;
                if (used > end)
                    return 0;
                for (int i = 0; i < used - 1; i++)
                {
                    if (parts[i] != m_Segments[end - used + i].Name)
                        return 0;
                }
                last = parts[used - 1];
            }
            Segment segment = m_Segments[end - 1];
            bool matches =
                last == segment.Name ||
                (last == segment.IndexedName && (nameOnly || NthSameName(t, name, segment.Index) == t)) ||
                (last == segment.LabeledName && (nameOnly || FlowTargetFinder.HasText(t, segment.Label)));
            return matches ? used : 0;
        }

        /// <summary>형제 가운데 이 이름의 <paramref name="index"/>번째. 없으면 null.</summary>
        private Transform NthSameName(Transform t, string name, int index)
        {
            if (m_NthFrame != Time.frameCount)
            {
                m_NthFrame = Time.frameCount;
                m_Nth.Clear();
            }
            var key = (t.parent, name, index);
            if (m_Nth.TryGetValue(key, out Transform nth))
                return nth;
            foreach (Transform c in Siblings(t))
            {
                if (Normalize(c.name) == name && index-- == 0)
                {
                    nth = c;
                    break;
                }
            }
            m_Nth[key] = nth;
            return nth;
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

        /// <summary>같은 것을 여러 개 찍어 낸 것인가: 이름이 같은 형제가 있거나 프리팹을 복제했다.</summary>
        internal static bool IsRepeated(Transform t) =>
            t.name.TrimEnd().EndsWith(k_Clone, StringComparison.Ordinal) || HasSameNameSibling(t, Normalize(t.name));

        internal static bool HasSameName(Transform a, Transform b) => Normalize(a.name) == Normalize(b.name);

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
