using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Api.Data.Migrations
{
    // 외화 종목 (결정 D31 ⑥): 종목 통화, 지금 환율, 거래마다의 환율 칸을 더한다.
    // 이미 있는 종목은 기본값 KRW가 들어가고 환율 칸은 비어(null) 있다 → 지금까지처럼 원화로 계산된다
    /// <inheritdoc />
    public partial class AddStockCurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ExchangeRate",
                table: "StockTrades",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "Stocks",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "KRW");

            migrationBuilder.AddColumn<decimal>(
                name: "CurrentExchangeRate",
                table: "Stocks",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExchangeRate",
                table: "StockTrades");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "Stocks");

            migrationBuilder.DropColumn(
                name: "CurrentExchangeRate",
                table: "Stocks");
        }
    }
}
