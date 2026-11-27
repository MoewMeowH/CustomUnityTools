using System.Collections.Generic;
using HB.UIResolution.Editor;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 훅 예시 — 실제 프로젝트에서는 TryOpen에서 UI 매니저(예: EUIID → UITable Open)를 부르고, ResetToBaseState에서 ReleaseAll 계열을 부른다.
/// 이 예시는 코드로 캔버스를 만들어 열고 닫는다. 프로젝트 Editor 폴더(Assembly-CSharp-Editor)에 둔다.
/// </summary>
public sealed class ExampleUIResolutionHook : IUIResolutionHook
{
    private static readonly List<GameObject> s_Open = new List<GameObject>();

    public string DisplayName => "예시 훅";

    public IReadOnlyList<UiTarget> GetTargets() => new[]
    {
        new UiTarget("Example.TopBar", "위 막대 (safe area를 열 때 한 번만 적용)"),
        new UiTarget("Example.LongText", "긴 글 (말줄임)"),
        new UiTarget("Example.Popup", "팝업 위 팝업", new[] { "Example.TopBar", "Example.Popup" }),
        new UiTarget("Example.Mail", "우편함", dataMemo: "우편 3개 이상, 첨부 포함"),
        new UiTarget("Example.Scroll", "스크롤 목록 (뷰포트 밖 항목은 힌트에서 빠진다)"),
    };

    public UiOpenResult TryOpen(UiTarget target)
    {
        if (target.Id == "Example.Mail")
            return UiOpenResult.NoData("우편이 없다");

        var roots = new List<RectTransform>();
        IReadOnlyList<string> chain = target.OpenChain.Count > 0 ? target.OpenChain : new[] { target.Id };
        foreach (string id in chain)
            roots.Add(Build(id));
        return UiOpenResult.Opened(roots);
    }

    public void Close(UiTarget target, object handle) => ResetToBaseState();

    public bool ResetToBaseState()
    {
        foreach (GameObject go in s_Open)
        {
            if (go != null)
                Object.Destroy(go);
        }
        s_Open.Clear();
        return true;
    }

    public void CollectOpenRoots(List<RectTransform> buffer)
    {
        foreach (GameObject go in s_Open)
        {
            if (go != null)
                buffer.Add((RectTransform)go.transform);
        }
    }

    private static RectTransform Build(string id)
    {
        var canvasGo = new GameObject(id, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        s_Open.Add(canvasGo);
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = s_Open.Count;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(720, 1280);
        scaler.matchWidthOrHeight = 0f;

        RectTransform safe = Child(canvasGo.transform, "Safe");
        ApplySafeAreaOnce(safe);

        switch (id)
        {
            case "Example.TopBar":
            {
                RectTransform bar = Child(safe, "Bar");
                bar.anchorMin = new Vector2(0, 1);
                bar.anchorMax = new Vector2(1, 1);
                bar.pivot = new Vector2(0.5f, 1);
                bar.sizeDelta = new Vector2(0, 96);
                bar.gameObject.AddComponent<Image>().color = new Color(0.8f, 0.1f, 0.1f);
                RectTransform button = Child(bar, "Close");
                button.anchorMin = button.anchorMax = new Vector2(1, 1);
                button.pivot = new Vector2(1, 1);
                button.sizeDelta = new Vector2(96, 96);
                button.gameObject.AddComponent<Image>().color = Color.white;
                button.gameObject.AddComponent<Button>();
                break;
            }
            case "Example.LongText":
            {
                RectTransform box = Child(safe, "Text");
                box.sizeDelta = new Vector2(300, 60);
                var tmp = box.gameObject.AddComponent<TextMeshProUGUI>();
                tmp.text = "This sentence is too long for the small box";
                tmp.overflowMode = TextOverflowModes.Ellipsis;
                tmp.textWrappingMode = TextWrappingModes.NoWrap;
                tmp.fontSize = 36;
                break;
            }
            case "Example.Scroll":
            {
                RectTransform viewport = Child(safe, "Viewport");
                viewport.sizeDelta = new Vector2(600, 400);
                viewport.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, 0.5f);
                viewport.gameObject.AddComponent<RectMask2D>();
                for (int i = 0; i < 20; i++)
                {
                    RectTransform row = Child(viewport, "Row");
                    row.sizeDelta = new Vector2(560, 90);
                    row.anchoredPosition = new Vector2(0, 155 - i * 100);
                    row.gameObject.AddComponent<Image>().color = new Color(0.2f, 0.6f, 0.2f);
                }
                break;
            }
            default:
            {
                RectTransform panel = Child(safe, "Panel");
                panel.sizeDelta = new Vector2(640, 1100);
                panel.gameObject.AddComponent<Image>().color = new Color(0.1f, 0.1f, 0.3f, 0.9f);
                break;
            }
        }
        return (RectTransform)canvasGo.transform;
    }

    // 회사 코드처럼 열 때 한 번만 Screen.safeArea를 읽는다 (열린 채 화면이 바뀌면 그대로 남는다).
    private static void ApplySafeAreaOnce(RectTransform rt)
    {
        Rect sa = Screen.safeArea;
        rt.anchorMin = new Vector2(sa.xMin / Screen.width, sa.yMin / Screen.height);
        rt.anchorMax = new Vector2(sa.xMax / Screen.width, sa.yMax / Screen.height);
        rt.offsetMin = rt.offsetMax = Vector2.zero;
    }

    private static RectTransform Child(Transform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }
}
