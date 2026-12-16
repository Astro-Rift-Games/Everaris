#if UNITY_EDITOR || DEVELOPMENT_BUILD
using TMPro;
using UnityEngine;

/// <summary>
/// Initializes and animates the Floor & Wall Collapse Rifts inside the Gun-Range Hazards wing,
/// allowing QA to cycle through all Dungeon Pressure phases on demand.
/// </summary>
[DisallowMultipleComponent]
public sealed class GunRangeRiftShowcase : MonoBehaviour
{
    private static readonly DungeonPressurePhase[] PhaseCycle =
    {
        DungeonPressurePhase.Normal,
        DungeonPressurePhase.Reinforcements,
        DungeonPressurePhase.CriticalPressure,
        DungeonPressurePhase.Collapse
    };

    [SerializeField] private CollapseRiftConfig _config;
    [SerializeField] private CollapseFloorRiftVisual[] _floorRifts;
    [SerializeField] private CollapseWallRiftVisual[] _wallRifts;
    [SerializeField] private TMP_FontAsset _labelFont;

    private int _phaseIndex = 2; // Start at CriticalPressure so rifts glow and animate immediately.
    private TMP_Text _statusLabel;

    public DungeonPressurePhase CurrentPhase => PhaseCycle[_phaseIndex];

    private void Start()
    {
        InitializeRifts();
    }

    public void InitializeRifts()
    {
        if (_config == null)
        {
            return;
        }

        if (_floorRifts != null)
        {
            for (int i = 0; i < _floorRifts.Length; i++)
            {
                if (_floorRifts[i] != null)
                {
                    _floorRifts[i].Initialize(_config, CollapseRiftBatch.Stage2Initial, i * 0.4f, 4f);
                }
            }
        }

        if (_wallRifts != null)
        {
            for (int i = 0; i < _wallRifts.Length; i++)
            {
                if (_wallRifts[i] != null)
                {
                    _wallRifts[i].Initialize(_config, i * 0.35f);
                }
            }
        }

        _statusLabel = GunRangeWorldLabel.Create(
            transform,
            "RiftPhaseStatusLabel",
            new Vector3(0f, 2.2f, 0f),
            string.Empty,
            _labelFont,
            fontSize: 3.1f,
            color: new Color(0.55f, 0.95f, 1f, 1f),
            maxWidth: 9f);

        ApplyPhase(PhaseCycle[_phaseIndex], immediate: true, triggerEruptions: true);
    }

    public void ResetShowcase()
    {
        _phaseIndex = 2;
        ApplyPhase(PhaseCycle[_phaseIndex], immediate: true, triggerEruptions: true);
    }

    public void CyclePhase()
    {
        _phaseIndex = (_phaseIndex + 1) % PhaseCycle.Length;
        ApplyPhase(PhaseCycle[_phaseIndex], immediate: false, triggerEruptions: true);
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        if (_floorRifts != null)
        {
            for (int i = 0; i < _floorRifts.Length; i++)
            {
                if (_floorRifts[i] != null)
                {
                    _floorRifts[i].TickVisual(dt);
                }
            }
        }

        if (_wallRifts != null)
        {
            for (int i = 0; i < _wallRifts.Length; i++)
            {
                if (_wallRifts[i] != null)
                {
                    _wallRifts[i].TickVisual(dt);
                }
            }
        }
    }

    private void ApplyPhase(DungeonPressurePhase phase, bool immediate, bool triggerEruptions)
    {
        if (_floorRifts != null)
        {
            for (int i = 0; i < _floorRifts.Length; i++)
            {
                CollapseFloorRiftVisual floorRift = _floorRifts[i];
                if (floorRift == null) continue;

                floorRift.ApplyDungeonPhase(phase, immediate);
                if (triggerEruptions && phase >= DungeonPressurePhase.CriticalPressure)
                {
                    floorRift.TryTriggerActivation();
                }
            }
        }

        if (_wallRifts != null)
        {
            for (int i = 0; i < _wallRifts.Length; i++)
            {
                CollapseWallRiftVisual wallRift = _wallRifts[i];
                if (wallRift != null)
                {
                    wallRift.ApplyDungeonPhase(phase, immediate);
                }
            }
        }

        GunRangeWorldLabel.SetText(_statusLabel, $"RIFTS (Presión: {phase})");
    }
}
#endif
