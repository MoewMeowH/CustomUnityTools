using System;
using System.IO;

namespace HB.Perf
{
    /// <summary>
    /// 쓰기 스레드 전용 JSON 줄 작성기. 숫자 · 문자열을 직접 문자 배열에 쓴다 — 문화권(소수점 쉼표) 영향 없음, 할당 0
    /// (버퍼가 자랄 때만). 외부 JSON 패키지를 쓰지 않는다.
    /// </summary>
    internal sealed class PerfJsonWriter
    {
        public const int MaxTextChars = 256;

        private const char LineSeparator = (char)0x2028;
        private const char ParagraphSeparator = (char)0x2029;

        private char[] m_Buffer;
        private int m_Length;
        private bool m_First;
        private readonly char[] m_Digits = new char[24];

        public PerfJsonWriter(int initialCapacity = 64 * 1024)
        {
            m_Buffer = new char[initialCapacity];
        }

        public int Length => m_Length;

        public void Clear() => m_Length = 0;

        /// <summary>쌓인 글을 writer에 쓰고 비운다.</summary>
        public void WriteTo(TextWriter writer)
        {
            if (m_Length > 0) writer.Write(m_Buffer, 0, m_Length);
            m_Length = 0;
        }

        public override string ToString() => new string(m_Buffer, 0, m_Length);

        // ---- 구조 ----

        public PerfJsonWriter BeginObject()
        {
            Raw('{');
            m_First = true;
            return this;
        }

        public PerfJsonWriter EndObject()
        {
            Raw('}');
            m_First = false;
            return this;
        }

        public PerfJsonWriter EndLine()
        {
            Raw('\n');
            return this;
        }

        /// <summary>"name": 까지 쓴다. 뒤에 값 하나를 직접 쓴다 (중첩 객체 등).</summary>
        public PerfJsonWriter Key(string name)
        {
            if (!m_First) Raw(',');
            m_First = false;
            Raw('"');
            RawString(name);
            Raw('"');
            Raw(':');
            return this;
        }

        public PerfJsonWriter BeginObject(string name)
        {
            Key(name);
            return BeginObject();
        }

        public PerfJsonWriter BeginArray(string name)
        {
            Key(name);
            Raw('[');
            m_First = true;
            return this;
        }

        public PerfJsonWriter EndArray()
        {
            Raw(']');
            m_First = false;
            return this;
        }

        /// <summary>배열 안 다음 원소 앞 쉼표.</summary>
        public PerfJsonWriter NextElement()
        {
            if (!m_First) Raw(',');
            m_First = false;
            return this;
        }

        /// <summary>이미 JSON인 조각을 그대로 (헤더 본문 등).</summary>
        public PerfJsonWriter RawJson(string json)
        {
            RawString(json);
            m_First = false;
            return this;
        }

        // ---- 이름 + 값 ----

        public PerfJsonWriter Field(string name, long value)
        {
            Key(name);
            Long(value);
            return this;
        }

        public PerfJsonWriter Field(string name, double value, int decimals = 3)
        {
            Key(name);
            Fixed(value, decimals);
            return this;
        }

        public PerfJsonWriter Field(string name, bool value)
        {
            Key(name);
            RawString(value ? "true" : "false");
            return this;
        }

        /// <summary>문자열 값 (null이면 null). maxChars를 넘으면 자르고 truncated를 돌려준다.</summary>
        public bool Field(string name, string value, int maxChars = int.MaxValue)
        {
            Key(name);
            return String(value, maxChars);
        }

        // ---- 값 ----

        public void Long(long value)
        {
            if (value < 0)
            {
                Raw('-');
                ULong(value == long.MinValue ? (ulong)long.MaxValue + 1 : (ulong)(-value));
            }
            else
            {
                ULong((ulong)value);
            }
        }

        private void ULong(ulong value)
        {
            int n = 0;
            do
            {
                m_Digits[n++] = (char)('0' + (int)(value % 10));
                value /= 10;
            } while (value != 0);
            Ensure(n);
            while (n > 0) m_Buffer[m_Length++] = m_Digits[--n];
        }

        private static readonly double[] s_Pow10 = { 1, 10, 100, 1000, 10000, 100000, 1000000 };

        /// <summary>소수 decimals자리 고정소수 (끝 0은 지움). NaN · 무한대는 null.</summary>
        public void Fixed(double value, int decimals)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                RawString("null");
                return;
            }
            if (decimals < 0) decimals = 0;
            if (decimals > 6) decimals = 6;

            double abs = Math.Abs(value);
            double pow = s_Pow10[decimals];
            if (abs * pow >= 9e15)
            {
                Long((long)Math.Round(value));
                return;
            }

            long scaled = (long)Math.Round(abs * pow, MidpointRounding.AwayFromZero);
            long whole = scaled / (long)pow;
            long frac = scaled % (long)pow;
            if (value < 0 && scaled != 0) Raw('-');
            ULong((ulong)whole);
            if (frac == 0) return;

            int digits = decimals;
            while (frac % 10 == 0)
            {
                frac /= 10;
                digits--;
            }
            Raw('.');
            Ensure(digits);
            for (int i = digits - 1; i >= 0; i--)
            {
                m_Buffer[m_Length + i] = (char)('0' + (int)(frac % 10));
                frac /= 10;
            }
            m_Length += digits;
        }

        /// <summary>JSON 문자열 (따옴표 · 이스케이프 포함). 잘랐으면 true.</summary>
        public bool String(string value, int maxChars = int.MaxValue)
        {
            if (value == null)
            {
                RawString("null");
                return false;
            }

            int n = value.Length;
            bool truncated = false;
            if (n > maxChars)
            {
                n = maxChars;
                // 서로게이트 쌍 가운데서 자르지 않는다
                if (n > 0 && char.IsHighSurrogate(value[n - 1])) n--;
                truncated = true;
            }

            Raw('"');
            for (int i = 0; i < n; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': Raw('\\'); Raw('"'); break;
                    case '\\': Raw('\\'); Raw('\\'); break;
                    case '\n': Raw('\\'); Raw('n'); break;
                    case '\r': Raw('\\'); Raw('r'); break;
                    case '\t': Raw('\\'); Raw('t'); break;
                    default:
                        if (c < 0x20 || c == LineSeparator || c == ParagraphSeparator) UnicodeEscape(c);
                        else Raw(c);
                        break;
                }
            }
            Raw('"');
            return truncated;
        }

        private void UnicodeEscape(char c)
        {
            const string hex = "0123456789abcdef";
            Ensure(6);
            m_Buffer[m_Length++] = '\\';
            m_Buffer[m_Length++] = 'u';
            m_Buffer[m_Length++] = hex[(c >> 12) & 0xF];
            m_Buffer[m_Length++] = hex[(c >> 8) & 0xF];
            m_Buffer[m_Length++] = hex[(c >> 4) & 0xF];
            m_Buffer[m_Length++] = hex[c & 0xF];
        }

        // ---- 바탕 ----

        private void Raw(char c)
        {
            if (m_Length == m_Buffer.Length) Grow(1);
            m_Buffer[m_Length++] = c;
        }

        private void RawString(string s)
        {
            Ensure(s.Length);
            s.CopyTo(0, m_Buffer, m_Length, s.Length);
            m_Length += s.Length;
        }

        private void Ensure(int extra)
        {
            if (m_Length + extra > m_Buffer.Length) Grow(extra);
        }

        private void Grow(int extra)
        {
            int size = Math.Max(m_Buffer.Length * 2, m_Length + extra);
            Array.Resize(ref m_Buffer, size);
        }
    }
}
