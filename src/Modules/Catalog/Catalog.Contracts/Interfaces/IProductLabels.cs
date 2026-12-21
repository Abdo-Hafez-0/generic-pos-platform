namespace Catalog.Contracts.Interfaces
{
    using Catalog.Contracts.Models;

    /// <summary>
    /// MISS-15 (owner, 2026-12-21: "Print labels..." on the Products screen and after a purchase order is received): shelf / product labels
    /// for chosen products on this computer's label printer - implemented by the TILL module (POS), which owns the devices and the till's
    /// prices, so Catalog and Purchasing never depend on it. Each label carries the name, the till's price and the first barcode (the SKU when
    /// the product has none).
    /// </summary>
    public interface IProductLabels
    {
        /// <summary>A label printer is set up on this computer and the signed-in person may print labels.</summary>
        Task<bool> CanPrintAsync(CancellationToken cancellationToken = default);

        Task<ProductLabelsOutcome> PrintAsync(IReadOnlyList<ProductLabelRequest> labels, CancellationToken cancellationToken = default);
    }
}

namespace Catalog.Contracts.Models
{
    /// <summary>MISS-15: so many labels of one product.</summary>
    public sealed record ProductLabelRequest(Guid ProductId, int Copies);

    /// <summary>How many products and labels were printed, or why not (a plain sentence; labels already printed stay printed).</summary>
    public sealed record ProductLabelsOutcome(bool IsSuccess, int Products, int Labels, string? ErrorCode = null, string? ErrorMessage = null);
}
