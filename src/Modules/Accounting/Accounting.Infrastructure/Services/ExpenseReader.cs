using Accounting.Application.Repositories;
using Accounting.Contracts.Interfaces;
using Accounting.Contracts.Models;

namespace Accounting.Infrastructure.Services;

/// <summary>The expenses for other modules (MISS-13d's profit): the ones that count, oldest day first. No permission check (see the contract).</summary>
internal sealed class ExpenseReader(IExpenseRepository expenses) : IExpenseReader
{
    public async Task<IReadOnlyList<ExpenseEntry>> GetExpensesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        if (to < from) return [];
        var categories = (await expenses.ListCategoriesAsync(cancellationToken)).ToDictionary(c => c.Id, c => c.Name);
        var list = await expenses.ListAsync(from, to, null, includeCancelled: false, cancellationToken);
        return list
            .OrderBy(e => e.SpentOn).ThenBy(e => e.RecordedAt)
            .Select(e => new ExpenseEntry(e.Id.Value, e.SpentOn, e.CategoryId.Value, categories.GetValueOrDefault(e.CategoryId, "?"), e.Amount,
                (AccountingPaymentMethodContract)(int)e.Method, e.Note))
            .ToList();
    }
}
