using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CustomerAccounts.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialCustomerAccountsSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cacc_Accounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CustomerId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreditLimit = table.Column<decimal>(type: "TEXT", nullable: false),
                    DaysToPay = table.Column<int>(type: "INTEGER", nullable: false),
                    Balance = table.Column<decimal>(type: "TEXT", nullable: false),
                    TotalCredited = table.Column<decimal>(type: "TEXT", nullable: false),
                    OldestUnpaidAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    HasOpening = table.Column<bool>(type: "INTEGER", nullable: false),
                    EntryCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cacc_Accounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "cacc_Entries",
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
                    SaleId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    RecordedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RecordedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cacc_Entries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_cacc_Entries_cacc_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "cacc_Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "UX_cacc_Accounts_Customer",
                table: "cacc_Accounts",
                column: "CustomerId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_cacc_Entries_AccountId_RecordedAt",
                table: "cacc_Entries",
                columns: new[] { "AccountId", "RecordedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_cacc_Entries_AccountId_SaleId",
                table: "cacc_Entries",
                columns: new[] { "AccountId", "SaleId" });

            migrationBuilder.CreateIndex(
                name: "UX_cacc_Entries_Number",
                table: "cacc_Entries",
                columns: new[] { "AccountId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_cacc_Entries_Reference",
                table: "cacc_Entries",
                columns: new[] { "AccountId", "Kind", "ReferenceType", "ReferenceId" },
                unique: true,
                filter: "\"ReferenceType\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cacc_Entries");

            migrationBuilder.DropTable(
                name: "cacc_Accounts");
        }
    }
}
