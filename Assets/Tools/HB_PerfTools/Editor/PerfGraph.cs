using System;
using UnityEditor;
using UnityEngine;

namespace HB.Perf.Editor
{
    /// <summary>
    /// 뷰어 그래프 그리기 (IMGUI Repaint 안에서). 보이는 시간 범위 [start, end](RawMs)만 그리고, 점이 많으면 픽셀 열마다
    /// 최대(또는 평균) 하나로 줄인다 — 긴 세션에서도 그리는 양이 창 폭에 묶인다.
    /// </summary>
    internal sealed class PerfGraph
    {
        public static Color GridColor => new Color(1f, 1f, 1f, 0.08f);
        public static Color LabelColor => new Color(1f, 1f, 1f, 0.55f);

        private float[] m_Max = new float[0];
        private double[] m_Sum = new double[0];
        private int[] m_Count = new int[0];
        private double[] m_LastX = new double[0];
        private Vector3[] m_Points = new Vector3[0];
        private GUIStyle m_Small;

        private GUIStyle Small => m_Small ?? (m_Small = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = LabelColor } });

        public static float X(Rect r, double start, double end, double t) =>
            r.x + (float)((t - start) / Math.Max(1e-6, end - start) * r.width);

        public static float Y(Rect r, double yMax, double v) =>
            r.yMax - Mathf.Clamp01((float)(v / Math.Max(1e-6, yMax))) * r.height;

        /// <summary>sorted 키 배열에서 value 이상인 첫 칸.</summary>
        public static int LowerBound(int count, Func<int, double> key, double value)
        {
            int lo = 0, hi = count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (key(mid) < value) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        public void Frame(Rect r, string title, double yMax, string unit)
        {
            EditorGUI.DrawRect(r, new Color(0f, 0f, 0f, 0.18f));
            GUI.Label(new Rect(r.x + 4, r.y + 1, r.width - 8, 16), title, Small);
            GUI.Label(new Rect(r.xMax - 90, r.y + 1, 86, 16), yMax.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " " + unit,
                new GUIStyle(Small) { alignment = TextAnchor.UpperRight });
        }

        public void HLine(Rect r, double yMax, double v, string label)
        {
            if (v > yMax) return;
            float y = Y(r, yMax, v);
            EditorGUI.DrawRect(new Rect(r.x, y, r.width, 1), GridColor);
            if (label != null) GUI.Label(new Rect(r.x + 2, y - 14, 80, 14), label, Small);
        }

        public static void Band(Rect r, double start, double end, double a, double b, Color c)
        {
            float x0 = Mathf.Max(r.x, X(r, start, end, a));
            float x1 = Mathf.Min(r.xMax, X(r, start, end, b));
            if (x1 < r.x || x0 > r.xMax) return;
            EditorGUI.DrawRect(new Rect(x0, r.y, Mathf.Max(1f, x1 - x0), r.height), c);
        }

        public static void Tick(Rect r, double start, double end, double t, Color c, float width = 1f)
        {
            float x = X(r, start, end, t);
            if (x < r.x || x > r.xMax) return;
            EditorGUI.DrawRect(new Rect(x, r.y, width, r.height), c);
        }

        /// <summary>
        /// count개 점(시각 xOf 순으로 정렬됨) 중 보이는 것을 픽셀 열로 모아 선으로. useMax면 열의 최대, 아니면 평균.
        /// 앞뒤 점의 시각 차가 maxGapMs보다 크면 선을 끊는다 (일시정지 · 빠진 구간).
        /// </summary>
        public void Series(Rect r, double start, double end, int count, Func<int, double> xOf, Func<int, double> yOf, Func<int, bool> valid,
            double yMax, Color color, bool useMax, double maxGapMs)
        {
            if (Event.current.type != EventType.Repaint || count == 0) return;
            int w = Mathf.Max(1, (int)r.width);
            Ensure(w);
            Array.Clear(m_Count, 0, w);
            double span = Math.Max(1e-6, end - start);
            double margin = Math.Max(maxGapMs, 0);
            int i = LowerBound(count, xOf, start - margin);
            for (; i < count; i++)
            {
                double x = xOf(i);
                if (x > end + margin) break;
                if (valid != null && !valid(i)) continue;
                int col = Mathf.Clamp((int)((x - start) / span * w), 0, w - 1);
                float v = (float)yOf(i);
                if (m_Count[col] == 0)
                {
                    m_Max[col] = v;
                    m_Sum[col] = 0;
                }
                else if (v > m_Max[col]) m_Max[col] = v;
                m_Sum[col] += v;
                m_Count[col]++;
                m_LastX[col] = x;
            }

            Handles.color = color;
            int n = 0;
            double prevX = double.NaN;
            for (int col = 0; col < w; col++)
            {
                if (m_Count[col] == 0) continue;
                double x = m_LastX[col];
                if (n > 0 && maxGapMs > 0 && x - prevX > maxGapMs)
                {
                    Flush(n);
                    n = 0;
                }
                double v = useMax ? m_Max[col] : m_Sum[col] / m_Count[col];
                m_Points[n++] = new Vector3(r.x + col + 0.5f, Y(r, yMax, v), 0);
                prevX = x;
            }
            Flush(n);
        }

        private void Flush(int n)
        {
            if (n == 1) Handles.DrawAAPolyLine(2f, 2, m_Points[0], m_Points[0] + new Vector3(1, 0, 0));
            else if (n > 1) Handles.DrawAAPolyLine(2f, n, m_Points);
        }

        /// <summary>보이는 범위 점들의 최대 (y축 크기 정하기).</summary>
        public static double MaxIn(double start, double end, int count, Func<int, double> xOf, Func<int, double> yOf, Func<int, bool> valid)
        {
            double max = 0;
            for (int i = LowerBound(count, xOf, start); i < count && xOf(i) <= end; i++)
            {
                if (valid != null && !valid(i)) continue;
                max = Math.Max(max, yOf(i));
            }
            return max;
        }

        private void Ensure(int w)
        {
            if (m_Max.Length >= w) return;
            m_Max = new float[w];
            m_Sum = new double[w];
            m_Count = new int[w];
            m_LastX = new double[w];
            m_Points = new Vector3[w];
        }
    }
}
