using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>플로우 예시용 상점. 빈 씬의 오브젝트에 붙이고 Play한 뒤 shop_buy.qaflow를 돌린다.</summary>
public sealed class ExampleFlowShop : MonoBehaviour
{
    private int m_Gold = 1000;
    private Text m_GoldText;
    private GameObject m_Popup;

    private void Start()
    {
        if (EventSystem.current == null)
            new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));

        var canvas = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvas.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1080, 2340);

        Transform lobby = Box("Lobby", canvas.transform, 0f, 0f, 1f, 1f, new Color(0.16f, 0.2f, 0.28f)).transform;
        m_GoldText = Label("GoldText", lobby, 0.55f, 0.92f, 0.95f, 0.97f, "1000");
        Button("ShopButton", lobby, 0.3f, 0.08f, 0.7f, 0.15f, "상점", () => m_Popup.SetActive(true));

        m_Popup = Box("ShopPopup", canvas.transform, 0.08f, 0.25f, 0.92f, 0.75f, new Color(0.93f, 0.9f, 0.82f));
        Label("ItemName", m_Popup.transform, 0.1f, 0.6f, 0.9f, 0.8f, "불꽃의 검 100골드").color = Color.black;
        Button("BuyButton", m_Popup.transform, 0.1f, 0.1f, 0.45f, 0.25f, "사기", Buy);
        Button("CloseButton", m_Popup.transform, 0.55f, 0.1f, 0.9f, 0.25f, "닫기", () => m_Popup.SetActive(false));
        m_Popup.SetActive(false);
    }

    private void Buy()
    {
        m_Gold -= 100;
        m_GoldText.text = m_Gold.ToString();
    }

    private static GameObject Box(string name, Transform parent, float xMin, float yMin, float xMax, float yMax, Color color)
    {
        var go = new GameObject(name, typeof(Image));
        go.GetComponent<Image>().color = color;
        Place(go, parent, xMin, yMin, xMax, yMax);
        return go;
    }

    private static Text Label(string name, Transform parent, float xMin, float yMin, float xMax, float yMax, string value)
    {
        var go = new GameObject(name, typeof(Text));
        Place(go, parent, xMin, yMin, xMax, yMax);
        var text = go.GetComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = 56;
        text.alignment = TextAnchor.MiddleCenter;
        text.raycastTarget = false;
        text.text = value;
        return text;
    }

    private static void Button(string name, Transform parent, float xMin, float yMin, float xMax, float yMax, string label, UnityAction onClick)
    {
        GameObject go = Box(name, parent, xMin, yMin, xMax, yMax, new Color(0.24f, 0.5f, 0.86f));
        go.AddComponent<Button>().onClick.AddListener(onClick);
        Label("Label", go.transform, 0f, 0f, 1f, 1f, label);
    }

    private static void Place(GameObject go, Transform parent, float xMin, float yMin, float xMax, float yMax)
    {
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(xMin, yMin);
        rt.anchorMax = new Vector2(xMax, yMax);
        rt.offsetMin = rt.offsetMax = Vector2.zero;
    }
}
