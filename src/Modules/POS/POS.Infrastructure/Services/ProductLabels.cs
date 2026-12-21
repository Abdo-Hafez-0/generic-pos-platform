using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using POS.Application.Devices;

namespace POS.Infrastructure.Services;

/// <summary>MISS-15: the till prints labels for the Products screen and Purchasing (Catalog.Contracts IProductLabels).</summary>
internal sealed class ProductLabels(PrintProductLabelsCommandHandler handler) : IProductLabels
{
    public Task<bool> CanPrintAsync(CancellationToken cancellationToken = default) => handler.CanPrintAsync(cancellationToken);

    public async Task<ProductLabelsOutcome> PrintAsync(IReadOnlyList<ProductLabelRequest> labels, CancellationToken cancellationToken = default)
    {
        var printed = await handler.HandleAsync(new PrintProductLabelsCommand(labels), cancellationToken);
        return printed.IsSuccess
            ? new ProductLabelsOutcome(true, printed.Value.Products, printed.Value.Labels)
            : new ProductLabelsOutcome(false, 0, 0, printed.Error.Code, printed.Error.Description);
    }
}
