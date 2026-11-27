using System;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>결과 JSON 형식 번호. 0.x 동안은 바뀔 수 있다 — 읽는 쪽(2b)은 이 값을 보고 판단한다.</summary>
    internal static class ResultSchema
    {
        internal const int Version = 1;
    }

    internal static class CaptureMode
    {
        /// <summary>① 화면을 바꾼 뒤 UI 열기</summary>
        internal const string OpenAfterResize = "open_after_resize";
        /// <summary>② UI를 연 채로 화면 바꾸기</summary>
        internal const string ResizeWhileOpen = "resize_while_open";
    }

    internal static class ItemStatus
    {
        internal const string Captured = "captured";
        internal const string NoData = "no_data";
        internal const string Failed = "failed";
    }

    internal static class HintType
    {
        internal const string OffScreen = "off_screen";
        internal const string SafeArea = "safe_area";
        internal const string TmpOverflow = "tmp_overflow";
        internal const string TmpTruncated = "tmp_truncated";
        internal const string TmpMinAutoSize = "tmp_min_autosize";
        internal const string ResizeDiff = "resize_diff";
    }

    [Serializable]
    internal sealed class RunManifest
    {
        public int schemaVersion = ResultSchema.Version;
        public string runId;
        public string createdAtUtc;
        public string unityVersion;
        public string driver;
        public string hookType;
        public string profilePath;
        public string planHash;
        public int expectedItems;
        /// <summary>running · completed · stopped · aborted</summary>
        public string status;
        public string statusMessage;
        public string[] restoreWarnings;
        /// <summary>저장에 실패한 항목 (키: 이유). 있으면 이어 하기로 다시 찍는다.</summary>
        public string[] writeFailures;
        /// <summary>스크린샷 폴더 절대 경로 — 이어 하기는 이 값을 쓴다.</summary>
        public string screenshotFolder;
    }

    [Serializable]
    internal sealed class ElementLayout
    {
        public string key;
        /// <summary>hook · path · path_index (같은 이름 형제가 있어 순번을 붙임 — 순서가 바뀌면 흔들린다)</summary>
        public string keyKind;
        /// <summary>graphic · selectable · text</summary>
        public string kind;
        /// <summary>화면 픽셀 좌표 네 꼭짓점 (왼아래부터 시계 방향, 반올림 없음)</summary>
        public Vector2[] corners;
        /// <summary>마스크 · 스크롤 뷰포트로 잘린 뒤 보이는 영역 (화면 픽셀)</summary>
        public Rect visibleRect;
        public bool visible;
        /// <summary>그림 모양 Mask를 사각형으로 본 근사가 들어갔다</summary>
        public bool clipApprox;
        /// <summary>힌트 검사에서 뺀 이유 (clipped · invisible · transparent_selectable · no_camera). 비면 검사함</summary>
        public string excluded;
    }

    [Serializable]
    internal sealed class Hint
    {
        public string type;
        public string elementKey;
        public string detail;
        public bool ignored;
        public string ignoreReason;
    }

    [Serializable]
    internal sealed class CaptureResult
    {
        public int schemaVersion = ResultSchema.Version;
        public string runId;
        public string itemKey;
        public string inputHash;
        public string captureId;
        public string targetId;
        public string[] openChain;
        public string dataMemo;
        public string status;
        /// <summary>실패한 단계 (display · session · open · ready · capture · close · write)</summary>
        public string failStage;
        public string message;
        public string mode;
        public string locale;
        public string driver;
        /// <summary>checked · unknown (Game 뷰)</summary>
        public string safeAreaCheck;
        public string presetId;
        public string fromPresetId;
        /// <summary>②의 비교 기준 ① 항목 키</summary>
        public string baselineKey;
        /// <summary>②만: compared (비교함) · no_baseline (기준 ①이 없어 비교 못 함)</summary>
        public string baselineCompare;
        public string deviceAssetPath;
        public string deviceGuid;
        public string deviceDefinitionHash;
        public int frame;
        public DisplayObservation display;
        public DisplayObservation fromDisplay;
        public string screenshotFile;
        public int pngWidth;
        public int pngHeight;
        public long pngBytes;
        public string pngSha256;
        public ElementLayout[] elements;
        public Hint[] hints;
    }

    /// <summary>checkpoint.jsonl 한 줄. PNG · JSON을 다 쓰고 검증한 뒤에만 적는다.</summary>
    [Serializable]
    internal sealed class CheckpointLine
    {
        public string itemKey;
        public string inputHash;
        public string status;
        public string jsonFile;
        public string screenshotFile;
        public long pngBytes;
        public string pngSha256;
        public string completedAtUtc;
    }
}
