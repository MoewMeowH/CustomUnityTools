using System;
using System.Collections.Generic;

namespace HB.UIResolution.Editor
{
    /// <summary>확인 상태 파일 형식 번호. 0.x 동안은 바뀔 수 있다.</summary>
    internal static class ReviewSchema
    {
        internal const int Version = 1;
    }

    internal static class ReviewStatus
    {
        internal const string Ok = "ok";
        internal const string Problem = "problem";
    }

    /// <summary>항목 하나의 확인 기록. 확인하지 않은 항목은 파일에 적지 않는다 (= 미확인).</summary>
    [Serializable]
    internal sealed class ReviewEntry
    {
        /// <summary>결과 JSON의 itemKey (모드|언어|대상|[원본&gt;]프리셋 — runId가 없어 실행이 달라도 같다)</summary>
        public string itemKey;
        public string status;
        public string memo;
        public string reviewer;
        public string reviewedAtUtc;
        /// <summary>확인할 때 본 실행</summary>
        public string runId;
        /// <summary>확인할 때의 레이아웃 지문. 다음 실행과 같으면 확인을 이어받는다.</summary>
        public string layoutFingerprint;
        /// <summary>확인할 때의 PNG 해시. 지문은 같은데 이 값만 다르면 "내용만 바뀜".</summary>
        public string pngSha256;

        internal ReviewEntry Clone() => (ReviewEntry)MemberwiseClone();
    }

    /// <summary>UI(대상) 하나의 확인 상태 파일 — git에 커밋한다.</summary>
    [Serializable]
    internal sealed class ReviewFile
    {
        public int schemaVersion = ReviewSchema.Version;
        public string targetId;
        public List<ReviewEntry> entries = new List<ReviewEntry>();

        internal ReviewEntry Find(string itemKey) => entries.Find(e => e.itemKey == itemKey);
    }

    internal enum ReviewState
    {
        Unreviewed,
        Ok,
        Problem,
        /// <summary>결과가 no_data — 확인 대상이 아니라 "채울 데이터" 목록으로 본다</summary>
        NoData,
        /// <summary>결과가 failed — 확인 대상이 아니라 실패 목록으로 본다</summary>
        Failed,
    }

    /// <summary>결과 하나 + 확인 기록 → 지금 보여 줄 상태.</summary>
    internal struct EffectiveReview
    {
        public ReviewState State;
        /// <summary>OK 유지인데 PNG가 확인 때와 다름 (레이아웃 · 힌트는 같음)</summary>
        public bool ContentChanged;
        /// <summary>레이아웃이 바뀌어 미확인이 된 경우 지난 상태 (ok · problem), 아니면 null</summary>
        public string PreviousStatus;
        /// <summary>파일에 있는 기록 (없으면 null)</summary>
        public ReviewEntry Entry;
        public string Fingerprint;
    }
}
