using Accounting.Application.Repositories;
using Accounting.Domain.Entities;
using Accounting.Domain.ValueObjects;
using Accounting.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Accounting.Infrastructure.Repositories;

internal sealed class EfExpenseRepository(AccountingDbContext dbContext) : IExpenseRepository
{
    public async Task<IReadOnlyList<ExpenseCategory>> ListCategoriesAsync(CancellationToken cancellationToken = default)
        => await dbContext.ExpenseCategories.OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(cancellationToken);

    public Task<ExpenseCategory?> GetCategoryAsync(ExpenseCategoryId id, CancellationToken cancellationToken = default)
        => dbContext.ExpenseCategories.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    public async Task AddCategoryAsync(ExpenseCategory category, CancellationToken cancellationToken = default)
        => await dbContext.ExpenseCategories.AddAsync(category, cancellationToken);

    public Task<Expense?> GetAsync(ExpenseId id, CancellationToken cancellationToken = default)
        => dbContext.Expenses.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public async Task AddAsync(Expense expense, CancellationToken cancellationToken = default)
        => await dbContext.Expenses.AddAsync(expense, cancellationToken);

    public async Task<IReadOnlyList<Expense>> ListAsync(DateOnly from, DateOnly to, ExpenseCategoryId? categoryId, bool includeCancelled,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.Expenses.AsNoTracking().Where(e => e.SpentOn >= from && e.SpentOn <= to);
        if (categoryId is { } category) query = query.Where(e => e.CategoryId == category);
        if (!includeCancelled) query = query.Where(e => !e.IsCancelled);
        return await query.OrderByDescending(e => e.SpentOn).ThenByDescending(e => e.RecordedAt).ToListAsync(cancellationToken);
    }
}
