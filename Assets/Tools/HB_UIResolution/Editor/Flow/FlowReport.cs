using System;
using System.Collections.Generic;
using HB.UIResolution.Flow;

namespace HB.UIResolution.Editor.Flow
{
    /// <summary>플로우 한 번의 결과. 결과 폴더의 <c>result.json</c>으로 그대로 저장한다.</summary>
    [Serializable]
    internal sealed class FlowReport
    {
        internal const string Passed = "passed";
        internal const string Failed = "failed";
        /// <summary>줄이 실패한 것이 아니라 도중에 멈춤 (Play 종료 · 일시정지 · 취소).</summary>
        internal const string Aborted = "aborted";

        public int schemaVersion = 1;
        public string flow;
        public string status;
        /// <summary>실패 · 멈춘 이유. 성공이면 빈 글.</summary>
        public string message;
        public string startedAtUtc;
        public float seconds;
        public string unityVersion;
        public int width;
        public int height;
        public FlowStepResult[] steps;
        public List<FlowShot> shots = new List<FlowShot>();
        /// <summary>도는 동안 콘솔에 난 오류 수. <see cref="errors"/>에는 앞의 일부만 있다.</summary>
        public int errorCount;
        public List<FlowLogEntry> errors = new List<FlowLogEntry>();
        public List<string> restoreWarnings = new List<string>();
    }

    [Serializable]
    internal sealed class FlowShot
    {
        public int line;
        public string name;
        /// <summary>결과 폴더 안 파일 이름.</summary>
        public string file;
        /// <summary>플로우의 <c>|</c> 뒤에 적은 봐줄 것.</summary>
        public string ask;
        public Hint[] hints;
    }
}
