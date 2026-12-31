#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.IO;
using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

/// <summary>
/// FIX-17: building the pathfinding grid freezes the Host for seconds. With a Client connected, that and the
/// initial spawn can exceed Fusion's connection timeout, so the grid must be ready before Clients can join.
/// </summary>
public sealed class RaidHostBootstrapOrderSourceTests
{
    [Test]
    public void FreshHost_BuildsThePathfindingGridBeforeOpeningTheSession()
    {
        string source = File.ReadAllText("Assets/Scripts/Networking/FusionSessionLauncher.cs");
        int build = source.IndexOf("_spawnManager.BuildPathfindingGrid()", StringComparison.Ordinal);
        int open = source.IndexOf("SessionInfo.IsOpen = true", StringComparison.Ordinal);

        Assert.That(build, Is.GreaterThanOrEqualTo(0));
        Assert.That(open, Is.GreaterThan(build));
    }
}
#endif
