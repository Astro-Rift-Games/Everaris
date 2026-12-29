/// <summary>
/// Pure arithmetic rules for saturating individual extraction progress without overflow.
/// </summary>
public static class ExtractionProgressRules
{
    public static bool TryCalculateNext(
        int currentProgress,
        int quota,
        long contributionAmount,
        out int nextProgress,
        out bool completedQuota)
    {
        nextProgress = currentProgress;
        completedQuota = quota > 0 && currentProgress >= quota;
        if (quota <= 0 || currentProgress < 0 || currentProgress >= quota || contributionAmount <= 0)
        {
            return false;
        }

        long remaining = (long)quota - currentProgress;
        nextProgress = contributionAmount >= remaining
            ? quota
            : currentProgress + (int)contributionAmount;
        completedQuota = nextProgress >= quota;
        return true;
    }

    /// <summary>
    /// Exact fixed-point (10,000 = 1.0) saturating addition so fractional progress rewards
    /// (e.g. Catacombs Bat 2.5 + 2.5 = 5.0) never lose decimals before consolidation.
    /// </summary>
    public static bool TryCalculateNextScaled(
        int currentWhole,
        int currentTenThousandths,
        int quota,
        long contributionTenThousandths,
        out int nextWhole,
        out int nextTenThousandths,
        out bool completedQuota)
    {
        nextWhole = currentWhole;
        nextTenThousandths = currentTenThousandths;
        completedQuota = quota > 0 && currentWhole >= quota;
        if (quota <= 0 || currentWhole < 0 || currentWhole >= quota || contributionTenThousandths <= 0L)
        {
            return false;
        }

        long scale = ExtractionProgressContribution.DecimalScale;
        long clampedFrac = currentTenThousandths < 0 ? 0L : (currentTenThousandths >= scale ? scale - 1L : currentTenThousandths);
        long currentScaled = (long)currentWhole * scale + clampedFrac;
        long quotaScaled = (long)quota * scale;
        long remainingScaled = quotaScaled - currentScaled;

        if (contributionTenThousandths >= remainingScaled)
        {
            nextWhole = quota;
            nextTenThousandths = 0;
            completedQuota = true;
            return true;
        }

        long nextScaled = currentScaled + contributionTenThousandths;
        nextWhole = (int)(nextScaled / scale);
        nextTenThousandths = (int)(nextScaled % scale);
        completedQuota = nextWhole >= quota;
        return true;
    }
}
