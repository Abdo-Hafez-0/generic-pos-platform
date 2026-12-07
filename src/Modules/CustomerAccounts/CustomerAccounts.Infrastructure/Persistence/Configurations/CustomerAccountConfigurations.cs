using CustomerAccounts.Domain.Entities;
using CustomerAccounts.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CustomerAccounts.Infrastructure.Persistence.Configurations;

/// <summary>A customer's account (aggregate root). Table: cacc_Accounts. CustomerId is a plain value (no foreign key into Customers).</summary>
internal sealed class CustomerAccountConfiguration : IEntityTypeConfiguration<CustomerAccount>
{
    public void Configure(EntityTypeBuilder<CustomerAccount> builder)
    {
        builder.ToTable("cacc_Accounts");

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasConversion(id => id.Value, v => new CustomerAccountId(v)).IsRequired();
        builder.Property(a => a.CustomerId).IsRequired();
        builder.Property(a => a.CreditLimit).HasColumnType("TEXT").IsRequired();
        builder.Property(a => a.DaysToPay).IsRequired();
        builder.Property(a => a.Balance).HasColumnType("TEXT").IsRequired();
        builder.Property(a => a.TotalCredited).HasColumnType("TEXT").IsRequired();
        builder.Property(a => a.OldestUnpaidAt);
        builder.Property(a => a.HasOpening).IsRequired();
        // the entries' numbers must not be taken twice: a concurrent change fails instead of reusing a number (and a stale balance)
        builder.Property(a => a.EntryCount).IsRequired().IsConcurrencyToken();
        builder.Property(a => a.CreatedAt).IsRequired();
        builder.Property(a => a.UpdatedAt).IsRequired();
        builder.Property(a => a.UpdatedBy).HasMaxLength(CustomerAccount.MaxPersonLength);

        // one account per customer
        builder.HasIndex(a => a.CustomerId).IsUnique().HasDatabaseName("UX_cacc_Accounts_Customer");

        builder.HasMany(a => a.Entries).WithOne().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);

        builder.Ignore(a => a.Available);
        builder.Ignore(a => a.InFavour);
    }
}

/// <summary>Table: cacc_Entries. ReferenceType + ReferenceId and SaleId are plain values (no foreign key, no other module's type).</summary>
internal sealed class AccountEntryConfiguration : IEntityTypeConfiguration<AccountEntry>
{
    public void Configure(EntityTypeBuilder<AccountEntry> builder)
    {
        builder.ToTable("cacc_Entries");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasConversion(id => id.Value, v => new AccountEntryId(v)).IsRequired();
        builder.Property(e => e.AccountId).HasConversion(id => id.Value, v => new CustomerAccountId(v)).IsRequired();
        builder.Property(e => e.Number).IsRequired();
        builder.Property(e => e.Kind).HasConversion<int>().IsRequired();
        builder.Property(e => e.Amount).HasColumnType("TEXT").IsRequired();
        builder.Property(e => e.BalanceAfter).HasColumnType("TEXT").IsRequired();
        builder.Property(e => e.ReferenceType).HasMaxLength(CustomerAccount.MaxReferenceTypeLength);
        builder.Property(e => e.ReferenceId);
        builder.Property(e => e.SaleId);
        builder.Property(e => e.Note).HasMaxLength(CustomerAccount.MaxNoteLength);
        builder.Property(e => e.RecordedBy).HasMaxLength(CustomerAccount.MaxPersonLength);
        builder.Property(e => e.RecordedAt).IsRequired();

        builder.HasIndex(e => new { e.AccountId, e.Number }).IsUnique().HasDatabaseName("UX_cacc_Entries_Number");
        builder.HasIndex(e => new { e.AccountId, e.RecordedAt });
        builder.HasIndex(e => new { e.AccountId, e.SaleId });
        // "an entry for a reference is recorded once per kind on an account" is guarded by the database as well
        builder.HasIndex(e => new { e.AccountId, e.Kind, e.ReferenceType, e.ReferenceId }).IsUnique()
            .HasFilter("\"ReferenceType\" IS NOT NULL").HasDatabaseName("UX_cacc_Entries_Reference");
    }
}
