using UnityEngine;

/// <summary>
/// Local presentation of one authoritative Collapse rockfall slot (TASK-338, Doc 20 §4).
/// Warning: a ground marker (fixed outline = full damage area, inner fill growing toward it).
/// Impact: the fill flashes and fades with a one-shot dust burst. Inactive: hidden.
/// Mirrors <see cref="CollapseRockfallNetState"/> only: it never writes gameplay state and adds no colliders.
/// Uses procedurally generated sprites and the existing procedural dust material, so no new art assets are required.
/// </summary>
[DisallowMultipleComponent]
public sealed class CollapseRockfallVisual : MonoBehaviour
{
    private const int SpriteTextureSize = 64;
    private const int DustBurstCount = 18;

    private static readonly Color WarningFillColor = new Color(1f, 0.42f, 0.1f, 1f);
    private static readonly Color WarningRingColor = new Color(1f, 0.72f, 0.3f, 0.95f);
    private static readonly Color ImpactColor = new Color(0.62f, 0.55f, 0.46f, 1f);

    private static Sprite s_discSprite;
    private static Sprite s_ringSprite;
    private static Material s_unlitSpriteMaterial;

    private SpriteRenderer _fill;
    private SpriteRenderer _ring;
    private ParticleSystem _dust;
    private int _sequence;
    private CollapseRockfallStage _lastStage = CollapseRockfallStage.Inactive;
    private bool _shown;

    public bool IsShown => _shown;
    public SpriteRenderer FillRenderer => _fill;
    public SpriteRenderer RingRenderer => _ring;

    public void Initialize(CollapseRiftConfig config)
    {
        string sortingLayer = config != null && !string.IsNullOrEmpty(config.FloorSortingLayerName)
            ? config.FloorSortingLayerName
            : "Floor";
        int baseOrder = config != null ? config.FloorSortingOrder : 2;

        _fill = CreateRenderer("Fill", GetDiscSprite(), sortingLayer, baseOrder + 1);
        _ring = CreateRenderer("Ring", GetRingSprite(), sortingLayer, baseOrder + 2);
        _dust = CreateDustParticles(config);
        Hide();
    }

    /// <summary>
    /// Applies the authoritative <paramref name="state"/> for the current network tick. Returns true only on the frame a
    /// rockfall visibly lands while effects are not suppressed (live observation), so the caller can add a camera shake.
    /// Allocation-free.
    /// </summary>
    public bool Apply(in CollapseRockfallNetState state, int currentTick, float radius, bool suppressEffects)
    {
        if (!CollapseRockfallPresentationRules.IsVisible(state.Stage))
        {
            Hide();
            _lastStage = CollapseRockfallStage.Inactive;
            return false;
        }

        if (CollapseRockfallPresentationRules.IsNewRockfall(_sequence, state))
        {
            _sequence = state.Sequence;
            _lastStage = CollapseRockfallStage.Inactive;
        }

        transform.position = new Vector3(state.Position.x, state.Position.y, 0f);
        float diameter = CollapseRockfallPresentationRules.MarkerDiameter(radius);
        bool enteredImpact = CollapseRockfallPresentationRules.EnteredImpact(_lastStage, state.Stage);

        if (state.Stage == CollapseRockfallStage.Warning)
        {
            float progress = CollapseRockfallPresentationRules.WarningProgress(state, currentTick);
            SetRenderer(_ring, diameter, WarningRingColor, WarningRingColor.a);
            SetRenderer(
                _fill,
                diameter * CollapseRockfallPresentationRules.WarningFillScale(progress),
                WarningFillColor,
                CollapseRockfallPresentationRules.WarningFillAlpha(progress));
        }
        else
        {
            float progress = CollapseRockfallPresentationRules.ImpactProgress(state, currentTick);
            _ring.enabled = false;
            SetRenderer(
                _fill,
                diameter * CollapseRockfallPresentationRules.ImpactScale(progress),
                ImpactColor,
                CollapseRockfallPresentationRules.ImpactAlpha(progress));
        }

        bool liveImpact = enteredImpact && !suppressEffects;
        if (liveImpact)
        {
            EmitDust(radius);
        }

        _lastStage = state.Stage;
        _shown = true;
        return liveImpact;
    }

    public void Hide()
    {
        _shown = false;
        if (_fill != null) _fill.enabled = false;
        if (_ring != null) _ring.enabled = false;
    }

    private void EmitDust(float radius)
    {
        if (_dust == null || !Application.isPlaying)
        {
            return;
        }

        ParticleSystem.ShapeModule shape = _dust.shape;
        shape.radius = Mathf.Max(0.1f, radius * 0.8f);
        _dust.Emit(DustBurstCount);
    }

    private static void SetRenderer(SpriteRenderer renderer, float diameter, Color color, float alpha)
    {
        renderer.enabled = true;
        renderer.transform.localScale = new Vector3(diameter, diameter, 1f);
        color.a = alpha;
        renderer.color = color;
    }

    private SpriteRenderer CreateRenderer(string childName, Sprite sprite, string sortingLayer, int sortingOrder)
    {
        var go = new GameObject(childName);
        go.transform.SetParent(transform, false);
        var renderer = go.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        renderer.sortingLayerName = sortingLayer;
        renderer.sortingOrder = sortingOrder;
        Material unlit = GetUnlitSpriteMaterial();
        if (unlit != null)
        {
            renderer.sharedMaterial = unlit;
        }

        return renderer;
    }

    private ParticleSystem CreateDustParticles(CollapseRiftConfig config)
    {
        var go = new GameObject("ImpactDust");
        go.transform.SetParent(transform, false);
        go.SetActive(false);

        var ps = go.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.loop = false;
        main.playOnAwake = false;
        main.duration = 0.5f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.35f, 0.7f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.8f, 2.4f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.15f, 0.4f);
        main.startColor = new Color(0.6f, 0.54f, 0.46f, 0.7f);
        main.gravityModifier = new ParticleSystem.MinMaxCurve(0f);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 48;

        var emission = ps.emission;
        emission.rateOverTime = 0f;

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Circle;
        shape.radius = 0.8f;

        var colorOverLifetime = ps.colorOverLifetime;
        colorOverLifetime.enabled = true;
        var fade = new Gradient();
        fade.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        colorOverLifetime.color = fade;

        var renderer = ps.GetComponent<ParticleSystemRenderer>();
        if (renderer != null)
        {
            renderer.sortingLayerName = config != null && !string.IsNullOrEmpty(config.ParticleSortingLayerName)
                ? config.ParticleSortingLayerName
                : "VFX";
            renderer.sortingOrder = config != null ? config.ParticleSortingOrder : 2;
            Material circleMat = DungeonPressureAmbientPresenter.GetOrCreateCircleMaterial();
            if (circleMat != null)
            {
                renderer.sharedMaterial = circleMat;
            }
        }

        go.SetActive(true);
        return ps;
    }

    private static Material GetUnlitSpriteMaterial()
    {
        if (s_unlitSpriteMaterial != null)
        {
            return s_unlitSpriteMaterial;
        }

        // Unlit so the ground marker stays legible in the dark dungeon regardless of 2D light coverage.
        Shader shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default")
            ?? Shader.Find("Sprites/Default");
        if (shader == null)
        {
            return null;
        }

        s_unlitSpriteMaterial = new Material(shader)
        {
            name = "Procedural_RockfallMarkerMaterial",
            hideFlags = HideFlags.HideAndDontSave
        };
        return s_unlitSpriteMaterial;
    }

    private static Sprite GetDiscSprite()
    {
        if (s_discSprite == null)
        {
            s_discSprite = BuildSprite("Procedural_RockfallDisc", filled: true);
        }

        return s_discSprite;
    }

    private static Sprite GetRingSprite()
    {
        if (s_ringSprite == null)
        {
            s_ringSprite = BuildSprite("Procedural_RockfallRing", filled: false);
        }

        return s_ringSprite;
    }

    /// <summary>Procedural 1-world-unit circle (disc with soft edge, or thin outline ring) generated once at runtime.</summary>
    private static Sprite BuildSprite(string name, bool filled)
    {
        var texture = new Texture2D(SpriteTextureSize, SpriteTextureSize, TextureFormat.RGBA32, mipChain: false)
        {
            name = name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };

        var pixels = new Color32[SpriteTextureSize * SpriteTextureSize];
        float half = SpriteTextureSize * 0.5f;
        for (int y = 0; y < SpriteTextureSize; y++)
        {
            for (int x = 0; x < SpriteTextureSize; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                float alpha;
                if (filled)
                {
                    alpha = 1f - Mathf.SmoothStep(0.85f, 1f, dist);
                }
                else
                {
                    float outer = 1f - Mathf.SmoothStep(0.94f, 1f, dist);
                    float inner = Mathf.SmoothStep(0.82f, 0.88f, dist);
                    alpha = outer * inner;
                }

                pixels[y * SpriteTextureSize + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(alpha) * 255f));
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(updateMipmaps: false, makeNoLongerReadable: true);

        Sprite sprite = Sprite.Create(
            texture,
            new Rect(0f, 0f, SpriteTextureSize, SpriteTextureSize),
            new Vector2(0.5f, 0.5f),
            SpriteTextureSize);
        sprite.name = name;
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }
}
