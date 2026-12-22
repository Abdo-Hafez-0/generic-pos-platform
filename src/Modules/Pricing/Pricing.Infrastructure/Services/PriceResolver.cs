using Pricing.Application.Queries;
using Pricing.Contracts.Interfaces;
using Pricing.Contracts.Models;

namespace Pricing.Infrastructure.Services;

/// <summary>Implements IPriceResolver from Pricing.Contracts by delegating to the GetCurrentPrice use case.</summary>
internal sealed class PriceResolver(GetCurrentPriceQueryHandler handler) : IPriceResolver
{
    public async Task<PriceResolutionResult> ResolveAsync(
        Guid productId, decimal quantity = 1m, DateTime? at = null, Guid? priceListId = null, CancellationToken cancellationToken = default)
    {
        var current = await handler.HandleAsync(new GetCurrentPriceQuery(productId, quantity, at, priceListId), cancellationToken);
        return current is null
            ? PriceResolutionResult.None
            : new PriceResolutionResult(true, current.Amount, current.PriceId, current.PriceListId, current.PriceListCode);
    }
}

/// <summary>Implements ITaxRateResolver from Pricing.Contracts (FIX-08) by delegating to the GetProductTax use case.</summary>
internal sealed class TaxRateResolver(GetProductTaxQueryHandler handler) : ITaxRateResolver
{
    public async Task<TaxResolutionResult> ResolveAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var tax = await handler.HandleAsync(new GetProductTaxQuery(productId), cancellationToken);
        return tax.Effective is { } rate
            ? new TaxResolutionResult(true, rate.Rate, rate.TaxRateId, rate.Code, rate.Name)
            : TaxResolutionResult.None;
    }
}

/// <summary>MISS-16: the tax rates in use, for a product file to name, and its products' rates (Catalog's contract, so Catalog never depends on Pricing).</summary>
internal sealed class ProductImportTaxRates(
    Pricing.Application.Repositories.ITaxRateRepository rates,
    Pricing.Application.Commands.SetImportedTaxRatesCommandHandler handler,
    Platform.Application.Abstractions.Authorization.IAuthorizationService authorization,
    Microsoft.Extensions.Logging.ILogger<ProductImportTaxRates>? logger = null) : Catalog.Contracts.Interfaces.IProductImportTaxRates
{
    public Task<bool> CanAssignAsync(CancellationToken cancellationToken = default)
        => authorization.IsAllowedAsync(Pricing.Application.Security.PricingCapabilities.ManageTaxRates, cancellationToken);

    /// <summary>An unexpected failure becomes a failed step with a plain sentence (FIX-06).</summary>
    public async Task<Catalog.Contracts.Models.ProductImportStep> AssignAsync(
        IReadOnlyList<Catalog.Contracts.Models.ImportedProductTaxRate> products, CancellationToken cancellationToken = default)
    {
        try
        {
            var set = await handler.HandleAsync(new Pricing.Application.Commands.SetImportedTaxRatesCommand(products.Select(p => (p.ProductId, p.TaxRateId)).ToList()), cancellationToken);
            return set.IsSuccess ? Catalog.Contracts.Models.ProductImportStep.Success : Catalog.Contracts.Models.ProductImportStep.Failure(set.Error.Code, set.Error.Description);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (logger is not null) Microsoft.Extensions.Logging.LoggerExtensions.LogError(logger, ex, "Setting the tax rates of {Count} imported products failed unexpectedly.", products.Count);
            return Catalog.Contracts.Models.ProductImportStep.Failure("Pricing.OperationFailed", "The tax rates could not be saved.");
        }
    }

    public async Task<IReadOnlyList<Catalog.Contracts.Models.ImportTaxRate>> ListAsync(CancellationToken cancellationToken = default)
        => (await rates.ListAsync(cancellationToken))
            .Where(r => r.Status == Pricing.Domain.Enums.TaxRateStatus.Active)
            .Select(r => new Catalog.Contracts.Models.ImportTaxRate(r.Id.Value, r.Code, r.Name, r.Rate))
            .ToList();
}

/// <summary>MISS-11b: implements Pricing.Contracts' tax rate listing (every rate, by code).</summary>
internal sealed class TaxRateListing(Pricing.Application.Repositories.ITaxRateRepository rates) : ITaxRateListing
{
    public async Task<IReadOnlyList<TaxRateListItem>> ListAsync(CancellationToken cancellationToken = default)
        => (await rates.ListAsync(cancellationToken))
            .Select(r => new TaxRateListItem(r.Id.Value, r.Code, r.Name, r.Rate, r.IsDefault, r.Status == Pricing.Domain.Enums.TaxRateStatus.Active))
            .OrderBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
}
