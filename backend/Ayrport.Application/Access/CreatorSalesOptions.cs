using Microsoft.Extensions.Options;

namespace Ayrport.Application.Access;

/// <summary>Listings and tips of creators (docs/creator-marketplace.md). The titles an operator sells are Commerce:Resources, the shared packages' setting.</summary>
public sealed class CreatorSalesOptions
{
    public const string SectionName = "Commerce";
    public const int MinimumKeyLength = 32, MaximumKeyLength = 256;
    public bool CreatorSales { get; set; }

    /// <summary>What Accounts sends in X-Delivery-Key to ask, before it takes a payment, whether the title can be delivered.</summary>
    public string DeliveryCheckKey { get; set; } = "";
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
