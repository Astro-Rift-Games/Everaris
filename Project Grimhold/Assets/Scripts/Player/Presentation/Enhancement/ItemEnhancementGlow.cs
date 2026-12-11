using System.Collections;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// One effect layer of a slot (presentation only), drawn by the UI effect shader. Every layer of every cell shares ONE material;
/// the per-layer parameters (<see cref="ItemEnhancementFxParams"/>) are written into the vertex data of the layer mesh (UV1..UV3,
/// normal and tangent) and every animation runs on the shader clock, so the mesh is rebuilt only when the parameters change,
/// never per frame.
/// </summary>
[DisallowMultipleComponent]
public sealed class ItemEnhancementGlow : BaseMeshEffect
{
    private const AdditionalCanvasShaderChannels Channels =
        AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.TexCoord2 | AdditionalCanvasShaderChannels.TexCoord3 |
        AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;

    private bool _glowing;
    private ItemEnhancementFxParams _params;

    /// <summary>True while the layer wears the shared material and writes its parameters into the mesh.</summary>
    public bool IsGlowing => _glowing;

    /// <summary>Counts the parameter changes that rebuilt the mesh; a refresh with the same parameters leaves it alone.</summary>
    public int Version { get; private set; }

    /// <summary>The parameters of the layer as last applied.</summary>
    public ItemEnhancementFxParams Params => _params;

    /// <summary>Draws the layer described by <paramref name="fx"/> with the shared <paramref name="shared"/> material.</summary>
    public void ApplyFx(in ItemEnhancementFxParams fx, Material shared)
    {
        Graphic target = graphic;
        if (shared == null || target == null)
        {
            Clear();
            return;
        }

        bool changed = !_glowing || !SameParams(in _params, in fx);
        _glowing = true;
        _params = fx;
        EnsureCanvasChannels();
        if (!ReferenceEquals(target.material, shared)) target.material = shared;
        if (!changed) return;
        Version++;
        target.SetVerticesDirty();
    }

    /// <summary>Back to the default UI material and an untouched mesh.</summary>
    public void Clear()
    {
        if (!_glowing) return;
        _glowing = false;
        Version++;
        Graphic target = graphic;
        if (target == null) return;
        target.material = null;
        target.SetVerticesDirty();
    }

    /// <summary>Clears and hides the layer after <paramref name="seconds"/> of scaled game time (a one-shot ceremony). Only while playing.</summary>
    public void ClearAfter(float seconds)
    {
        if (!Application.isPlaying || !isActiveAndEnabled) return;
        StopAllCoroutines();
        StartCoroutine(ClearRoutine(seconds));
    }

    private IEnumerator ClearRoutine(float seconds)
    {
        yield return new WaitForSeconds(seconds);
        Clear();
        gameObject.SetActive(false);
    }

    public override void ModifyMesh(VertexHelper vh)
    {
        if (!_glowing || vh.currentVertCount == 0) return;

        Rect rect = graphic.rectTransform.rect;
        float grid = Mathf.Max(0.01f, _params.GridPx);
        float margin = _params.MarginPx;
        float width = (rect.width - 2f * margin) / grid;
        float height = (rect.height - 2f * margin) / grid;
        var uv1 = new Vector4(_params.Color.r, _params.Color.g, _params.Color.b, _params.RimStrength);
        float code = ItemEnhancementFxParams.ElementId(_params.Element) + 8f * (int)_params.Mode + 64f * Mathf.Clamp(_params.Tier, 0, 3) +
            256f * Mathf.Clamp(_params.ArmorLevel, 0, 3) + 1024f * Mathf.Clamp(_params.Grade, 0, 6) + (_params.Highlighted ? 8192f : 0f);
        Vector4 uv3;
        if (_params.Mode == ItemEnhancementFxMode.Apply)
        {
            uv1.w = _params.StartTime;
            uv3 = new Vector4(code, _params.Duration, 0f, _params.Seed);
        }
        else
        {
            uv3 = new Vector4(code, _params.ShineStrength, _params.ShinePeriod, _params.Seed);
        }

        int gems = Mathf.Clamp(_params.GemCount, 0, ItemEnhancementFxParams.MaxGems);
        // Up to five gem colors, each an exactly representable 8-bit RGB float: three in the normal, two in the tangent.
        var normal = new Vector3(Pack(0, gems), Pack(1, gems), Pack(2, gems));
        var tangent = new Vector4(Pack(3, gems), Pack(4, gems), gems, 0f);

        var vertex = new UIVertex();
        for (int index = 0; index < vh.currentVertCount; index++)
        {
            vh.PopulateUIVertex(ref vertex, index);
            float gx = (vertex.position.x - rect.xMin - margin) / grid;
            float gy = (vertex.position.y - rect.yMin - margin) / grid;
            vertex.uv1 = uv1;
            // The shader reads the position in effect pixels relative to the item rect, and that rect's size in effect pixels.
            vertex.uv2 = new Vector4(gx, gy, width, height);
            vertex.uv3 = uv3;
            vertex.normal = normal;
            vertex.tangent = tangent;
            vh.SetUIVertex(vertex, index);
        }
    }

    private float Pack(int gem, int count) => gem < count ? ItemEnhancementFxParams.PackColor(_params.GetGem(gem)) : 0f;

    protected override void OnEnable()
    {
        base.OnEnable();
        if (_glowing) EnsureCanvasChannels();
    }

    protected override void OnTransformParentChanged()
    {
        base.OnTransformParentChanged();
        if (_glowing) EnsureCanvasChannels();
    }

    private static bool SameParams(in ItemEnhancementFxParams a, in ItemEnhancementFxParams b)
    {
        if (a.Mode != b.Mode || a.Element != b.Element || a.Color != b.Color || a.RimStrength != b.RimStrength ||
            a.ShineStrength != b.ShineStrength || a.ShinePeriod != b.ShinePeriod || a.Tier != b.Tier || a.ArmorLevel != b.ArmorLevel ||
            a.Grade != b.Grade || a.Seed != b.Seed || a.GridPx != b.GridPx || a.MarginPx != b.MarginPx || a.Highlighted != b.Highlighted ||
            a.StartTime != b.StartTime || a.Duration != b.Duration || a.GemCount != b.GemCount)
            return false;
        for (int index = 0; index < a.GemCount && index < ItemEnhancementFxParams.MaxGems; index++)
            if (a.GetGem(index) != b.GetGem(index)) return false;
        return true;
    }

    // The shader reads UV1..UV3, the normal and the tangent, which a canvas only passes on when its additional shader channels ask.
    private void EnsureCanvasChannels()
    {
        Graphic target = graphic;
        Canvas canvas = target != null ? target.canvas : null;
        if (canvas == null) return;
        if ((canvas.additionalShaderChannels & Channels) != Channels) canvas.additionalShaderChannels |= Channels;
        Canvas root = canvas.rootCanvas;
        if (root != null && (root.additionalShaderChannels & Channels) != Channels) root.additionalShaderChannels |= Channels;
    }
}
