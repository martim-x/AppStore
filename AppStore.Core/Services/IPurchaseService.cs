namespace Project.Services;

public enum PurchaseStatus
{
    Purchased,
    AlreadyOwned,
    NotAuthenticated,
    AccountNotFound,
    AppNotFound,
    NotForSale,
    PriceChanged,
    InsufficientFunds,
    PackageNotPublished,
    PackageMissing,
    PackageInvalid,
    PackageInaccessible
}

/// <summary>Balance is the database snapshot for this operation. PricePaid is historical for AlreadyOwned.</summary>
public sealed record PurchaseResult(PurchaseStatus Status, decimal? Balance = null,
    decimal? CurrentPrice = null, decimal? PricePaid = null);

public interface IPurchaseService
{
    /// <summary>Acquire the app for the current session at the confirmed price in virtual USD.</summary>
    /// <remarks>Cancellation is honored before commit. An already-owned app is never charged again.</remarks>
    Task<PurchaseResult> PurchaseAsync(Guid appId, decimal confirmedPrice, CancellationToken cancellationToken = default);
    Task<PurchaseResult> PurchaseAsync(Guid appId, decimal confirmedPrice, Guid expectedUserId, CancellationToken cancellationToken = default);
}
