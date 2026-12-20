using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSavingEntryAccount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AccountId",
                table: "SavingEntries",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SavingEntries_AccountId",
                table: "SavingEntries",
                column: "AccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_SavingEntries_Accounts_AccountId",
                table: "SavingEntries",
                column: "AccountId",
                principalTable: "Accounts",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SavingEntries_Accounts_AccountId",
                table: "SavingEntries");

            migrationBuilder.DropIndex(
                name: "IX_SavingEntries_AccountId",
                table: "SavingEntries");

            migrationBuilder.DropColumn(
                name: "AccountId",
                table: "SavingEntries");
        }
    }
}
