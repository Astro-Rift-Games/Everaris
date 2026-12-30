using Fusion;
using UnityEngine;

/// <summary>Runs <see cref="RaidInterestController"/> inside the Host simulation, where Fusion expects the areas to change.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(RaidInterestController))]
public sealed class RaidInterestTicker : SimulationBehaviour
{
    private RaidInterestController _controller;

    private void Awake() => _controller = GetComponent<RaidInterestController>();

    public override void FixedUpdateNetwork()
    {
        if (Runner.IsServer) _controller.RefreshAreas(Runner);
    }
}
