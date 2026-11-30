#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

/// <summary>
/// Level Design authoring utilities for assigning elevation cotas (Z-1, Z0, Z+1) to map surfaces
/// and validating scene elevation invariants (Doc 24 §2, §10, TASK-352).
/// </summary>
public static class ElevationAuthoringUtility
{
    [MenuItem("Grimhold/Elevation/Tag Selected As Z+1 (Upper)")]
    private static void TagSelectedUpper() => TagSelected(ElevationBand.Upper, false);

    [MenuItem("Grimhold/Elevation/Tag Selected As Z0 (Base)")]
    private static void TagSelectedBase() => TagSelected(ElevationBand.Base, false);

    [MenuItem("Grimhold/Elevation/Tag Selected As Z-1 (Lower)")]
    private static void TagSelectedLower() => TagSelected(ElevationBand.Lower, false);

    [MenuItem("Grimhold/Elevation/Tag Selected As Full-Height Wall (All Bands)")]
    private static void TagSelectedAllBands() => TagSelected(ElevationBand.Base, true);

    private static void TagSelected(ElevationBand band, bool spansAllBands)
    {
        GameObject[] selected = Selection.gameObjects;
        if (selected == null || selected.Length == 0)
        {
            Debug.LogWarning("[ElevationAuthoring] Select one or more GameObjects with Tilemap/Collider2D components.");
            return;
        }

        foreach (GameObject go in selected)
        {
            ElevationSurfaceCollider surface = go.GetComponent<ElevationSurfaceCollider>();
            if (surface == null)
            {
                surface = Undo.AddComponent<ElevationSurfaceCollider>(go);
            }

            Undo.RecordObject(surface, "Assign Elevation Band");
            surface.Configure(0, band, spansAllBands);
            EditorUtility.SetDirty(surface);
        }

        Debug.Log($"[ElevationAuthoring] Tagged {selected.Length} object(s) as {(spansAllBands ? "AllBands" : band.ToString())}.");
    }
}
#endif
