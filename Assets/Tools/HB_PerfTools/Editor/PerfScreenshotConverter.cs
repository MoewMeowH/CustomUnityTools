using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace HB.Perf.Editor
{
    /// <summary>.rgb 한 장을 위 → 아래 줄 순서로 풀어 둔 것.</summary>
    internal sealed class PerfRgbImage
    {
        public int Width, Height;
        public bool UvStartsAtTop;
        /// <summary>RGB24, 첫 줄이 화면 위</summary>
        public byte[] RgbTopDown;
    }

    /// <summary>
    /// 히치 스크린샷 원본(.rgb: 머리 + RGB24)을 읽어 PNG · 텍스처로 바꾼다. 기기에서는 인코딩하지 않으므로 에디터가 한다.
    /// 줄 순서는 머리의 graphicsUVStartsAtTop으로 정한다: 1이면 파일 줄이 이미 위 → 아래 (D3D12 에디터에서 실측),
    /// 0이면 아래 → 위로 보고 뒤집는다 — GLES · Vulkan 기기에서는 아직 확인하지 않았다.
    /// </summary>
    internal static class PerfScreenshotConverter
    {
        private const int MaxEdge = 8192;

        public static string PngPathFor(string rgbPath) => Path.ChangeExtension(rgbPath, ".png");

        public static PerfRgbImage Read(string path, out string error)
        {
            error = null;
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (IOException e)
            {
                error = e.GetType().Name;
                return null;
            }
            return Parse(bytes, out error);
        }

        public static PerfRgbImage Parse(byte[] bytes, out string error)
        {
            error = null;
            if (bytes == null || bytes.Length < SessionSchema.ScreenshotHeaderBytes)
            {
                error = "too short";
                return null;
            }
            int o = 0;
            uint magic = unchecked((uint)GetInt(bytes, ref o));
            int version = GetInt(bytes, ref o);
            int width = GetInt(bytes, ref o);
            int height = GetInt(bytes, ref o);
            int uvTop = GetInt(bytes, ref o);
            int format = GetInt(bytes, ref o);
            if (magic != SessionSchema.ScreenshotMagic) { error = "bad magic"; return null; }
            if (version != 1) { error = "unknown version " + version; return null; }
            if (format != SessionSchema.ScreenshotFormatRgb24) { error = "unknown format " + format; return null; }
            if (width <= 0 || height <= 0 || width > MaxEdge || height > MaxEdge) { error = "bad size"; return null; }
            int stride = width * 3;
            if (bytes.Length - o < stride * height) { error = "truncated"; return null; }

            var img = new PerfRgbImage { Width = width, Height = height, UvStartsAtTop = uvTop != 0, RgbTopDown = new byte[stride * height] };
            for (int y = 0; y < height; y++)
            {
                int srcRow = img.UvStartsAtTop ? y : height - 1 - y;
                Buffer.BlockCopy(bytes, o + srcRow * stride, img.RgbTopDown, y * stride, stride);
            }
            return img;
        }

        /// <summary>Unity 텍스처(첫 줄이 아래)로. 쓴 뒤 DestroyImmediate는 부른 쪽 몫.</summary>
        public static Texture2D ToTexture(PerfRgbImage img)
        {
            int stride = img.Width * 3;
            var bottomUp = new byte[img.RgbTopDown.Length];
            for (int y = 0; y < img.Height; y++)
                Buffer.BlockCopy(img.RgbTopDown, y * stride, bottomUp, (img.Height - 1 - y) * stride, stride);
            var tex = new Texture2D(img.Width, img.Height, TextureFormat.RGB24, false, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            tex.LoadRawTextureData(bottomUp);
            tex.Apply(false, false);
            return tex;
        }

        public static byte[] ToPng(PerfRgbImage img)
        {
            var tex = ToTexture(img);
            try
            {
                return tex.EncodeToPNG();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        /// <summary>세션의 hitches/*.rgb · manual/*.rgb 중 PNG가 없는 것을 옆에 PNG로 만든다 (메인 스레드). 만든 수를 돌려준다.</summary>
        public static int ConvertSession(string sessionDir, List<string> warnings) =>
            ConvertFolder(Path.Combine(sessionDir, SessionSchema.HitchFolder), warnings) +
            ConvertFolder(Path.Combine(sessionDir, SessionSchema.ManualFolder), warnings);

        private static int ConvertFolder(string folder, List<string> warnings)
        {
            if (!Directory.Exists(folder)) return 0;
            int made = 0;
            foreach (string rgb in Directory.GetFiles(folder, "*" + SessionSchema.ScreenshotExtension))
            {
                string png = PngPathFor(rgb);
                if (File.Exists(png)) continue;
                var img = Read(rgb, out string error);
                if (img == null)
                {
                    warnings?.Add($"{Path.GetFileName(rgb)}: PNG로 바꾸지 못함 ({error})");
                    continue;
                }
                try
                {
                    File.WriteAllBytes(png, ToPng(img));
                    made++;
                }
                catch (IOException e)
                {
                    warnings?.Add($"{Path.GetFileName(rgb)}: PNG 저장 실패 ({e.GetType().Name})");
                }
            }
            return made;
        }

        private static int GetInt(byte[] b, ref int o)
        {
            int v = b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24);
            o += 4;
            return v;
        }
    }
}
