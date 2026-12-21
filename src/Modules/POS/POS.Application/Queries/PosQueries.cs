using Inventory.Contracts.Interfaces;
using POS.Application.Mapping;
using POS.Application.Repositories;
using POS.Contracts.Models;
using POS.Domain.ValueObjects;

namespace POS.Application.Queries;

public sealed record GetPosSessionQuery(Guid SessionId);

public sealed class GetPosSessionQueryHandler(IPosSessionRepository sessionRepository)
{
    public async Task<POSSessionResult?> HandleAsync(
        GetPosSessionQuery query,
        CancellationToken cancellationToken = default)
    {
        var session = await sessionRepository.GetByIdAsync(new PosSessionId(query.SessionId), cancellationToken);
        return session?.ToResult();
    }
}

public sealed record GetCartQuery(Guid CartId);

public sealed class GetCartQueryHandler(IPosCartRepository cartRepository)
{
    public async Task<POSCartResult?> HandleAsync(
        GetCartQuery query,
        CancellationToken cancellationToken = default)
    {
        var cart = await cartRepository.GetByIdAsync(new PosCartId(query.CartId), cancellationToken);
        return cart?.ToResult();
    }
}

/// <summary>Returns the session's open cart, or null when none has been started.</summary>
public sealed record GetCurrentCartQuery(Guid SessionId);

public sealed class GetCurrentCartQueryHandler(IPosCartRepository cartRepository)
{
    public async Task<POSCartResult?> HandleAsync(
        GetCurrentCartQuery query,
        CancellationToken cancellationToken = default)
    {
        var cart = await cartRepository.GetOpenCartForSessionAsync(new PosSessionId(query.SessionId), cancellationToken);
        return cart?.ToResult();
    }
}

/// <summary>
/// The till session the cashier left open (for example before signing out or closing the application), so the cashier screen can resume it
/// instead of opening a second one. Null when the cashier has no open session.
/// </summary>
public sealed record GetOpenSessionForCashierQuery(string CashierReference);

public sealed class GetOpenSessionForCashierQueryHandler(IPosSessionRepository sessionRepository)
{
    public async Task<POSSessionResult?> HandleAsync(
        GetOpenSessionForCashierQuery query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query.CashierReference))
            return null;

        var session = await sessionRepository.GetOpenSessionForCashierAsync(query.CashierReference.Trim(), cancellationToken);
        return session?.ToResult();
    }
}

/// <summary>The active warehouses a till session can sell from (read through Inventory.Contracts), ordered by name.</summary>
public sealed record GetSaleWarehousesQuery;

public sealed class GetSaleWarehousesQueryHandler(IInventoryReader inventory)
{
    public async Task<IReadOnlyList<POSWarehouseResult>> HandleAsync(
        GetSaleWarehousesQuery query,
        CancellationToken cancellationToken = default)
    {
        var warehouses = await inventory.GetAllWarehousesAsync(cancellationToken);
        return warehouses
            .Where(w => w.IsActive)
            .OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(w => new POSWarehouseResult(w.WarehouseId, w.Code, w.Name))
            .ToList();
    }
}

/// <summary>MISS-14a: a product suggested while the cashier types in the till's search box, at the till's price for one.</summary>
public sealed record POSProductSuggestion(Guid ProductId, string Sku, string Name, string? Barcode, decimal Price, string UnitAbbreviation);

/// <summary>
/// MISS-14a (owner, 2026-12-19): the products matching what was typed in the till's search box (name, SKU or barcode; similar spellings
/// too), best first, at most <see cref="SuggestProductsQueryHandler.Limit"/>. Anyone who may sell. Each is shown at the till's price (the
/// Pricing module's when it has one, as the cart would take it, else the catalogue's). Fewer than 2 characters suggest nothing.
/// </summary>
public sealed record SuggestProductsQuery(string Text);

public sealed class SuggestProductsQueryHandler(
    Platform.Application.Abstractions.Authorization.IAuthorizationService authorization,
    Catalog.Contracts.Interfaces.IProductSearch? search = null,
    Pricing.Contracts.Interfaces.IPriceResolver? priceResolver = null)
{
    public const int Limit = 8;
    public const int MinimumLength = 2;

    public async Task<Platform.Core.Results.Result<IReadOnlyList<POSProductSuggestion>>> HandleAsync(SuggestProductsQuery query, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(POS.Application.Security.POSCapabilities.CreateSale, cancellationToken);
        if (allowed.IsFailure) return Platform.Core.Results.Result.Failure<IReadOnlyList<POSProductSuggestion>>(allowed.Error);

        var text = query.Text?.Trim() ?? string.Empty;
        if (search is null || text.Length < MinimumLength) return Platform.Core.Results.Result.Success<IReadOnlyList<POSProductSuggestion>>([]);

        var found = await search.SearchAsync(text, Limit, cancellationToken);
        var list = new List<POSProductSuggestion>(found.Count);
        foreach (var p in found)
        {
            var price = p.SalePrice;
            if (priceResolver is not null)
            {
                var resolved = await priceResolver.ResolveAsync(p.ProductId, 1m, null, null, cancellationToken);
                if (resolved.Found) price = resolved.Amount;
            }

            list.Add(new POSProductSuggestion(p.ProductId, p.Sku, p.Name, p.Barcode, price, p.UnitAbbreviation));
        }

        return Platform.Core.Results.Result.Success<IReadOnlyList<POSProductSuggestion>>(list);
    }
}

/// <summary>
/// MISS-14b (owner, 2026-12-19): the till's frequent sellers - the active products in the most sales of the last <see cref="Days"/> days
/// (how many sales had them, not the quantity), at most <see cref="GetFrequentSellersQueryHandler.Count"/>, each at the till's price for one.
/// Anyone who may sell. Without the sales history (no Sales module) or the catalogue, none.
/// </summary>
public sealed record GetFrequentSellersQuery(int Days = GetFrequentSellersQueryHandler.DefaultDays);

public sealed class GetFrequentSellersQueryHandler(
    Platform.Application.Abstractions.Authorization.IAuthorizationService authorization,
    Sales.Contracts.Interfaces.ISalesReader? sales = null,
    Catalog.Contracts.Interfaces.IProductLookup? products = null,
    Pricing.Contracts.Interfaces.IPriceResolver? priceResolver = null,
    TimeProvider? timeProvider = null)
{
    public const int Count = 8;
    public const int DefaultDays = 30;

    public async Task<Platform.Core.Results.Result<IReadOnlyList<POSProductSuggestion>>> HandleAsync(GetFrequentSellersQuery query, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(POS.Application.Security.POSCapabilities.CreateSale, cancellationToken);
        if (allowed.IsFailure) return Platform.Core.Results.Result.Failure<IReadOnlyList<POSProductSuggestion>>(allowed.Error);
        if (sales is null || products is null) return Platform.Core.Results.Result.Success<IReadOnlyList<POSProductSuggestion>>([]);

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        // a few more than shown: products made inactive since are left out
        var top = await sales.GetTopSellersAsync(now.AddDays(-Math.Clamp(query.Days, 1, 366)), now, Count * 3, cancellationToken);
        var list = new List<POSProductSuggestion>(Count);
        foreach (var seller in top)
        {
            if (list.Count == Count) break;
            var product = await products.FindByIdAsync(seller.CatalogProductId, cancellationToken);
            if (product is null || product.Status != Catalog.Contracts.Models.ProductStatusContract.Active) continue;
            var price = product.SalePrice;
            if (priceResolver is not null)
            {
                var resolved = await priceResolver.ResolveAsync(product.ProductId, 1m, null, null, cancellationToken);
                if (resolved.Found) price = resolved.Amount;
            }

            list.Add(new POSProductSuggestion(product.ProductId, product.Sku, product.Name, null, price, product.UnitAbbreviation));
        }

        return Platform.Core.Results.Result.Success<IReadOnlyList<POSProductSuggestion>>(list);
    }
}

/// <summary>MISS-14c: a product running low at the till - how many are left in the till's warehouse once the cart is sold, and its level.</summary>
public sealed record POSRunningLow(Guid ProductId, string ProductName, decimal Left, decimal Level);

/// <summary>
/// MISS-14c (owner, 2026-12-19): after a product was added to the cart, whether it is running low - what is left in the till's warehouse
/// after the quantity in the cart is this many or fewer than the product's reorder level (or the shop-wide number). Null when it is not, or
/// when the product, the stock or the inventory module is unknown.
/// </summary>
public sealed record GetRunningLowNoticeQuery(Guid CartId, Guid ProductId);

public sealed class GetRunningLowNoticeQueryHandler(
    POS.Application.Repositories.IPosCartRepository carts,
    POS.Application.Repositories.IPosSessionRepository sessions,
    Catalog.Contracts.Interfaces.IProductLookup products,
    IInventoryReader? inventory = null)
{
    public async Task<POSRunningLow?> HandleAsync(GetRunningLowNoticeQuery query, CancellationToken cancellationToken = default)
    {
        if (inventory is null) return null;
        var cart = await carts.GetByIdAsync(new PosCartId(query.CartId), cancellationToken);
        if (cart is null) return null;
        var session = await sessions.GetByIdAsync(cart.SessionId, cancellationToken);
        var product = await products.FindByIdAsync(query.ProductId, cancellationToken);
        if (session is null || product is null) return null;

        var stock = await inventory.GetStockLevelByProductAsync(query.ProductId, session.WarehouseId, cancellationToken);
        if (stock is null) return null;   // not stocked in this warehouse: nothing to say
        var inCart = cart.Items.Where(i => i.CatalogProductId == query.ProductId).Sum(i => i.Quantity.Value);
        var left = stock.OnHand - inCart;
        var level = product.ReorderLevel ?? await inventory.GetRunningLowDefaultAsync(cancellationToken);
        return left <= level ? new POSRunningLow(product.ProductId, product.Name, left, level) : null;
    }
}
