using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounting.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSupplierAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "acct_SupplierAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SupplierId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Balance = table.Column<decimal>(type: "TEXT", nullable: false),
                    HasOpening = table.Column<bool>(type: "INTEGER", nullable: false),
                    EntryCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_acct_SupplierAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "acct_SupplierEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Number = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Amount = table.Column<decimal>(type: "TEXT", nullable: false),
                    BalanceAfter = table.Column<decimal>(type: "TEXT", nullable: false),
                    ReferenceType = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    ReferenceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Document = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Method = table.Column<int>(type: "INTEGER", nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    RecordedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RecordedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_acct_SupplierEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_acct_SupplierEntries_acct_SupplierAccounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "acct_SupplierAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "UX_acct_SupplierAccounts_Supplier",
                table: "acct_SupplierAccounts",
                column: "SupplierId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_acct_SupplierEntries_AccountId_RecordedAt",
                table: "acct_SupplierEntries",
                columns: new[] { "AccountId", "RecordedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_acct_SupplierEntries_RecordedAt",
                table: "acct_SupplierEntries",
                column: "RecordedAt");

            migrationBuilder.CreateIndex(
                name: "UX_acct_SupplierEntries_Number",
                table: "acct_SupplierEntries",
                columns: new[] { "AccountId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_acct_SupplierEntries_Reference",
                table: "acct_SupplierEntries",
                columns: new[] { "AccountId", "Kind", "ReferenceType", "ReferenceId" },
                unique: true,
                filter: "\"ReferenceType\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "acct_SupplierEntries");

            migrationBuilder.DropTable(
                name: "acct_SupplierAccounts");
        }
    }
}
