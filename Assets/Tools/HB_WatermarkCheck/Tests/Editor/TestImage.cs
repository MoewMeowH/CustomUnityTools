using System;
using System.Collections.Generic;
using HB.WatermarkCheck.Editor;
using UnityEngine;

namespace HB.WatermarkCheck.Tests
{
    /// <summary>시험용 그림을 코드로 그리고 파일 형식별 바이트로 만든다. 윗줄부터 담는다.</summary>
    internal sealed class TestImage
    {
        public readonly int Width;
        public readonly int Height;
        public readonly Color32[] Pixels;

        /// <summary>천천히 변하는 무늬 배경. 아래쪽 일부는 투명하다.</summary>
        public TestImage(int width, int height)
        {
            Width = width;
            Height = height;
            Pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float wave = 60f + 25f * Mathf.Sin(x * 0.021f) + 20f * Mathf.Cos(y * 0.017f + x * 0.004f);
                    byte alpha = (byte)(y > height * 0.9f && x < width * 0.3f ? 0 : 255);
                    Pixels[y * width + x] = new Color32((byte)(wave * 1.1f), (byte)wave, (byte)(wave * 0.7f), alpha);
                }
            }
        }

        /// <summary>
        /// 흰 별을 반투명하게 얹는다. 견본(원호)과 같은 식을 쓰면 자기 자신과 비교하게 되므로 초타원 식으로 그린다.
        /// </summary>
        public TestImage AddSparkle(float centerX, float centerY, float size, float opacity) =>
            Blend(centerX, centerY, size, opacity, (u, v) => Math.Pow(u, 0.67) + Math.Pow(v, 0.67) <= 1);

        public TestImage AddCircle(float centerX, float centerY, float size, float opacity) =>
            Blend(centerX, centerY, size, opacity, (u, v) => u * u + v * v <= 1);

        /// <summary>투명도를 없앤다. gray면 회색으로도 바꾼다.</summary>
        public TestImage MakeOpaque(bool gray)
        {
            for (int i = 0; i < Pixels.Length; i++)
            {
                Color32 c = Pixels[i];
                Pixels[i] = gray ? new Color32(c.r, c.r, c.r, 255) : new Color32(c.r, c.g, c.b, 255);
            }
            return this;
        }

        private TestImage Blend(float centerX, float centerY, float size, float opacity, Func<double, double, bool> inside)
        {
            const int Sub = 4;
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (Mathf.Abs(x - centerX) > size || Mathf.Abs(y - centerY) > size) continue;

                    int hits = 0;
                    for (int j = 0; j < Sub; j++)
                        for (int i = 0; i < Sub; i++)
                            if (inside(Math.Abs(x + (i + 0.5) / Sub - centerX) / (size * 0.5), Math.Abs(y + (j + 0.5) / Sub - centerY) / (size * 0.5)))
                                hits++;

                    float mark = opacity * hits / (Sub * Sub);
                    Color32 c = Pixels[y * Width + x];
                    float under = c.a / 255f * (1f - mark), alpha = mark + under;
                    if (alpha <= 0f) continue;
                    Pixels[y * Width + x] = new Color32(
                        (byte)Mathf.Round((255f * mark + c.r * under) / alpha),
                        (byte)Mathf.Round((255f * mark + c.g * under) / alpha),
                        (byte)Mathf.Round((255f * mark + c.b * under) / alpha),
                        (byte)Mathf.Round(alpha * 255f));
                }
            }
            return this;
        }

        public LuminanceImage ToLuminance() => ImageReader.FromColors(BottomUp(), Width, Height);

        public byte[] ToPng() => Encode(texture => texture.EncodeToPNG());

        public byte[] ToJpg() => Encode(texture => texture.EncodeToJPG(95));

        private byte[] Encode(Func<Texture2D, byte[]> encode)
        {
            var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
            texture.SetPixels32(BottomUp());
            byte[] file = encode(texture);
            UnityEngine.Object.DestroyImmediate(texture);
            return file;
        }

        private Color32[] BottomUp()
        {
            var colors = new Color32[Pixels.Length];
            for (int y = 0; y < Height; y++) Array.Copy(Pixels, y * Width, colors, (Height - 1 - y) * Width, Width);
            return colors;
        }

        /// <summary>bits: 8(회색 = r 채널) · 24 · 32. extras: 머리말 뒤에 설명 글과 쓰지 않는 색상표를 넣는다.</summary>
        public byte[] ToTga(bool rle, bool topDown, int bits = 32, bool extras = false)
        {
            var file = new List<byte>(new byte[18]);
            if (extras)
            {
                file[0] = 5;
                file[1] = 1;
                file[5] = 3;
                file[7] = 24;
                file.AddRange(new byte[5 + 3 * 3]);
            }
            file[2] = (byte)((bits == 8 ? 3 : 2) + (rle ? 8 : 0));
            file[12] = (byte)Width;
            file[13] = (byte)(Width >> 8);
            file[14] = (byte)Height;
            file[15] = (byte)(Height >> 8);
            file[16] = (byte)bits;
            file[17] = (byte)((bits == 32 ? 8 : 0) | (topDown ? 0x20 : 0));

            Color32[] colors = topDown ? Pixels : BottomUp();
            for (int i = 0; i < colors.Length;)
            {
                int run = 1;
                if (rle)
                {
                    while (run < 128 && i + run < colors.Length && colors[i + run].Equals(colors[i])) run++;
                    // 같은 픽셀이 이어지면 반복 묶음, 아니면 한 픽셀짜리 원본 묶음
                    file.Add((byte)(run > 1 ? 0x80 | (run - 1) : 0));
                }
                if (bits > 8)
                {
                    file.Add(colors[i].b);
                    file.Add(colors[i].g);
                }
                file.Add(colors[i].r);
                if (bits == 32) file.Add(colors[i].a);
                i += run;
            }
            return file.ToArray();
        }

        /// <summary>matted: 포토샵처럼 투명도를 레이어 구역에 표시하고 색을 흰 바탕에 섞어 둔다. gray면 r 채널만 담는다. 투명도 뒤의 마지막 채널은 저장된 선택 영역.</summary>
        public byte[] ToPsd(bool rle, int depth = 8, bool matted = false, bool gray = false)
        {
            int colors = gray ? 1 : 3, channels = colors + 2;
            var file = new List<byte> { (byte)'8', (byte)'B', (byte)'P', (byte)'S', 0, 1, 0, 0, 0, 0, 0, 0 };
            AddBig(file, channels, 2);
            AddBig(file, Height, 4);
            AddBig(file, Width, 4);
            AddBig(file, depth, 2);
            AddBig(file, gray ? 1 : 3, 2);
            AddBig(file, 0, 4);
            AddBig(file, 4, 4);
            AddBig(file, 0, 4);
            if (matted)
            {
                AddBig(file, 8, 4);
                AddBig(file, 4, 4);
                AddBig(file, -1, 2);
                AddBig(file, 0, 2);
            }
            else
            {
                AddBig(file, 0, 4);
            }
            AddBig(file, rle ? 1 : 0, 2);

            var lengths = new List<byte>();
            var data = new List<byte>();
            for (int c = 0; c < channels; c++)
            {
                for (int y = 0; y < Height; y++)
                {
                    var row = new List<byte>();
                    for (int x = 0; x < Width; x++)
                    {
                        Color32 p = Pixels[y * Width + x];
                        int value = c == colors ? p.a : c > colors ? 77 : c == 0 ? p.r : c == 1 ? p.g : p.b;
                        if (matted && c < colors) value = (value * p.a + 255 * (255 - p.a)) / 255;
                        row.Add((byte)value);
                        if (depth == 16) row.Add((byte)value);
                    }
                    if (rle) row = PackBits(row);
                    AddBig(lengths, row.Count, 2);
                    data.AddRange(row);
                }
            }
            if (rle) file.AddRange(lengths);
            file.AddRange(data);
            return file.ToArray();
        }

        private static List<byte> PackBits(List<byte> row)
        {
            var packed = new List<byte>();
            for (int i = 0; i < row.Count;)
            {
                int run = 1;
                while (run < 128 && i + run < row.Count && row[i + run] == row[i]) run++;
                packed.Add((byte)(run > 1 ? 257 - run : 0));
                packed.Add(row[i]);
                i += run;
            }
            return packed;
        }

        private static void AddBig(List<byte> file, int value, int count)
        {
            for (int i = count - 1; i >= 0; i--) file.Add((byte)(value >> (8 * i)));
        }
    }
}
