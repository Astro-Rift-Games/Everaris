#if UNITY_EDITOR || DEVELOPMENT_BUILD
using TMPro;
using UnityEngine;

/// <summary>
/// Lightweight helper that creates and updates crisp floating world-space TextMeshPro labels
/// for Gun-Range QA pedestals, wing banners, training dummies, and enemy choreographies.
/// </summary>
public static class GunRangeWorldLabel
{
    public const string DefaultSortingLayer = "VFX";
    public const int DefaultSortingOrder = 500;

    public static TMP_Text Create(
        Transform parent,
        string objectName,
        Vector3 localPosition,
        string initialText,
        TMP_FontAsset font = null,
        float fontSize = 3.0f,
        Color? color = null,
        float maxWidth = 8f)
    {
        if (parent == null)
        {
            return null;
        }

        Transform existing = parent.Find(objectName);
        GameObject go = existing != null ? existing.gameObject : new GameObject(objectName);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPosition;

        TextMeshPro tmp = go.GetComponent<TextMeshPro>();
        if (tmp == null)
        {
            tmp = go.AddComponent<TextMeshPro>();
        }

        if (font != null)
        {
            tmp.font = font;
        }

        tmp.text = initialText ?? string.Empty;
        tmp.fontSize = fontSize;
        tmp.color = color ?? Color.white;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.textWrappingMode = TextWrappingModes.Normal;
        tmp.overflowMode = TextOverflowModes.Overflow;
        tmp.rectTransform.sizeDelta = new Vector2(maxWidth, 3f);

        MeshRenderer renderer = go.GetComponent<MeshRenderer>();
        if (renderer != null)
        {
            renderer.sortingLayerName = DefaultSortingLayer;
            renderer.sortingOrder = DefaultSortingOrder;
        }

        return tmp;
    }

    public static void SetText(TMP_Text label, string text)
    {
        if (label != null && label.text != text)
        {
            label.text = text;
        }
    }
}
#endif
