#if UNITY_EDITOR || DEVELOPMENT_BUILD
using TMPro;
using UnityEngine;

/// <summary>
/// Attaches to Gun-Range training dummies to render live hit damage, elemental damage,
/// cumulative damage, and hit count above the dummy without modifying the prefab.
/// </summary>
[DisallowMultipleComponent]
public sealed class GunRangeDummyReadout : MonoBehaviour
{
    private TrainingDummyCharacter _dummy;
    private TMP_Text _label;
    private string _title = "DUMMY DE DAÑO";
    private int _lastHitCount = -1;

    public void Initialize(string title, TMP_FontAsset font)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            _title = title;
        }

        _dummy = GetComponent<TrainingDummyCharacter>();
        _label = GunRangeWorldLabel.Create(
            transform,
            "DummyReadoutLabel",
            new Vector3(0f, 1.85f, 0f),
            FormatLabel(0f, 0f, 0f, 0),
            font,
            fontSize: 3.1f,
            color: new Color(1f, 0.94f, 0.72f, 1f),
            maxWidth: 7f);
        _lastHitCount = -1;
        Refresh();
    }

    private void Update()
    {
        Refresh();
    }

    private void Refresh()
    {
        if (_dummy == null || _label == null)
        {
            return;
        }

        DummyDamageLog log = _dummy.DamageLog;
        if (log.HitCount == _lastHitCount)
        {
            return;
        }

        _lastHitCount = log.HitCount;
        GunRangeWorldLabel.SetText(_label, FormatLabel(log.LastDamage, log.LastElementalDamage, log.TotalDamage, log.HitCount));
    }

    private string FormatLabel(float last, float elem, float total, int hits)
    {
        if (hits <= 0)
        {
            return $"{_title}\nHits: 0 | Total: 0";
        }

        return elem > 0.001f
            ? $"{_title}\nÚltimo: {last:0.#} (Elem {elem:0.#})\nTotal: {total:0.#} | Hits: {hits}"
            : $"{_title}\nÚltimo: {last:0.#}\nTotal: {total:0.#} | Hits: {hits}";
    }
}
#endif
