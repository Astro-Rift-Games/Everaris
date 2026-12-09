using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Compact runtime overlay presented when interacting with a Town service NPC that also hosts
/// a narrative mission chain, allowing the player to choose between the NPC's service panel
/// and the narrative mission dialogue (US-100).
/// </summary>
[DisallowMultipleComponent]
public sealed class TownNpcInteractionChoiceView : MonoBehaviour
{
    private const int OverlaySortingOrder = 106;

    private GameObject _root;
    private TMP_Text _headerText;
    private TMP_Text _subtitleText;
    private Button _serviceButton;
    private TMP_Text _serviceButtonLabel;
    private Button _missionButton;
    private TMP_Text _missionButtonLabel;
    private Button _cancelButton;

    public bool IsOpen => _root != null && _root.activeSelf;

    public event Action ServiceChosen;
    public event Action MissionChosen;
    public event Action CancelRequested;

    public static TownNpcInteractionChoiceView Create(Transform parent)
    {
        var host = new GameObject("TownNpcInteractionChoiceUI");
        if (parent != null)
        {
            host.transform.SetParent(parent, false);
        }

        var canvas = host.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = OverlaySortingOrder;
        var scaler = host.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        host.AddComponent<GraphicRaycaster>();

        var view = host.AddComponent<TownNpcInteractionChoiceView>();
        view.BuildUi(host.transform);
        view.Close();
        return view;
    }

    public void Open(string npcName, string serviceLabel, string missionLabel, NarrativeChainStatus chainStatus)
    {
        if (_root == null) return;

        _headerText.text = string.IsNullOrWhiteSpace(npcName) ? "NPC" : npcName;
        string stateBadge = FormatStateBadge(chainStatus);
        string placeholderTag = chainStatus.Chain != null && chainStatus.Chain.IsPlaceholder
            ? " <color=#FFD166>[PLACEHOLDER]</color>"
            : string.Empty;

        _subtitleText.text = string.IsNullOrEmpty(stateBadge)
            ? "¿Qué deseas hacer?"
            : $"Cadena narrativa{placeholderTag}: {stateBadge}";

        _serviceButtonLabel.text = string.IsNullOrWhiteSpace(serviceLabel) ? "Abrir servicio" : serviceLabel;
        string missionText = string.IsNullOrWhiteSpace(missionLabel) ? "Hablar (Misión)" : missionLabel;
        _missionButtonLabel.text = string.IsNullOrEmpty(stateBadge)
            ? missionText
            : $"{missionText} ({stateBadge})";

        _root.SetActive(true);
    }

    public void Close()
    {
        if (_root != null)
        {
            _root.SetActive(false);
        }
    }

    private static string FormatStateBadge(NarrativeChainStatus status)
    {
        if (status.Chain == null) return string.Empty;
        return status.State switch
        {
            NarrativeChainState.SinIniciar => "Nueva misión",
            NarrativeChainState.SiguientePasoDisponible => $"Siguiente paso ({status.CurrentStepIndex + 1}/{status.TotalSteps})",
            NarrativeChainState.MisionActiva => $"En curso ({status.CurrentStepIndex + 1}/{status.TotalSteps})",
            NarrativeChainState.ListaParaReclamar => "¡Entregar misión!",
            NarrativeChainState.Completada => "Cadena completada",
            _ => string.Empty
        };
    }

    private void BuildUi(Transform canvasTransform)
    {
        var backdrop = CreatePanel("Backdrop", canvasTransform, new Color(0f, 0f, 0f, 0.45f));
        StretchFull(backdrop.GetComponent<RectTransform>());
        _root = backdrop;

        var card = CreatePanel("ChoiceCard", backdrop.transform, new Color(0.11f, 0.12f, 0.16f, 0.96f));
        var cardRect = card.GetComponent<RectTransform>();
        cardRect.anchorMin = new Vector2(0.5f, 0.5f);
        cardRect.anchorMax = new Vector2(0.5f, 0.5f);
        cardRect.pivot = new Vector2(0.5f, 0.5f);
        cardRect.sizeDelta = new Vector2(460f, 290f);

        var outline = card.AddComponent<Outline>();
        outline.effectColor = new Color(0.68f, 0.56f, 0.34f, 0.9f);
        outline.effectDistance = new Vector2(2f, -2f);

        var layout = card.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(24, 24, 22, 22);
        layout.spacing = 12f;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = false;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        _headerText = CreateText("Header", card.transform, 24, FontStyles.Bold, new Color(0.95f, 0.89f, 0.74f, 1f), 34f);
        _subtitleText = CreateText("Subtitle", card.transform, 16, FontStyles.Normal, new Color(0.78f, 0.80f, 0.86f, 1f), 26f);

        (_serviceButton, _serviceButtonLabel) = CreateButton("ServiceButton", card.transform, new Color(0.20f, 0.31f, 0.44f, 1f), 48f);
        _serviceButton.onClick.AddListener(() => ServiceChosen?.Invoke());

        (_missionButton, _missionButtonLabel) = CreateButton("MissionButton", card.transform, new Color(0.36f, 0.27f, 0.14f, 1f), 48f);
        _missionButton.onClick.AddListener(() => MissionChosen?.Invoke());

        TMP_Text cancelLabel;
        (_cancelButton, cancelLabel) = CreateButton("CancelButton", card.transform, new Color(0.24f, 0.24f, 0.28f, 1f), 40f);
        cancelLabel.text = "Cerrar";
        _cancelButton.onClick.AddListener(() => CancelRequested?.Invoke());
    }

    internal static GameObject CreatePanel(string name, Transform parent, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        go.GetComponent<Image>().color = color;
        return go;
    }

    internal static void StretchFull(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    internal static TMP_Text CreateText(string name, Transform parent, float fontSize, FontStyles style, Color color, float preferredHeight)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        var txt = go.GetComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null)
        {
            txt.font = TMP_Settings.defaultFontAsset;
        }
        txt.fontSize = fontSize;
        txt.fontStyle = style;
        txt.color = color;
        txt.alignment = TextAlignmentOptions.Center;
        txt.textWrappingMode = TextWrappingModes.Normal;
        go.GetComponent<LayoutElement>().preferredHeight = preferredHeight;
        return txt;
    }

    internal static (Button button, TMP_Text label) CreateButton(string name, Transform parent, Color bgColor, float height)
    {
        var go = CreatePanel(name, parent, bgColor);
        var layoutElem = go.AddComponent<LayoutElement>();
        layoutElem.preferredHeight = height;

        var button = go.AddComponent<Button>();
        var colors = button.colors;
        colors.normalColor = bgColor;
        colors.highlightedColor = bgColor * 1.18f;
        colors.pressedColor = bgColor * 0.85f;
        colors.disabledColor = new Color(bgColor.r * 0.5f, bgColor.g * 0.5f, bgColor.b * 0.5f, 0.65f);
        button.colors = colors;

        var textGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
        textGo.transform.SetParent(go.transform, false);
        StretchFull(textGo.GetComponent<RectTransform>());
        var label = textGo.GetComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null)
        {
            label.font = TMP_Settings.defaultFontAsset;
        }
        label.fontSize = 17f;
        label.fontStyle = FontStyles.Bold;
        label.color = Color.white;
        label.alignment = TextAlignmentOptions.Center;
        label.textWrappingMode = TextWrappingModes.Normal;
        return (button, label);
    }
}
