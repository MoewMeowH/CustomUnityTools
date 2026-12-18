using System;
using System.Collections.Generic;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>
    /// 찍을 화면(프리셋) · 전환 쌍 · 언어별 선택 · 무시 규칙 · 대기 시간. 프로젝트 Assets 아래에 두고 git에 커밋한다.
    /// CanvasScaler가 Scale With Screen Size · Match 0(폭 기준)이면 캔버스 폭이 늘 기준 폭이라 캔버스 높이(= 기준 폭 × 높이 ÷ 폭)가 프리셋을 가르는 값이다.
    /// </summary>
    [CreateAssetMenu(menuName = "HB/UI Resolution Profile", fileName = "UIResolutionProfile")]
    public sealed class UIResolutionProfile : ScriptableObject
    {
        [Serializable]
        public sealed class Preset
        {
            [Tooltip("결과 · 이어 하기 키. 바꾸면 이전 결과와 다른 화면으로 본다.")]
            public string id;
            [Tooltip("Device Simulator: 프로젝트 안 .device 에셋. 비우면 Game 뷰 전용(폭 · 높이 사용).")]
            public UnityEngine.Object device;
            [Tooltip("Device Simulator: 기기 안 화면 번호 (폴더블 커버 0 · 안쪽 1 등).")]
            public int screenIndex;
            [Tooltip("Game 뷰: 픽셀 폭 · 높이 (세로).")]
            public int width;
            public int height;
        }

        [Serializable]
        public sealed class Transition
        {
            public string id;
            [Tooltip("UI를 여는 화면")]
            public string fromPresetId;
            [Tooltip("UI를 연 채로 바꿀 화면")]
            public string toPresetId;
        }

        [Serializable]
        public sealed class LocalePlan
        {
            [Tooltip("훅의 언어 id. 비우면 언어를 바꾸지 않는다.")]
            public string localeId;
            public List<string> presetIds = new List<string>();
            public List<string> transitionIds = new List<string>();
        }

        [Serializable]
        public sealed class IgnoreRule
        {
            public string targetId;
            [Tooltip("요소 키 (결과 JSON의 elementKey). 비우면 이 UI의 같은 종류 힌트 전부.")]
            public string elementKey;
            [Tooltip("off_screen · safe_area · tmp_overflow · tmp_truncated · tmp_min_autosize · resize_diff")]
            public string hintType;
            public string reason;
        }

        [Serializable]
        public sealed class TargetNote
        {
            public string targetId;
            [Tooltip("채울 데이터 메모 (훅의 DataMemo보다 우선)")]
            public string dataMemo;
        }

        public List<Preset> presets = new List<Preset>();
        public List<Transition> transitions = new List<Transition>();
        public List<LocalePlan> localePlans = new List<LocalePlan>();
        [Tooltip("Game 뷰 비율 훑기용 크기 (세로). Game 뷰 드라이버에서만 쓰고 safe area는 '모름'.")]
        public List<Vector2Int> ratioSweepSizes = new List<Vector2Int>();
        public List<IgnoreRule> ignoreRules = new List<IgnoreRule>();
        public List<TargetNote> targetNotes = new List<TargetNote>();
        [Tooltip("비우면 훅의 모든 대상")]
        public List<string> targetIds = new List<string>();

        [Tooltip("레이아웃 JSON · 실행 기록 폴더 (프로젝트 루트 기준). 실행마다 하위 폴더가 생긴다.")]
        public string resultFolder = "UIResolutionResults";
        [Tooltip("확인 상태(OK · 문제 · 메모) 폴더 (프로젝트 루트 기준). UI마다 JSON 하나 — git에 커밋한다.")]
        public string reviewFolder = "UIResolutionReview";
        [Min(1)] public int settleFrames = 2;
        [Min(1)] public float displayTimeoutSeconds = 10f;
        [Min(1)] public float readyTimeoutSeconds = 10f;
        [Min(1)] public float frameStallSeconds = 15f;
        [Min(1)] public int maxPendingWrites = 1;
        [Tooltip("저장이 이 시간(초) 동안 진척이 없으면 실행을 멈춘다 (공유 폴더 끊김 등)")]
        [Min(5)] public float writeStallSeconds = 120f;
        [Min(0)] public int writeRetries = 2;

        public Preset FindPreset(string id) => presets.Find(p => p.id == id);
        public Transition FindTransition(string id) => transitions.Find(t => t.id == id);
    }
}
