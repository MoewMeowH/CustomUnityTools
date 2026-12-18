using System;
using System.Collections.Generic;
using UnityEngine;

namespace HB.UIResolution.Editor
{
    /// <summary>찍을 UI 하나. 팝업 위 팝업이면 <see cref="OpenChain"/>에 여는 순서대로 적는다.</summary>
    public sealed class UiTarget
    {
        /// <summary>결과 · 무시 규칙 · 이어 하기의 키. 실행마다 같아야 한다 (예: UI ID enum 이름).</summary>
        public string Id { get; }
        public string DisplayName { get; }
        /// <summary>여는 순서 (프로젝트 훅이 해석한다). 비어 있으면 <see cref="Id"/> 하나.</summary>
        public IReadOnlyList<string> OpenChain { get; }
        /// <summary>테스트 계정에 채워 둘 데이터 메모 (예: "우편 3개 이상, 첨부 포함"). 결과에 그대로 남는다.</summary>
        public string DataMemo { get; }

        public UiTarget(string id, string displayName = null, IReadOnlyList<string> openChain = null, string dataMemo = null)
        {
            if (string.IsNullOrEmpty(id))
                throw new ArgumentException("id가 비었다.", nameof(id));
            Id = id;
            DisplayName = string.IsNullOrEmpty(displayName) ? id : displayName;
            OpenChain = openChain ?? Array.Empty<string>();
            DataMemo = dataMemo ?? string.Empty;
        }
    }

    public enum UiOpenStatus
    {
        Opened,
        /// <summary>열렸지만 계정에 데이터가 없어 빈 화면이다 — 캡처하지 않고 "데이터 없음"으로 기록한다.</summary>
        NoData,
        Failed,
    }

    public readonly struct UiOpenResult
    {
        public UiOpenStatus Status { get; }
        /// <summary>검사할 UI 루트들 (레이아웃 JSON · 힌트 대상). 비면 씬의 모든 활성 Canvas를 본다.</summary>
        public IReadOnlyList<RectTransform> Roots { get; }
        /// <summary>훅이 Close · IsReady에서 다시 받을 값 (아무 객체나).</summary>
        public object Handle { get; }
        public string Message { get; }

        public UiOpenResult(UiOpenStatus status, IReadOnlyList<RectTransform> roots = null, object handle = null, string message = null)
        {
            Status = status;
            Roots = roots ?? Array.Empty<RectTransform>();
            Handle = handle;
            Message = message ?? string.Empty;
        }

        public static UiOpenResult Opened(IReadOnlyList<RectTransform> roots, object handle = null) => new UiOpenResult(UiOpenStatus.Opened, roots, handle);
        public static UiOpenResult NoData(string message = null) => new UiOpenResult(UiOpenStatus.NoData, null, null, message);
        public static UiOpenResult Failed(string message) => new UiOpenResult(UiOpenStatus.Failed, null, null, message);
    }

    /// <summary>
    /// 프로젝트가 Editor 폴더(Assembly-CSharp-Editor)에 구현하는 훅. 패키지는 프로젝트 UI 타입을 모른다.
    /// 모든 메서드는 Play 모드 메인 스레드에서 불린다. 구현이 여럿이면 창에서 고른다.
    /// <para>필수: <see cref="GetTargets"/> · <see cref="TryOpen"/> · <see cref="Close"/> · <see cref="ResetToBaseState"/>.
    /// 나머지는 기본 구현이 있다.</para>
    /// </summary>
    public interface IUIResolutionHook
    {
        string DisplayName { get; }

        IReadOnlyList<UiTarget> GetTargets();

        /// <summary>UI를 연다 (동기). 예외도 실패로 처리한다.</summary>
        UiOpenResult TryOpen(UiTarget target);

        void Close(UiTarget target, object handle);

        /// <summary>
        /// 열린 UI · 팝업을 모두 닫고 기본 화면으로 되돌린다 (예: UI 매니저의 모두 닫기). 실패 뒤 다음 항목이 오염되지 않게 부른다.
        /// false를 돌려주거나 예외가 나면 실행을 멈춘다.
        /// </summary>
        bool ResetToBaseState();

        /// <summary>오픈 연출 · 늦은 로딩이 끝났는가. 프레임마다 불린다. 기본 = 바로 준비됨.</summary>
        bool IsReady(UiTarget target, object handle, double elapsedSeconds) => true;

        /// <summary>서버 세션 등이 살아 있는가. 항목마다 열기 전에 불린다. false면 실행을 멈춘다.</summary>
        bool IsSessionHealthy(out string reason)
        {
            reason = null;
            return true;
        }

        /// <summary>찍을 수 있는 언어 id 목록. 비면 언어를 바꾸지 않는다.</summary>
        IReadOnlyList<string> GetLocales() => Array.Empty<string>();

        string GetCurrentLocale() => string.Empty;

        bool TrySetLocale(string localeId, out string error)
        {
            error = null;
            return true;
        }

        /// <summary>요소의 안정 키 (예: 목록 항목의 데이터 id). null이면 계층 경로를 쓴다.</summary>
        string ResolveElementKey(RectTransform element, UiTarget target) => null;

        /// <summary><see cref="ResetToBaseState"/> 뒤에도 남아 있으면 안 되는 UI 루트를 채운다 (남아 있으면 실행을 멈춘다).</summary>
        void CollectOpenRoots(List<RectTransform> buffer) { }
    }

    /// <summary>"시작 상태 만들기" 훅 자리 (전용 씬 · 무인 실행용). 2a는 부르지 않는다.</summary>
    public interface IUIResolutionStartStateHook
    {
        bool TryPrepareStartState(out string error);
    }

    /// <summary>Game 뷰 드라이버에서 프로젝트 SafeArea 래퍼에 값을 넣는 자리. 2a는 부르지 않는다 (Game 뷰 safe area는 '모름').</summary>
    public interface IUIResolutionSafeAreaHook
    {
        void ApplySimulatedSafeArea(Rect safeArea);
        void ClearSimulatedSafeArea();
    }
}
