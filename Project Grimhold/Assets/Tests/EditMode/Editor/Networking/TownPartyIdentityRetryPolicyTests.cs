using NUnit.Framework;
using Assert = NUnit.Framework.Assert;

/// <summary>
/// FIX-17: an identity rejection can be a race with the ticket registration or with the replication of the
/// player object, so it is retried with backoff and only becomes terminal once a bounded window is spent.
/// </summary>
[TestFixture]
public sealed class TownPartyIdentityRetryPolicyTests
{
    // Unanswered registration deliveries take 1.5 + 3 + 6 + 12 s to give up.
    private const float TicketDeliveryBudgetSeconds = 22.5f;

    [Test]
    public void FirstRejection_IsNotTerminal_AndAllowsARetryAfterTheBackoff()
    {
        var policy = new TownPartyIdentityRetryPolicy();
        Assert.That(policy.CanSend(0f), Is.True);

        Assert.That(policy.OnRejected(10f), Is.False);

        Assert.That(policy.IsExhausted, Is.False);
        Assert.That(policy.CanSend(10.1f), Is.False);
        Assert.That(policy.CanSend(10f + TownPartyIdentityRetryPolicy.BaseIntervalSeconds), Is.True);
    }

    [Test]
    public void RepeatedRejections_BackOffAndOutlastTheTicketDelivery_ThenReportOnce()
    {
        var policy = new TownPartyIdentityRetryPolicy();
        float now = 0f;
        int sent = 0;
        int reported = 0;
        float reportedAt = 0f;
        for (; now < 120f; now += 0.1f)
        {
            if (!policy.CanSend(now)) continue;
            sent++;
            if (!policy.OnRejected(now)) continue;
            reported++;
            reportedAt = now;
        }

        Assert.That(reported, Is.EqualTo(1));
        Assert.That(reportedAt, Is.GreaterThan(TicketDeliveryBudgetSeconds).And.LessThan(40f));
        Assert.That(sent, Is.LessThan(15));
        Assert.That(policy.IsExhausted, Is.True);
        Assert.That(policy.CanSend(now), Is.False);
        Assert.That(policy.OnRejected(now), Is.False, "A late rejection must not report again.");
    }

    [Test]
    public void Reset_StartsANewWindow()
    {
        var policy = new TownPartyIdentityRetryPolicy();
        policy.OnRejected(0f);
        Assert.That(policy.OnRejected(100f), Is.True);

        policy.Reset();

        Assert.That(policy.IsExhausted, Is.False);
        Assert.That(policy.CanSend(100f), Is.True);
        Assert.That(policy.OnRejected(100f), Is.False);
    }
}
