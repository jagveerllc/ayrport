using Microsoft.Extensions.Options;

namespace Ayrport.Application.Access;

/// <summary>What is sold here: listings and tips of creators (docs/creator-marketplace.md), and the titles of the operator.</summary>
public sealed class CreatorSalesOptions
{
    public const string SectionName = "Commerce";
    public const int MinimumKeyLength = 32, MaximumKeyLength = 256;
    public bool CreatorSales { get; set; }

    /// <summary>What Accounts sends in X-Delivery-Key to ask, before it takes a payment, whether the title can be delivered.</summary>
    public string DeliveryCheckKey { get; set; } = "";

    /// <summary>
    /// The marketplace's resource for each title that the operator sells. The shared packages check it at startup
    /// (<c>AddPurchases</c>) and decide who may open one. This is to find the titles of a resource.
    /// </summary>
    public Dictionary<string, string> Resources { get; init; } = [];
}

public sealed class CreatorSalesOptionsValidator : IValidateOptions<CreatorSalesOptions>
{
    public ValidateOptionsResult Validate(string? name, CreatorSalesOptions options) =>
        !options.CreatorSales || options.DeliveryCheckKey is
            { Length: >= CreatorSalesOptions.MinimumKeyLength and <= CreatorSalesOptions.MaximumKeyLength } key &&
            key.All(c => c is > ' ' and <= '~')
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("Commerce:DeliveryCheckKey must have 32 to 256 letters, digits or signs, without spaces, when Commerce:CreatorSales is on. " +
                "Accounts has the same value in Marketplace:DeliveryChecks:<product>:Secret.");
}
