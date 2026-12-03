/// <summary>
/// Detects sprint start and stop on the observed (render-side) sprint state. It compares the value seen on the
/// previous observation with the current one, so a resimulated tick that is never rendered cannot fire it twice, and
/// the first observation after construction or <see cref="Reset"/> is only a baseline.
/// </summary>
public struct SprintFeedbackEdgeDetector
{
    private bool _hasBaseline;
    private bool _wasSprinting;

    public SprintFeedbackEdge Observe(bool sprinting)
    {
        SprintFeedbackEdge edge = SprintFeedbackEdge.None;
        if (_hasBaseline && sprinting != _wasSprinting)
        {
            edge = sprinting ? SprintFeedbackEdge.Started : SprintFeedbackEdge.Stopped;
        }

        _wasSprinting = sprinting;
        _hasBaseline = true;
        return edge;
    }

    public void Reset()
    {
        _hasBaseline = false;
        _wasSprinting = false;
    }
}
