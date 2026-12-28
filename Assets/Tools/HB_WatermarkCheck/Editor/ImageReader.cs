using System;
using UnityEngine;

namespace HB.WatermarkCheck.Editor
{
    /// <summary>
    /// 그림 파일을 밝기 그림으로 읽는다. 임포트된 텍스처는 크기 제한으로 줄어 있을 수 있어(표시도 같이 작아짐) 원본 파일을 읽는다.
    /// 읽지 못하면 null — 깨진 파일, git LFS 포인터, 지원하지 않는 색 방식.
    /// </summary>
    internal static class ImageReader
    {
        // Unity 텍스처의 한 변 상한. 깨진 머리말의 터무니없는 크기로 메모리를 잡지 않게 한다
        private const int MaxSide = 16384;

        /// <summary>PNG · JPG를 푼다 (메인 스레드). 아래 줄부터 담긴다.</summary>
        public static Color32[] DecodePngOrJpg(byte[] file, out int width, out int height)
        {
            width = height = 0;
            // LoadImage는 PNG · JPG가 아닌 바이트(LFS 포인터 등)를 받으면 콘솔에 EXR 오류를 남기므로 먼저 거른다
            bool png = file.Length > 4 && file[0] == 0x89 && file[1] == 'P' && file[2] == 'N' && file[3] == 'G';
            bool jpg = file.Length > 4 && file[0] == 0xFF && file[1] == 0xD8 && file[2] == 0xFF;
            if (!png && !jpg) return null;

            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                bool loaded = texture.LoadImage(file);
                width = texture.width;
                height = texture.height;
                return loaded ? texture.GetPixels32() : null;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        public static LuminanceImage FromColors(Color32[] colors, int width, int height)
        {
            var image = new LuminanceImage(width, height);
            for (int y = 0; y < height; y++)
            {
                int source = (height - 1 - y) * width, target = y * width;
                for (int x = 0; x < width; x++)
                {
                    Color32 c = colors[source + x];
                    image.Pixels[target + x] = LuminanceImage.Blend(c.r, c.g, c.b, c.a);
                }
            }
            return image;
        }

        /// <summary>TGA: 회색 8비트 · 색 24/32비트, 압축 없음 · RLE. 색상표 · 16비트는 읽지 않는다.</summary>
        public static LuminanceImage ReadTga(byte[] file)
        {
            const int HeaderSize = 18;
            if (file.Length < HeaderSize) return null;

            int type = file[2];
            int width = file[12] | file[13] << 8;
            int height = file[14] | file[15] << 8;
            int bits = file[16];
            bool gray = type == 3 || type == 11;
            bool color = type == 2 || type == 10;
            if (!(gray && bits == 8 || color && (bits == 24 || bits == 32))) return null;
            if (!IsValidSize(width, height)) return null;

            int bytes = bits / 8;
            bool hasAlpha = bits == 32 && (file[17] & 0x0F) != 0;
            bool topDown = (file[17] & 0x20) != 0;
            bool rle = type >= 9;
            // 색상표가 있어도 색 방식에서는 쓰지 않으므로 건너뛴다
            int colorMapBytes = file[1] == 0 ? 0 : (file[5] | file[6] << 8) * ((file[7] + 7) / 8);
            int offset = HeaderSize + file[0] + colorMapBytes;

            var image = new LuminanceImage(width, height);
            int total = width * height;
            for (int i = 0; i < total;)
            {
                int count = total - i;
                bool repeat = false;
                if (rle)
                {
                    if (offset >= file.Length) return null;
                    int packet = file[offset++];
                    count = Math.Min(count, (packet & 0x7F) + 1);
                    repeat = (packet & 0x80) != 0;
                }
                if (offset + (long)(repeat ? 1 : count) * bytes > file.Length) return null;

                for (int n = 0; n < count; n++, i++)
                {
                    int p = repeat ? offset : offset + n * bytes;
                    int y = i / width;
                    int target = (topDown ? y : height - 1 - y) * width + i % width;
                    image.Pixels[target] = bytes == 1
                        ? file[p]
                        : LuminanceImage.Blend(file[p + 2], file[p + 1], file[p], hasAlpha ? file[p + 3] : 255);
                }
                offset += (repeat ? 1 : count) * bytes;
            }
            return image;
        }

        /// <summary>PSD의 병합 이미지: RGB · 회색, 채널당 8/16비트, 압축 없음 · RLE.</summary>
        public static LuminanceImage ReadPsd(byte[] file)
        {
            const int HeaderSize = 26;
            if (file.Length < HeaderSize || file[0] != '8' || file[1] != 'B' || file[2] != 'P' || file[3] != 'S') return null;
            // 판 2는 확장자만 .psd인 PSB(큰 문서 형식). 길이 칸의 크기가 달라 이 방법으로 읽지 못한다
            if (ReadBig(file, 4, 2) != 1) return null;

            int channels = ReadBig(file, 12, 2);
            int height = ReadBig(file, 14, 4);
            int width = ReadBig(file, 18, 4);
            int depth = ReadBig(file, 22, 2);
            int mode = ReadBig(file, 24, 2);
            int colors = mode == 3 ? 3 : mode == 1 ? 1 : 0;
            if (colors == 0 || channels < colors || (depth != 8 && depth != 16) || !IsValidSize(width, height)) return null;

            // 색상표 · 리소스 · 레이어 순서로 길이 + 내용이 이어지고, 그 뒤가 병합 이미지다
            long offset = HeaderSize;
            bool matted = false;
            for (int section = 0; section < 3; section++)
            {
                if (offset + 4 > file.Length) return null;
                uint length = (uint)ReadBig(file, (int)offset, 4);
                // 레이어 수가 음수면 병합 이미지에 투명도가 있고, 색은 흰 바탕에 섞여 있다
                if (section == 2 && length >= 6 && offset + 10 <= file.Length) matted = (short)ReadBig(file, (int)offset + 8, 2) < 0;
                offset += 4 + (long)length;
            }
            if (offset + 2 > file.Length) return null;
            int compression = ReadBig(file, (int)offset, 2);
            if (compression > 1) return null;

            int used = Math.Min(channels, colors + 1);
            byte[][] planes = compression == 0
                ? ReadRawPlanes(file, offset + 2, used, width, height, depth / 8)
                : ReadPackedPlanes(file, offset + 2, used, channels, width, height, depth / 8);
            if (planes == null) return null;

            var image = new LuminanceImage(width, height);
            for (int i = 0; i < image.Pixels.Length; i++)
            {
                int r = planes[0][i];
                int g = colors == 3 ? planes[1][i] : r;
                int b = colors == 3 ? planes[2][i] : r;
                int a = used > colors ? planes[colors][i] : 255;
                if (matted)
                {
                    int merged = LuminanceImage.Blend(r, g, b, 255);
                    image.Pixels[i] = (byte)Math.Max(0, merged - (255 - LuminanceImage.Backdrop) * (255 - a) / 255);
                }
                else
                {
                    image.Pixels[i] = LuminanceImage.Blend(r, g, b, a);
                }
            }
            return image;
        }

        private static byte[][] ReadRawPlanes(byte[] file, long offset, int used, int width, int height, int bytes)
        {
            long planeSize = (long)width * height * bytes;
            if (offset + planeSize * used > file.Length) return null;

            var planes = new byte[used][];
            for (int c = 0; c < used; c++)
            {
                planes[c] = new byte[width * height];
                long start = offset + planeSize * c;
                for (int i = 0; i < planes[c].Length; i++) planes[c][i] = file[start + (long)i * bytes];
            }
            return planes;
        }

        // 줄마다 압축한 길이의 표(모든 채널)가 먼저 나오고, 줄이 채널 순서로 이어진다
        private static byte[][] ReadPackedPlanes(byte[] file, long offset, int used, int channels, int width, int height, int bytes)
        {
            long data = offset + 2L * channels * height;
            if (data > file.Length) return null;

            var planes = new byte[used][];
            var row = new byte[width * bytes];
            for (int c = 0; c < used; c++)
            {
                planes[c] = new byte[width * height];
                for (int y = 0; y < height; y++)
                {
                    int packed = ReadBig(file, (int)offset + 2 * (c * height + y), 2);
                    if (data + packed > file.Length || !UnpackBits(file, (int)data, packed, row)) return null;
                    data += packed;
                    for (int x = 0; x < width; x++) planes[c][y * width + x] = row[x * bytes];
                }
            }
            return planes;
        }

        private static bool UnpackBits(byte[] file, int offset, int length, byte[] row)
        {
            int end = offset + length, x = 0;
            while (x < row.Length)
            {
                if (offset >= end) return false;
                int code = (sbyte)file[offset++];
                if (code == -128) continue;

                bool repeat = code < 0;
                int count = (repeat ? -code : code) + 1;
                if (x + count > row.Length || offset + (repeat ? 1 : count) > end) return false;
                for (int n = 0; n < count; n++) row[x++] = file[repeat ? offset : offset + n];
                offset += repeat ? 1 : count;
            }
            return true;
        }

        private static bool IsValidSize(int width, int height) =>
            width > 0 && height > 0 && width <= MaxSide && height <= MaxSide;

        private static int ReadBig(byte[] file, int offset, int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++) value = value << 8 | file[offset + i];
            return value;
        }
    }
}
