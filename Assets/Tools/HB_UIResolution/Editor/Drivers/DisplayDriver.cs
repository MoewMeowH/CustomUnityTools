using System;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    public enum DriverKind
    {
        DeviceSimulator,
        GameView,
    }

    /// <summary>찍을 화면 하나 (세로). Simulator면 기기 에셋 · 화면 번호, Game 뷰면 크기만.</summary>
    internal sealed class DisplaySpec
    {
        public string PresetId;
        public int Width;
        public int Height;
        public string DeviceAssetPath;
        public string DeviceGuid;
        public int ScreenIndex;
        /// <summary>.device 파일 내용의 SHA-256 (기기 정의가 바뀌면 이어 하기가 다시 찍는다).</summary>
        public string DefinitionHash;
        public bool HasExpectedSafeArea;
        public Rect ExpectedSafeArea;

        public override string ToString() => $"{PresetId} {Width}x{Height}" + (string.IsNullOrEmpty(DeviceAssetPath) ? "" : $" ({DeviceAssetPath}#{ScreenIndex})");
    }

    [Serializable]
    internal struct DisplayObservation
    {
        public int width;
        public int height;
        public Rect safeArea;
        public int cutoutCount;
        public float dpi;
        public string orientation;

        public static DisplayObservation Read() => new DisplayObservation
        {
            width = Screen.width,
            height = Screen.height,
            safeArea = Screen.safeArea,
            cutoutCount = Screen.cutouts == null ? 0 : Screen.cutouts.Length,
            dpi = Screen.dpi,
            orientation = Screen.orientation.ToString(),
        };

        public bool SameAs(in DisplayObservation other) =>
            width == other.width && height == other.height && safeArea == other.safeArea && cutoutCount == other.cutoutCount;
    }

    /// <summary>실행 하나 동안 화면을 바꾸는 쪽. 실행 시작 때 하나로 정하고 실행 중에 바꾸지 않는다.</summary>
    internal interface IDisplayDriver
    {
        DriverKind Kind { get; }
        /// <summary>safe area를 기기 값으로 흉내 내는가 (Game 뷰는 false → safe area 힌트 '모름').</summary>
        bool SimulatesSafeArea { get; }
        /// <summary>원래 상태를 기억하고 이 드라이버가 쓰는 메인 Play 뷰로 바꾼다.</summary>
        void Begin();
        void Apply(DisplaySpec spec);
        /// <summary>에디터 업데이트마다 불린다 (단계가 있는 전환을 이어 간다).</summary>
        void Tick();
        /// <summary>지금 관측값이 <see cref="Apply"/>한 화면과 같은가. 다르면 <paramref name="mismatch"/>에 이유.</summary>
        bool Matches(in DisplayObservation observed, out string mismatch);
        /// <summary>원래 메인 뷰 · 기기 · 사이즈로 되돌린다. 다 되돌렸으면 true, 일부만이면 false와 이유.</summary>
        bool End(out string detail);
    }

    internal static class DriverMatch
    {
        internal static bool Size(DisplaySpec spec, in DisplayObservation o, out string mismatch)
        {
            if (spec == null)
            {
                mismatch = "적용한 화면이 없다";
                return false;
            }
            if (o.width != spec.Width || o.height != spec.Height)
            {
                mismatch = $"화면 {o.width}x{o.height} (기대 {spec.Width}x{spec.Height})";
                return false;
            }
            if (o.height < o.width)
            {
                mismatch = $"가로 화면 {o.width}x{o.height} (세로 전용)";
                return false;
            }
            mismatch = null;
            return true;
        }
    }
}
