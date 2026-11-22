using System.Collections.Generic;
using System.Globalization;
using System.Text;
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.Perf.Editor
{
    /// <summary>누락 표 한 칸 {종류: 수}.</summary>
    internal readonly struct PerfCount
    {
        public readonly string Kind;
        public readonly long Count;

        public PerfCount(string kind, long count)
        {
            Kind = kind;
            Count = count;
        }
    }

    /// <summary>
    /// JsonUtility가 못 읽는 키 가변 객체(dropped · gaps · dropTotals — {종류: 수})만 읽는 작은 스캐너.
    /// 맨 바깥 객체의 key를 찾아 그 값 객체의 숫자 칸을 돌려준다. 없거나 모양이 다르면 빈 배열.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class PerfJsonScan
    {
        public static readonly PerfCount[] NoCounts = new PerfCount[0];

        public static PerfCount[] ReadCounts(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return NoCounts;
            int depth = 0;
            int i = 0;
            while (i < json.Length)
            {
                char c = json[i];
                if (c == '"')
                {
                    string s = ReadString(json, ref i);
                    if (s == null) return NoCounts;
                    if (depth == 1 && s == key)
                    {
                        int j = SkipSpace(json, i);
                        if (j < json.Length && json[j] == ':') return ReadCountObject(json, SkipSpace(json, j + 1));
                    }
                    continue;
                }
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
                i++;
            }
            return NoCounts;
        }

        private static PerfCount[] ReadCountObject(string json, int i)
        {
            if (i >= json.Length || json[i] != '{') return NoCounts;
            i = SkipSpace(json, i + 1);
            if (i < json.Length && json[i] == '}') return NoCounts;
            var list = new List<PerfCount>();
            while (i < json.Length)
            {
                if (json[i] != '"') return NoCounts;
                string name = ReadString(json, ref i);
                if (name == null) return NoCounts;
                i = SkipSpace(json, i);
                if (i >= json.Length || json[i] != ':') return NoCounts;
                i = SkipSpace(json, i + 1);
                int numStart = i;
                while (i < json.Length && (char.IsDigit(json[i]) || json[i] == '-' || json[i] == '.' || json[i] == 'e' || json[i] == 'E' || json[i] == '+')) i++;
                if (!double.TryParse(json.Substring(numStart, i - numStart), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return NoCounts;
                list.Add(new PerfCount(name, (long)v));
                i = SkipSpace(json, i);
                if (i < json.Length && json[i] == ',')
                {
                    i = SkipSpace(json, i + 1);
                    continue;
                }
                if (i < json.Length && json[i] == '}') return list.ToArray();
                return NoCounts;
            }
            return NoCounts;
        }

        /// <summary>json[i]가 여는 따옴표. 닫는 따옴표 다음으로 i를 옮기고 내용(간단한 이스케이프 풀기)을 돌려준다. 끝이 없으면 null.</summary>
        private static string ReadString(string json, ref int i)
        {
            var sb = new StringBuilder();
            i++;
            while (i < json.Length)
            {
                char c = json[i];
                if (c == '"')
                {
                    i++;
                    return sb.ToString();
                }
                if (c == '\\' && i + 1 < json.Length)
                {
                    char e = json[i + 1];
                    if (e == 'u' && i + 5 < json.Length &&
                        int.TryParse(json.Substring(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                    {
                        sb.Append((char)code);
                        i += 6;
                        continue;
                    }
                    sb.Append(e == 'n' ? '\n' : e == 'r' ? '\r' : e == 't' ? '\t' : e);
                    i += 2;
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return null;
        }

        private static int SkipSpace(string json, int i)
        {
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            return i;
        }
    }

    /// <summary>
    /// 단독 HTML에 넣을 JSON을 만든다. 문자열 안의 &lt; &gt; &amp; U+2028 U+2029는 JSON 유니코드 이스케이프로 바꾼다
    /// (HTML 엔티티가 아님 — &lt;script&gt; 안에서는 엔티티가 풀리지 않는다). 그래서 데이터 안의 "&lt;/script&gt;"가 태그를 닫지 못한다.
    /// </summary>
    internal sealed class PerfJsonBuilder
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly StringBuilder m_Sb = new StringBuilder(1 << 16);
        private bool m_First = true;

        public int Length => m_Sb.Length;
        public override string ToString() => m_Sb.ToString();

        public PerfJsonBuilder BeginObject() { Sep(); m_Sb.Append('{'); m_First = true; return this; }
        public PerfJsonBuilder EndObject() { m_Sb.Append('}'); m_First = false; return this; }
        public PerfJsonBuilder BeginArray() { Sep(); m_Sb.Append('['); m_First = true; return this; }
        public PerfJsonBuilder EndArray() { m_Sb.Append(']'); m_First = false; return this; }

        public PerfJsonBuilder Key(string name)
        {
            Sep();
            AppendString(m_Sb, name);
            m_Sb.Append(':');
            m_First = true; // 다음 값 앞에 쉼표를 넣지 않게
            return this;
        }

        public PerfJsonBuilder Value(string s)
        {
            Sep();
            if (s == null) m_Sb.Append("null");
            else AppendString(m_Sb, s);
            return this;
        }

        public PerfJsonBuilder Value(double v)
        {
            Sep();
            if (double.IsNaN(v) || double.IsInfinity(v)) m_Sb.Append("null");
            else m_Sb.Append(v.ToString("0.###", Inv));
            return this;
        }

        public PerfJsonBuilder Value(long v) { Sep(); m_Sb.Append(v.ToString(Inv)); return this; }
        public PerfJsonBuilder Value(bool v) { Sep(); m_Sb.Append(v ? "true" : "false"); return this; }

        /// <summary>이미 JSON인 글(세션 header.json 등)을 그대로 넣되 HTML에 위험한 글자는 이스케이프한다.</summary>
        public PerfJsonBuilder RawJson(string json)
        {
            Sep();
            m_Sb.Append(string.IsNullOrEmpty(json) ? "null" : HtmlSafe(json.Trim()));
            return this;
        }

        public PerfJsonBuilder Field(string name, string v) => Key(name).Value(v);
        public PerfJsonBuilder Field(string name, double v) => Key(name).Value(v);
        public PerfJsonBuilder Field(string name, long v) => Key(name).Value(v);
        public PerfJsonBuilder Field(string name, bool v) => Key(name).Value(v);

        private void Sep()
        {
            if (!m_First) m_Sb.Append(',');
            m_First = false;
        }

        private static void AppendString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append('\\').Append('"'); break;
                    case '\\': sb.Append('\\').Append('\\'); break;
                    case '\n': sb.Append('\\').Append('n'); break;
                    case '\r': sb.Append('\\').Append('r'); break;
                    case '\t': sb.Append('\\').Append('t'); break;
                    default:
                        if (c < 0x20 || IsHtmlUnsafe(c)) AppendUnicodeEscape(sb, c);
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>JSON 글 전체에서 HTML에 위험한 글자를 유니코드 이스케이프로. JSON 구조 글자에는 이 글자들이 없으므로 문자열 안만 바뀐다.</summary>
        public static string HtmlSafe(string json)
        {
            var sb = new StringBuilder(json.Length + 64);
            foreach (char c in json)
            {
                if (IsHtmlUnsafe(c)) AppendUnicodeEscape(sb, c);
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool IsHtmlUnsafe(char c) => c == '<' || c == '>' || c == '&' || c == (char)0x2028 || c == (char)0x2029;

        private static void AppendUnicodeEscape(StringBuilder sb, char c) =>
            sb.Append('\\').Append('u').Append(((int)c).ToString("x4", Inv));
    }
}
