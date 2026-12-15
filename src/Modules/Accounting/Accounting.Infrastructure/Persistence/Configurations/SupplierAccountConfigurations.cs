using Accounting.Domain.Entities;
using Accounting.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Accounting.Infrastructure.Persistence.Configurations;

/// <summary>MISS-13c: a supplier's account (aggregate root). Table: acct_SupplierAccounts. SupplierId is a plain value (no foreign key into Suppliers).</summary>
internal sealed class SupplierAccountConfiguration : IEntityTypeConfiguration<SupplierAccount>
{
    public void Configure(EntityTypeBuilder<SupplierAccount> builder)
    {
        builder.ToTable("acct_SupplierAccounts");

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasConversion(id => id.Value, v => new SupplierAccountId(v)).IsRequired();
        builder.Property(a => a.SupplierId).IsRequired();
        builder.Property(a => a.Balance).HasColumnType("TEXT").IsRequired();
        builder.Property(a => a.HasOpening).IsRequired();
        // the entries' numbers must not be taken twice: a concurrent change fails instead of reusing a number (and a stale balance)
        builder.Property(a => a.EntryCount).IsRequired().IsConcurrencyToken();
        builder.Property(a => a.CreatedAt).IsRequired();
        builder.Property(a => a.UpdatedAt).IsRequired();

        builder.HasIndex(a => a.SupplierId).IsUnique().HasDatabaseName("UX_acct_SupplierAccounts_Supplier");
        builder.HasMany(a => a.Entries).WithOne().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);

        builder.Ignore(a => a.Owed);
        builder.Ignore(a => a.InFavour);
    }
}

/// <summary>Table: acct_SupplierEntries. ReferenceType + ReferenceId and Document are plain values (no foreign key, no other module's type).</summary>
internal sealed class SupplierEntryConfiguration : IEntityTypeConfiguration<SupplierEntry>
{
    public void Configure(EntityTypeBuilder<SupplierEntry> builder)
    {
        builder.ToTable("acct_SupplierEntries");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasConversion(id => id.Value, v => new SupplierEntryId(v)).IsRequired();
        builder.Property(e => e.AccountId).HasConversion(id => id.Value, v => new SupplierAccountId(v)).IsRequired();
        builder.Property(e => e.Number).IsRequired();
        builder.Property(e => e.Kind).HasConversion<int>().IsRequired();
        builder.Property(e => e.Amount).HasColumnType("TEXT").IsRequired();
        builder.Property(e => e.BalanceAfter).HasColumnType("TEXT").IsRequired();
        builder.Property(e => e.ReferenceType).HasMaxLength(SupplierAccount.MaxReferenceTypeLength);
        builder.Property(e => e.ReferenceId);
        builder.Property(e => e.Document).HasMaxLength(SupplierAccount.MaxDocumentLength);
        builder.Property(e => e.Method).HasConversion<int?>();
        builder.Property(e => e.Note).HasMaxLength(SupplierAccount.MaxNoteLength);
        builder.Property(e => e.RecordedBy).HasMaxLength(SupplierAccount.MaxPersonLength);
        builder.Property(e => e.RecordedAt).IsRequired();
        builder.Ignore(e => e.PaymentNumber);

        builder.HasIndex(e => new { e.AccountId, e.Number }).IsUnique().HasDatabaseName("UX_acct_SupplierEntries_Number");
        builder.HasIndex(e => new { e.AccountId, e.RecordedAt });
        builder.HasIndex(e => e.RecordedAt);
        // "a delivery or a return is recorded once per kind on an account" is guarded by the database as well
        builder.HasIndex(e => new { e.AccountId, e.Kind, e.ReferenceType, e.ReferenceId }).IsUnique()
            .HasFilter("\"ReferenceType\" IS NOT NULL").HasDatabaseName("UX_acct_SupplierEntries_Reference");
    }
}
