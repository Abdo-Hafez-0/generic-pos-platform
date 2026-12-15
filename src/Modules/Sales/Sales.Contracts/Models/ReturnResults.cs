namespace Sales.Contracts.Models;

/// <summary>MISS-10: one line of a return - which sale line, how many units, and whether they go back into stock (false = damaged).</summary>
public sealed record ReturnLineRequest(Guid SaleItemId, decimal Quantity, bool BackToStock = true);

/// <summary>MISS-10: a returned line as recorded: the product, the units, where they go, and the money given back for them (MISS-10c: and the unit
/// price it was sold at, for the return receipt).</summary>
public sealed record ReturnedLineResult(Guid SaleItemId, Guid CatalogProductId, string ProductName, decimal Quantity, bool BackToStock, decimal Refund,
    decimal UnitPrice = 0m);

/// <summary>MISS-10c: a refund given (a processed return): when, for which sale, and how much - for reports that count refunds on their day.</summary>
public sealed record RefundGivenResult(Guid ReturnId, Guid SaleId, DateTime ProcessedAtUtc, decimal Amount, decimal ToAccount = 0m)   // MISS-12c: of it, back to an account
{
    /// <summary>MISS-13d: the tax inside <see cref="Amount"/> - in the same share as in the original sale (for profit without tax).</summary>
    public decimal TaxIncluded { get; init; }
}

/// <summary>MISS-10: the outcome of recording a return against a completed sale.</summary>
public sealed record RecordReturnResult(bool IsSuccess, Guid ReturnId, decimal RefundTotal, IReadOnlyList<ReturnedLineResult> Lines,
    string? ErrorCode, string? ErrorMessage)
{
    public static RecordReturnResult Success(Guid returnId, decimal refundTotal, IReadOnlyList<ReturnedLineResult> lines) =>
        new(true, returnId, refundTotal, lines, null, null);

    public static RecordReturnResult Failure(string errorCode, string errorMessage) =>
        new(false, Guid.Empty, 0m, [], errorCode, errorMessage);
}

/// <summary>MISS-10: a line of a completed sale as a return sees it - sold, already returned, and what is left to return.</summary>
/// MISS-11a-2: <see cref="TaxRate"/> the line's tax rate (0.14 = 14%), for the fiscal return document.
public sealed record ReturnableLineResult(Guid SaleItemId, Guid CatalogProductId, string ProductSku, string ProductName,
    decimal SoldQuantity, decimal ReturnedQuantity, decimal LineTotal, decimal RefundedAmount, decimal TaxRate = 0m)
{
    public decimal RemainingQuantity => SoldQuantity - ReturnedQuantity;
}

/// <summary>MISS-10: a completed sale with what can still be returned of it.</summary>
public sealed record ReturnableSaleResult(Guid SaleId, DateTime CompletedAtUtc, string? CustomerName, decimal GrandTotal, decimal RefundedTotal,
    IReadOnlyList<ReturnableLineResult> Lines)
{
    public bool HasAnythingLeft => Lines.Any(l => l.RemainingQuantity > 0m);

    /// <summary>MISS-12b: the customer the sale was made to (null: none), so a return can go to their account.</summary>
    public Guid? CustomerId { get; init; }
}
