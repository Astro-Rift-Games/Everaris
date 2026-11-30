using UnityEngine;

/// <summary>
/// Local split-view visual presenter for installed Portable Ladders and Hanging Ropes (TASK-356).
/// Renders TWO pixel-aligned perspective segments matching exact floor height:
/// - UpperPart: top anchor / hooks gripping the upper rim and descending into the dark pit (seen from UpperBand).
/// - LowerPart: hanging rope or tall wooden ladder standing on the lower floor up to the exact upper rim (seen from LowerBand).
/// Switches cleanly at the mid-height band boundary so both segments NEVER overlap or ghost during climbing.
/// </summary>
[DisallowMultipleComponent]
public sealed class DeployableConnectionVisualPresenter : MonoBehaviour
{
    [SerializeField] private NetworkDeployableConnection _connection;
    [SerializeField] private SpriteRenderer _portableLadderUpperPart;
    [SerializeField] private SpriteRenderer _portableLadderLowerPart;
    [SerializeField] private SpriteRenderer _ropeUpperPart;
    [SerializeField] private SpriteRenderer _ropeLowerPart;

    private void Awake()
    {
        if (_connection == null) _connection = GetComponent<NetworkDeployableConnection>();
    }

    private void LateUpdate()
    {
        if (_connection == null)
        {
            return;
        }

        ElevationConnectionType type = _connection.InstalledType;
        bool isLadder = type == ElevationConnectionType.PortableLadder;
        bool isRope = type == ElevationConnectionType.Rope;

        if (!isLadder && !isRope)
        {
            SetPart(_portableLadderUpperPart, false);
            SetPart(_portableLadderLowerPart, false);
            SetPart(_ropeUpperPart, false);
            SetPart(_ropeLowerPart, false);
            return;
        }

        EntityElevationNetworkController localViewer = EntityElevationNetworkController.LocalInputAuthority;
        float upperHeight = (float)_connection.UpperBand;
        float lowerHeight = (float)_connection.LowerBand;
        float midHeight = (lowerHeight + upperHeight) * 0.5f;
        float viewerHeight = localViewer != null ? localViewer.LogicalHeight : upperHeight;

        // Clean single-part handoff at midHeight (never render both parts overlapping at 50% alpha).
        bool showUpper = viewerHeight >= midHeight;
        bool showLower = !showUpper;

        SetPart(_portableLadderUpperPart, isLadder && showUpper);
        SetPart(_portableLadderLowerPart, isLadder && showLower);
        SetPart(_ropeUpperPart, isRope && showUpper);
        SetPart(_ropeLowerPart, isRope && showLower);
    }

    private static void SetPart(SpriteRenderer sr, bool active)
    {
        if (sr == null) return;
        if (sr.gameObject.activeSelf != active)
        {
            sr.gameObject.SetActive(active);
        }
        if (active && sr.color.a < 0.999f)
        {
            Color c = sr.color;
            c.a = 1f;
            sr.color = c;
        }
    }
}
