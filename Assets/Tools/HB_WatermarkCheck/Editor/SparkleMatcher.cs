using System;
using System.Collections.Generic;
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.WatermarkCheck.Editor
{
    /// <summary>
    /// 밝기 그림에서 ✦(옆이 파인 네 꼭짓점 별)를 찾는다. 코드로 그린 견본과의 정규화 상관(-1~1) 최댓값이 점수다.
    /// 크기마다 그림을 줄여 작은 견본으로 전체를 훑고, 점수가 높은 자리만 큰 견본으로 다시 잰다.
    /// Unity API를 쓰지 않아 어느 스레드에서나 부를 수 있다.
    /// </summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class SparkleMatcher
    {
        /// <summary>찾는 표시의 가장 작은 크기(픽셀). 더 작게 보면 작은 타일의 반짝이 점이 걸린다.</summary>
        public const float MinSize = 40f;

        private const float SizeStep = 1.15f;
        private const int CoarseMark = 10;
        private const int FineMark = 20;
        private const int FinePatch = 32;
        private const float CoarseFloor = 0.5f;
        private const int PeaksPerSize = 8;
        private const int PeakRadius = 3;
        private const int MaxCandidates = 24;
        // 이보다 밝기 변화가 작은 자리는 평평한 것으로 보고 건너뛴다 (0~255 기준 표준편차)
        private const float MinDeviation = 3f;

        private static readonly float[] s_FineScales = { 0.9f, 0.95f, 1f, 1.05f, 1.1f };
        private static readonly Template s_Coarse = new Template(CoarseMark);
        private static readonly Template s_Fine = new Template(FineMark);

        /// <summary>찾은 자리. X · Y는 표시 가운데(왼쪽 위가 0, 0), Size는 표시 한 변. 후보가 없으면 모두 0.</summary>
        public readonly struct Match
        {
            public readonly float Score;
            public readonly float X;
            public readonly float Y;
            public readonly float Size;

            public Match(float score, float x, float y, float size)
            {
                Score = score;
                X = x;
                Y = y;
                Size = size;
            }
        }

        public static Match Find(LuminanceImage image)
        {
            List<Match> candidates = FindCandidates(image);
            candidates.Sort((a, b) => b.Score.CompareTo(a.Score));

            Match best = default;
            for (int i = 0; i < candidates.Count && i < MaxCandidates; i++)
            {
                foreach (float scale in s_FineScales)
                {
                    Match match = Measure(image, candidates[i], candidates[i].Size * scale);
                    if (match.Score > best.Score) best = match;
                }
            }
            return best;
        }

        private static List<Match> FindCandidates(LuminanceImage image)
        {
            var candidates = new List<Match>();
            float half = s_Coarse.Length * 0.5f;
            float maxSize = Math.Min(image.Width, image.Height) * 0.5f;
            for (float size = MinSize; size <= maxSize; size *= SizeStep)
            {
                int width = (int)Math.Round(image.Width * CoarseMark / size);
                int height = (int)Math.Round(image.Height * CoarseMark / size);
                float[] small = Resample(image, 0f, 0f, image.Width, image.Height, width, height);
                float[] map = Correlate(small, width, height, s_Coarse, out int mapWidth);
                int mapHeight = map.Length / mapWidth;

                for (int n = 0; n < PeaksPerSize; n++)
                {
                    int peak = IndexOfMax(map);
                    if (map[peak] < CoarseFloor) break;

                    int px = peak % mapWidth, py = peak / mapWidth;
                    candidates.Add(new Match(map[peak], (px + half) / width * image.Width, (py + half) / height * image.Height, size));

                    // 같은 자리가 다시 뽑히지 않게 둘레를 지운다
                    for (int y = Math.Max(0, py - PeakRadius); y <= Math.Min(mapHeight - 1, py + PeakRadius); y++)
                        for (int x = Math.Max(0, px - PeakRadius); x <= Math.Min(mapWidth - 1, px + PeakRadius); x++)
                            map[y * mapWidth + x] = 0f;
                }
            }
            return candidates;
        }

        /// <summary>후보 둘레를 표시가 FineMark 픽셀이 되게 떠서 다시 잰다</summary>
        private static Match Measure(LuminanceImage image, Match candidate, float size)
        {
            float side = size * FinePatch / FineMark;
            float left = Math.Min(Math.Max(candidate.X - side * 0.5f, 0f), image.Width - side);
            float top = Math.Min(Math.Max(candidate.Y - side * 0.5f, 0f), image.Height - side);
            float[] patch = Resample(image, left, top, side, side, FinePatch, FinePatch);
            float[] map = Correlate(patch, FinePatch, FinePatch, s_Fine, out int mapWidth);

            int peak = IndexOfMax(map);
            float half = s_Fine.Length * 0.5f;
            return new Match(map[peak],
                left + (peak % mapWidth + half) / FinePatch * side,
                top + (peak / mapWidth + half) / FinePatch * side,
                size);
        }

        private static int IndexOfMax(float[] values)
        {
            int best = 0;
            for (int i = 1; i < values.Length; i++)
                if (values[i] > values[best]) best = i;
            return best;
        }

        /// <summary>견본을 모든 자리에 대 본 정규화 상관. 평평한 자리는 0.</summary>
        private static float[] Correlate(float[] image, int width, int height, Template template, out int mapWidth)
        {
            int n = template.Length;
            mapWidth = width - n + 1;
            int mapHeight = height - n + 1;
            var map = new float[mapWidth * mapHeight];

            // 창 안의 합 · 제곱합을 네 번 읽기로 구하는 누적 표
            int stride = width + 1;
            var sums = new double[stride * (height + 1)];
            var squares = new double[stride * (height + 1)];
            for (int y = 0; y < height; y++)
            {
                double rowSum = 0, rowSquare = 0;
                for (int x = 0; x < width; x++)
                {
                    double value = image[y * width + x];
                    rowSum += value;
                    rowSquare += value * value;
                    int at = (y + 1) * stride + x + 1;
                    sums[at] = sums[at - stride] + rowSum;
                    squares[at] = squares[at - stride] + rowSquare;
                }
            }

            float[] weights = template.Weights;
            double minNorm = MinDeviation * n;
            for (int y = 0; y < mapHeight; y++)
            {
                for (int x = 0; x < mapWidth; x++)
                {
                    int a = y * stride + x, b = a + n, c = a + n * stride, d = c + n;
                    double sum = sums[d] - sums[b] - sums[c] + sums[a];
                    double square = squares[d] - squares[b] - squares[c] + squares[a];
                    double norm = Math.Sqrt(Math.Max(0, square - sum * sum / (n * n)));
                    if (norm <= minNorm) continue;

                    float dot = 0f;
                    for (int j = 0, t = 0; j < n; j++)
                    {
                        int row = (y + j) * width + x;
                        for (int i = 0; i < n; i++, t++)
                            dot += image[row + i] * weights[t];
                    }
                    map[y * mapWidth + x] = (float)(dot / norm);
                }
            }
            return map;
        }

        /// <summary>그림의 한 영역을 면적 평균으로 줄인다</summary>
        private static float[] Resample(LuminanceImage image, float left, float top, float width, float height, int dstWidth, int dstHeight)
        {
            var columns = new Coverage(left, width, dstWidth, image.Width);
            var rows = new Coverage(top, height, dstHeight, image.Height);
            var result = new float[dstWidth * dstHeight];
            byte[] pixels = image.Pixels;

            for (int dy = 0; dy < dstHeight; dy++)
            {
                for (int j = 0; j < rows.Span; j++)
                {
                    float rowWeight = rows.Weights[dy * rows.Span + j];
                    if (rowWeight <= 0f) continue;

                    int row = (rows.First[dy] + j) * image.Width;
                    for (int dx = 0; dx < dstWidth; dx++)
                    {
                        int source = row + columns.First[dx];
                        int weight = dx * columns.Span;
                        float sum = 0f;
                        for (int i = 0; i < columns.Span; i++)
                            sum += pixels[source + i] * columns.Weights[weight + i];
                        result[dy * dstWidth + dx] += sum * rowWeight;
                    }
                }
            }
            return result;
        }

        /// <summary>줄인 칸마다 원본 픽셀 몇 개가 얼마나 들어가는지 (한 축)</summary>
        private readonly struct Coverage
        {
            public readonly int Span;
            public readonly int[] First;
            public readonly float[] Weights;

            public Coverage(float start, float length, int count, int limit)
            {
                float step = length / count;
                Span = Math.Min(limit, (int)Math.Ceiling(step) + 1);
                First = new int[count];
                Weights = new float[count * Span];
                for (int d = 0; d < count; d++)
                {
                    float from = start + d * step, to = from + step;
                    First[d] = Math.Min((int)from, limit - Span);
                    for (int i = 0; i < Span; i++)
                    {
                        int pixel = First[d] + i;
                        Weights[d * Span + i] = Math.Max(0f, Math.Min(to, pixel + 1) - Math.Max(from, pixel)) / step;
                    }
                }
            }
        }

        /// <summary>
        /// 평균 0 · 길이 1로 맞춘 별 견본. 네 원이 모서리에서 파고들고 남은 모양이고, 꼭짓점 끝은 조금 잘려 있다.
        /// </summary>
        private sealed class Template
        {
            public readonly int Length;
            public readonly float[] Weights;

            public Template(int mark)
            {
                // 표시 반지름을 1로 둔 값. 실제 표시의 윤곽에 맞춰 잰 값이다
                const double Tip = 26.0 / 24.0;
                const double Radius = 1.3 * Tip;
                const int Sub = 16;
                double center = (Tip + Math.Sqrt(2 * Radius * Radius - Tip * Tip)) / 2;

                Length = mark + 2;
                Weights = new float[Length * Length];
                double mean = 0;
                for (int y = 0; y < Length; y++)
                {
                    for (int x = 0; x < Length; x++)
                    {
                        int inside = 0;
                        for (int j = 0; j < Sub; j++)
                        {
                            for (int i = 0; i < Sub; i++)
                            {
                                double u = Math.Abs((x + (i + 0.5) / Sub - Length * 0.5) / (mark * 0.5));
                                double v = Math.Abs((y + (j + 0.5) / Sub - Length * 0.5) / (mark * 0.5));
                                if (u > 1 || v > 1 || u + v > Tip) continue;
                                if ((u - center) * (u - center) + (v - center) * (v - center) >= Radius * Radius) inside++;
                            }
                        }
                        float value = inside / (float)(Sub * Sub);
                        Weights[y * Length + x] = value;
                        mean += value;
                    }
                }

                mean /= Weights.Length;
                double norm = 0;
                foreach (float value in Weights) norm += (value - mean) * (value - mean);
                norm = Math.Sqrt(norm);
                for (int i = 0; i < Weights.Length; i++) Weights[i] = (float)((Weights[i] - mean) / norm);
            }
        }
    }
}
