using System.Collections.Generic;
using UnityEngine;

/// <summary>Tells whether a screen point is over a visible panel, from the panel rectangles and not from raycasts.</summary>
public static class UiPanelBounds
{
    /// <summary>
    /// <paramref name="margin"/> is in canvas units and also covers the gaps between neighbouring panels. Missing and
    /// inactive panels are ignored.
    /// </summary>
    public static bool ContainsAny(IReadOnlyList<RectTransform> panels, Vector2 screenPoint, Camera camera, float margin)
    {
        for (int index = 0; index < panels.Count; index++)
        {
            RectTransform panel = panels[index];
            if (panel == null || !panel.gameObject.activeInHierarchy ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(panel, screenPoint, camera, out Vector2 local))
            {
                continue;
            }

            Rect rect = panel.rect;
            if (local.x >= rect.xMin - margin && local.x <= rect.xMax + margin &&
                local.y >= rect.yMin - margin && local.y <= rect.yMax + margin)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The camera that converts screen points for a UI element; null for an overlay canvas.</summary>
    public static Camera ResolveCamera(Component element)
    {
        Canvas canvas = element != null ? element.GetComponentInParent<Canvas>() : null;
        if (canvas == null) return null;
        canvas = canvas.rootCanvas;
        return canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
    }
}
