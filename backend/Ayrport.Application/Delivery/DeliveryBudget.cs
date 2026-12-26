namespace Ayrport.Application.Delivery;

/// <summary>Whether a feed may load the next title before anyone asks for it.</summary>
public static class DeliveryBudget
{
    /// <summary>From this share of the month's downloads on, only what somebody opens is sent.</summary>
    private const int WarmupPercent = 70;

    public static bool AllowWarmup(long usedBytes, int? monthlyMb, bool disabled) =>
        !disabled && (monthlyMb is not { } limit || usedBytes * 100m < limit * 1024m * 1024m * WarmupPercent);
}
