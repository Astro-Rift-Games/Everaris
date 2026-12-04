#if UNITY_EDITOR
using System.Collections.Generic;
using ProjectGrimhold.Gameplay.Visibility;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Level Design authoring utilities for assigning elevation cotas (Z-1, Z0, Z+1) to map surfaces
/// and validating scene elevation invariants (Doc 24 §2, §10, CA-10, TASK-351/352).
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

    [MenuItem("Grimhold/Elevation/Validate Scene Elevation Setup")]
    public static void ValidateSceneElevationSetupMenu()
    {
        int errorCount = ValidateActiveSceneElevationSetup(out List<string> errors, out List<string> warnings);
        for (int i = 0; i < warnings.Count; i++)
        {
            Debug.LogWarning($"[ElevationValidator] {warnings[i]}");
        }
        for (int i = 0; i < errors.Count; i++)
        {
            Debug.LogError($"[ElevationValidator] {errors[i]}");
        }

        if (errorCount == 0)
        {
            Debug.Log($"[ElevationValidator] Scene elevation validation PASSED (0 errors, {warnings.Count} warning(s)).");
        }
        else
        {
            Debug.LogError($"[ElevationValidator] Scene elevation validation FAILED with {errorCount} error(s) and {warnings.Count} warning(s).");
        }
    }

    /// <summary>
    /// Validates Doc 24 §10 (CA-10) level design invariants on the currently loaded scene(s).
    /// Returns the number of blocking errors found.
    /// </summary>
    public static int ValidateActiveSceneElevationSetup(out List<string> errors, out List<string> warnings)
    {
        errors = new List<string>();
        warnings = new List<string>();

        var sanctuaries = Object.FindObjectsByType<ExtractionSanctuary>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);

        // 1. Validate StructuralStairZones (|ΔZ| == 1 and non-degenerate anchors)
        var stairs = Object.FindObjectsByType<StructuralStairZone>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < stairs.Length; i++)
        {
            StructuralStairZone stair = stairs[i];
            int span = (int)stair.UpperBand - (int)stair.LowerBand;
            if (span != 1)
            {
                errors.Add($"StructuralStairZone '{stair.name}' connects {stair.LowerBand} -> {stair.UpperBand} (span={span}); Doc 24 §3 requires exactly +1 cota.");
            }
            if ((stair.UpperAnchorWorld - stair.LowerAnchorWorld).sqrMagnitude < 0.04f)
            {
                errors.Add($"StructuralStairZone '{stair.name}' has degenerate LowerAnchor/UpperAnchor.");
            }
        }

        // 2. Validate NetworkBreakableFloors (valid drop span 1..2, receptor present, never drops into ExtractionSanctuary)
        var floors = Object.FindObjectsByType<NetworkBreakableFloor>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < floors.Length; i++)
        {
            NetworkBreakableFloor bf = floors[i];
            if (!ElevationMath.IsValidDropSpan(bf.UpperBand, bf.LowerBand))
            {
                errors.Add($"NetworkBreakableFloor '{bf.name}' has invalid drop span {bf.UpperBand} -> {bf.LowerBand} (must be 1 or 2 cotas downward).");
            }

            Vector2 receptorPos = bf.ReceptorPosition;
            for (int s = 0; s < sanctuaries.Length; s++)
            {
                ExtractionSanctuary sanctuary = sanctuaries[s];
                if (sanctuary == null) continue;
                Collider2D sanctuaryCol = sanctuary.GetComponentInChildren<Collider2D>();
                if (sanctuaryCol != null && sanctuaryCol.OverlapPoint(receptorPos))
                {
                    errors.Add($"NetworkBreakableFloor '{bf.name}' receptor at {receptorPos} overlaps ExtractionSanctuary '{sanctuary.name}' (violates Doc 24 §10 / CA-10).");
                }
            }

            if (bf.GetComponentInChildren<ElevationReceptorMarker>() == null)
            {
                warnings.Add($"NetworkBreakableFloor '{bf.name}' has no child ElevationReceptorMarker; verify its serialized receptor reference.");
            }
        }

        // 3. Validate NetworkDeployableConnections (span 1..2)
        var connections = Object.FindObjectsByType<NetworkDeployableConnection>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < connections.Length; i++)
        {
            NetworkDeployableConnection conn = connections[i];
            if (!ElevationMath.IsValidDropSpan(conn.UpperBand, conn.LowerBand))
            {
                errors.Add($"NetworkDeployableConnection '{conn.name}' has invalid band span {conn.UpperBand} -> {conn.LowerBand} (must be 1 or 2).");
            }
        }

        // 4. Validate DynamicOcclusionSectors (must be Base or Upper and have assigned renderers)
        var sectors = Object.FindObjectsByType<DynamicOcclusionSector>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < sectors.Length; i++)
        {
            DynamicOcclusionSector sector = sectors[i];
            if (sector.SectorBand == ElevationBand.Lower)
            {
                errors.Add($"DynamicOcclusionSector '{sector.name}' is set to Lower (Z-1); only Base or Upper geometry can occlude a lower level.");
            }
            var so = new SerializedObject(sector);
            SerializedProperty renderersProp = so.FindProperty("_sectorRenderers");
            if (renderersProp == null || renderersProp.arraySize == 0)
            {
                warnings.Add($"DynamicOcclusionSector '{sector.name}' has no renderers assigned in _sectorRenderers.");
            }
        }

        // 5. Validate ElevationDropEdgeZones (non-breakable open ledges, Doc 24 §3, TASK-354)
        var dropEdges = Object.FindObjectsByType<ElevationDropEdgeZone>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < dropEdges.Length; i++)
        {
            ElevationDropEdgeZone edge = dropEdges[i];
            if (!edge.HasValidDropSpan)
            {
                errors.Add($"ElevationDropEdgeZone '{edge.name}' has invalid drop span {edge.SourceBand} -> {edge.TargetBand} (must be 1 or 2 cotas downward).");
            }
            if (edge.Receptor == null)
            {
                errors.Add($"ElevationDropEdgeZone '{edge.name}' has no ElevationReceptorMarker assigned.");
            }
            else
            {
                Vector2 receptorPos = edge.ReceptorPosition;
                for (int s = 0; s < sanctuaries.Length; s++)
                {
                    ExtractionSanctuary sanctuary = sanctuaries[s];
                    if (sanctuary == null) continue;
                    Collider2D sanctuaryCol = sanctuary.GetComponentInChildren<Collider2D>();
                    if (sanctuaryCol != null && sanctuaryCol.OverlapPoint(receptorPos))
                    {
                        errors.Add($"ElevationDropEdgeZone '{edge.name}' receptor at {receptorPos} overlaps ExtractionSanctuary '{sanctuary.name}' (violates Doc 24 §10 / CA-10).");
                    }
                }
            }
        }

        // 6. Warn on untagged WorldCollision/Obstacles colliders overlapping non-Base elevation geometry (TASK-352)
        var nonBaseBounds = new List<Bounds>();
        var surfaceTags = Object.FindObjectsByType<ElevationSurfaceCollider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < surfaceTags.Length; i++)
        {
            ElevationSurfaceCollider surface = surfaceTags[i];
            if (surface == null || surface.SpansAllBands || surface.Band == ElevationBand.Base) continue;
            Collider2D[] surfaceCols = surface.GetComponentsInChildren<Collider2D>(false);
            for (int c = 0; c < surfaceCols.Length; c++)
            {
                if (surfaceCols[c] != null)
                {
                    nonBaseBounds.Add(surfaceCols[c].bounds);
                }
            }
        }

        for (int i = 0; i < sectors.Length; i++)
        {
            DynamicOcclusionSector sector = sectors[i];
            if (sector == null || sector.SectorBand == ElevationBand.Base) continue;
            nonBaseBounds.Add(new Bounds(
                sector.transform.position,
                new Vector3(sector.HalfExtents.x * 2f, sector.HalfExtents.y * 2f, 2f)));
        }

        if (nonBaseBounds.Count > 0)
        {
            int worldCollisionLayer = LayerMask.NameToLayer("WorldCollision");
            int obstaclesLayer = LayerMask.NameToLayer("Obstacles");
            var allColliders = Object.FindObjectsByType<Collider2D>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            for (int i = 0; i < allColliders.Length; i++)
            {
                Collider2D col = allColliders[i];
                if (col == null || col.isTrigger) continue;
                int layer = col.gameObject.layer;
                if (layer != worldCollisionLayer && layer != obstaclesLayer) continue;
                if (col.GetComponentInParent<ElevationSurfaceCollider>() != null ||
                    col.GetComponentInParent<CharacterBase>() != null)
                {
                    continue;
                }

                Bounds b = col.bounds;
                for (int z = 0; z < nonBaseBounds.Count; z++)
                {
                    Bounds zone = nonBaseBounds[z];
                    if (b.min.x <= zone.max.x && b.max.x >= zone.min.x &&
                        b.min.y <= zone.max.y && b.max.y >= zone.min.y)
                    {
                        warnings.Add(
                            $"Untagged collider '{col.name}' (layer '{LayerMask.LayerToName(layer)}') overlaps non-Base " +
                            "elevation geometry and defaults to Floor 0 / Base; attach ElevationSurfaceCollider if it belongs to another cota or spans all cotas.");
                        break;
                    }
                }
            }
        }

        return errors.Count;
    }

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
