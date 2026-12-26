using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTransactionFixedExpense : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FixedExpenseId",
                table: "Transactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "FixedExpenses",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_FixedExpenseId",
                table: "Transactions",
                column: "FixedExpenseId");

            migrationBuilder.AddForeignKey(
                name: "FK_Transactions_FixedExpenses_FixedExpenseId",
                table: "Transactions",
                column: "FixedExpenseId",
                principalTable: "FixedExpenses",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Transactions_FixedExpenses_FixedExpenseId",
                table: "Transactions");

            migrationBuilder.DropIndex(
                name: "IX_Transactions_FixedExpenseId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "FixedExpenseId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "FixedExpenses");
        }
    }
}
