using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace HB.WatermarkCheck.Editor
{
    /// <summary>그림 한 장의 AI 생성 기록과 ✦ 모양을 함께 보고 알릴지 정한다</summary>
#if UNITY_AUTOSTATICS_CLEANUP_ANALYSIS_ENABLED || UNITY_6000_5_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class WatermarkInspector
    {
        public const string LogHead = "[HB_WatermarkCheck]";

        // 표시가 있는 실제 그림 두 장(0.99 · 0.93)과 없는 그림들의 점수를 재서 잡은 기준. 견본을 바꾸면 다시 재야 한다
        public const float ThresholdWithRecord = 0.8f;
        public const float ThresholdWithoutRecord = 0.9f;

        // C2PA의 생성 방식 값. 일부만 AI로 만든 compositeWithTrainedAlgorithmicMedia도 이 낱말로 걸린다. 소문자로 비교한다
        private static readonly byte[] s_Record = Encoding.ASCII.GetBytes("trainedalgorithmicmedia");

        public readonly struct Result
        {
            /// <summary>그림을 읽지 못했으면 false (나머지 값은 뜻이 없다)</summary>
            public readonly bool Readable;
            public readonly bool HasRecord;
            public readonly SparkleMatcher.Match Match;

            public Result(bool hasRecord, SparkleMatcher.Match match)
            {
                Readable = true;
                HasRecord = hasRecord;
                Match = match;
            }

            public bool IsSuspect => Readable && Match.Score >= (HasRecord ? ThresholdWithRecord : ThresholdWithoutRecord);
        }

        /// <summary>검사할 에셋인지: Assets 아래의 PNG · JPG · TGA · PSD</summary>
        public static bool IsTarget(string assetPath)
        {
            if (!assetPath.StartsWith("Assets/", StringComparison.Ordinal)) return false;
            string extension = Path.GetExtension(assetPath);
            return IsPngOrJpg(extension) || Is(extension, ".tga") || Is(extension, ".psd");
        }

        /// <summary>
        /// 메인 스레드에서 해야 하는 일(PNG · JPG 풀기)까지 하고, 나머지를 돌려준다. 돌려받은 일은 어느 스레드에서나 부를 수 있다.
        /// </summary>
        public static Func<Result> Prepare(string path)
        {
            string extension = Path.GetExtension(path);
            if (Is(extension, ".tga")) return () => ReadAndExamine(path, ImageReader.ReadTga);
            if (Is(extension, ".psd")) return () => ReadAndExamine(path, ImageReader.ReadPsd);

            byte[] file = ReadFile(path);
            if (file == null) return () => default;
            Color32[] colors = ImageReader.DecodePngOrJpg(file, out int width, out int height);
            if (colors == null) return () => default;
            return () => Examine(file, ImageReader.FromColors(colors, width, height));
        }

        public static bool HasRecord(byte[] file)
        {
            int last = file.Length - s_Record.Length;
            for (int i = 0; i <= last; i++)
            {
                int n = 0;
                while (n < s_Record.Length && (file[i + n] | 0x20) == s_Record[n]) n++;
                if (n == s_Record.Length) return true;
            }
            return false;
        }

        /// <summary>표시가 의심되면 경고 한 줄을 남긴다. 누르면 그 그림이 Project 창에서 강조된다.</summary>
        public static void Log(string assetPath, Result result)
        {
            if (!result.IsSuspect) return;

            SparkleMatcher.Match match = result.Match;
            string message = string.Format(CultureInfo.InvariantCulture,
                "{0} AI 워터마크(✦)로 보이는 표시가 있습니다: {1} (점수 {2:0.00} · 위치 {3:0}, {4:0} · 크기 {5:0}px · AI 생성 기록 {6})",
                LogHead, assetPath, match.Score, match.X, match.Y, match.Size, result.HasRecord ? "있음" : "없음");
            Debug.LogWarning(message, AssetDatabase.LoadMainAssetAtPath(assetPath));
        }

        private static Result ReadAndExamine(string path, Func<byte[], LuminanceImage> read)
        {
            byte[] file = ReadFile(path);
            return file == null ? default : Examine(file, read(file));
        }

        // 뒤에서 읽는 동안에도 에디터나 다른 프로그램이 그 파일을 저장 · 이동 · 삭제할 수 있게 연다 (File.ReadAllBytes는 막는다)
        private static byte[] ReadFile(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > int.MaxValue) return null;
                using var reader = new BinaryReader(stream);
                return reader.ReadBytes((int)stream.Length);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static Result Examine(byte[] file, LuminanceImage image) =>
            image == null ? default : new Result(HasRecord(file), SparkleMatcher.Find(image));

        private static bool IsPngOrJpg(string extension) => Is(extension, ".png") || Is(extension, ".jpg") || Is(extension, ".jpeg");

        private static bool Is(string extension, string expected) => string.Equals(extension, expected, StringComparison.OrdinalIgnoreCase);
    }
}
