using Accounting.Domain.Entities;
using Accounting.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Accounting.Infrastructure.Persistence.Configurations;

/// <summary>Table: acct_ExpenseCategories.</summary>
internal sealed class ExpenseCategoryConfiguration : IEntityTypeConfiguration<ExpenseCategory>
{
    public void Configure(EntityTypeBuilder<ExpenseCategory> builder)
    {
        builder.ToTable("acct_ExpenseCategories");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasConversion(id => id.Value, v => new ExpenseCategoryId(v)).IsRequired();
        builder.Property(c => c.Name).HasMaxLength(ExpenseCategory.MaxNameLength).IsRequired();
        builder.Property(c => c.IsActive).IsRequired();
        builder.Property(c => c.SortOrder).IsRequired();
        builder.Property(c => c.CreatedAt).IsRequired();
        builder.Property(c => c.UpdatedAt).IsRequired();
    }
}

/// <summary>
/// Table: acct_Expenses. The amount is TEXT (an exact decimal: totals are added up in memory); the day is TEXT "yyyy-MM-dd", so periods are
/// compared in SQL. The category is this module's own (a foreign key inside the module).
/// </summary>
internal sealed class ExpenseConfiguration : IEntityTypeConfiguration<Expense>
{
    public void Configure(EntityTypeBuilder<Expense> builder)
    {
        builder.ToTable("acct_Expenses");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasConversion(id => id.Value, v => new ExpenseId(v)).IsRequired();
        builder.Property(e => e.SpentOn).IsRequired();
        builder.Property(e => e.CategoryId).HasConversion(id => id.Value, v => new ExpenseCategoryId(v)).IsRequired();
        builder.Property(e => e.Amount).HasColumnType("TEXT").IsRequired();
        builder.Property(e => e.Method).HasConversion<int>().IsRequired();
        builder.Property(e => e.Note).HasMaxLength(Expense.MaxNoteLength);
        builder.Property(e => e.RecordedAt).IsRequired();
        builder.Property(e => e.RecordedBy).HasMaxLength(Expense.MaxPersonLength);
        builder.Property(e => e.UpdatedAt).IsRequired();
        builder.Property(e => e.IsCancelled).IsRequired();
        builder.Property(e => e.CancelledAt);
        builder.Property(e => e.CancelledBy).HasMaxLength(Expense.MaxPersonLength);
        builder.Property(e => e.CancelReason).HasMaxLength(Expense.MaxNoteLength);
        builder.Ignore(e => e.Number);

        builder.HasOne<ExpenseCategory>().WithMany().HasForeignKey(e => e.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => e.SpentOn);
    }
}
