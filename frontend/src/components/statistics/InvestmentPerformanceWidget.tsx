import { ChartLine } from "lucide-react";
import { Link } from "react-router";
import { useQuery } from "@tanstack/react-query";
import MoneyText from "@/components/common/MoneyText";
import WidgetCard from "@/components/statistics/WidgetCard";
import { profitClass } from "@/lib/tones";
import { cn } from "@/lib/utils";
import {
  getStocks,
  getStockSummary,
  stockSummaryQueryKey,
  stocksQueryKey,
} from "@/services/stockService";
import { formatPercent } from "@/utils/format";

// 보유 종목 목록에 보여줄 최대 개수. 더 많으면 투자 화면으로 안내한다
const MAX_ROWS = 5;

// 위젯 ⑬ 투자 성과: 평가손익·수익률 + 실현손익·배당 + 종목별 평가손익 (결정 D31).
// 손익은 모두 Backend가 키움 식으로 계산한 값이고, 화면은 순서만 정해서 보여준다. 기간과 상관없는 "지금" 값
function InvestmentPerformanceWidget() {
  // 투자 화면과 같은 queryKey를 쓴다 → 거래를 바꾸면(stocks 접두사 invalidate) 이 위젯도 새로 불러온다
  const summaryQuery = useQuery({
    queryKey: stockSummaryQueryKey,
    queryFn: getStockSummary,
  });
  const stocksQuery = useQuery({
    queryKey: stocksQueryKey,
    queryFn: getStocks,
  });
  const summary = summaryQuery.data;
  const stocks = stocksQuery.data;

  // 평가손익이 있는(현재가를 입력한) 보유 종목만, 이익 큰 순서로. 정렬은 계산이 아니라 보여줄 순서
  // [...배열]로 복사한 뒤 sort: sort는 원래 배열을 바꾸므로 Query 캐시의 데이터를 건드리지 않으려고 복사한다
  const ranked = [...(stocks ?? [])]
    .filter(
      (stock) => stock.quantity > 0 && stock.unrealizedProfit !== undefined,
    )
    .sort((a, b) => (b.unrealizedProfit ?? 0) - (a.unrealizedProfit ?? 0));
  const hasAny =
    summary !== undefined &&
    (summary.costBasis !== 0 ||
      summary.realizedProfit !== 0 ||
      summary.dividendIncome !== 0);
  // "모두 보기" 개수: 투자 화면 목록처럼 지금 가진 종목 전부 (현재가 없는 종목 포함)
  const holdingCount = (stocks ?? []).filter(
    (stock) => stock.quantity > 0,
  ).length;

  return (
    <WidgetCard
      icon={ChartLine}
      tone="pink"
      title="투자 성과"
      description="지금 기준, 수수료·세금 뺀 손익"
      error={summaryQuery.error ?? stocksQuery.error}
      isLoading={summary === undefined || stocks === undefined}
    >
      {summary && stocks && !hasAny && (
        <p className="text-muted-foreground">
          {stocks.length === 0
            ? "등록한 종목이 없습니다."
            : "아직 거래 기록이 없습니다."}{" "}
          <Link
            to="/investments"
            className="text-primary underline-offset-4 hover:underline"
          >
            투자 화면
          </Link>
          에서 종목을 추가하세요.
        </p>
      )}
      {summary && stocks && hasAny && (
        <>
          <div className="flex flex-col gap-1">
            <span className="text-sm text-muted-foreground">평가손익</span>
            {/* 수익률이 없다 = 현재가를 입력한 보유 종목이 없다 (Backend 요약 규칙). 이때 0원을 보여주면 "본전"처럼 읽혀서 안내로 바꾼다 */}
            {summary.costBasis === 0 ? (
              <span className="text-sm text-muted-foreground">
                지금 보유한 종목이 없습니다.
              </span>
            ) : summary.returnRate === undefined ? (
              <span className="text-sm text-muted-foreground">
                현재가를 입력하면 계산합니다.
              </span>
            ) : (
              <span className="flex flex-wrap items-baseline gap-x-2">
                <MoneyText
                  amount={summary.unrealizedProfit}
                  tone="profit"
                  className="text-2xl font-bold tracking-tight"
                />
                {summary.returnRate !== undefined && (
                  <span
                    className={cn(
                      "font-semibold tabular-nums",
                      profitClass(summary.returnRate),
                    )}
                  >
                    {formatPercent(summary.returnRate)}
                  </span>
                )}
              </span>
            )}
            {summary.unpricedCount > 0 && summary.returnRate !== undefined && (
              <span className="text-xs text-muted-foreground">
                현재가가 없는 {summary.unpricedCount}종목은 빠져 있습니다.
              </span>
            )}
          </div>

          {/* 작은 숫자 두 개: 확정된 손익 */}
          <dl className="grid grid-cols-2 gap-3 text-sm">
            <div className="flex flex-col gap-0.5 rounded-lg bg-muted/50 p-3">
              <dt className="text-muted-foreground">실현손익</dt>
              <dd>
                <MoneyText
                  amount={summary.realizedProfit}
                  tone="profit"
                  className="font-semibold"
                />
              </dd>
            </div>
            <div className="flex flex-col gap-0.5 rounded-lg bg-muted/50 p-3">
              <dt className="text-muted-foreground">배당 (세후)</dt>
              <dd>
                <MoneyText
                  amount={summary.dividendIncome}
                  className="font-semibold"
                />
              </dd>
            </div>
          </dl>

          {ranked.length > 0 && (
            <div className="flex min-w-0 flex-col gap-1">
              <span className="text-xs text-muted-foreground">
                종목별 평가손익 (이익 큰 순)
              </span>
              <ul className="flex min-w-0 flex-col text-sm">
                {ranked.slice(0, MAX_ROWS).map((stock) => (
                  <li key={stock.id} className="border-b last:border-0">
                    {/* 줄 전체가 종목 상세로 가는 링크. min-h-11: 손가락으로 누르기 쉬운 높이(44px) */}
                    <Link
                      to={`/investments/${stock.id}`}
                      className="flex min-h-11 min-w-0 items-center gap-2 py-2 hover:bg-muted/50"
                    >
                      <span className="min-w-0 truncate">{stock.name}</span>
                      <span className="ml-auto flex items-baseline gap-2 whitespace-nowrap">
                        <MoneyText
                          amount={stock.unrealizedProfit ?? 0}
                          tone="profit"
                          className="font-medium"
                        />
                        {stock.returnRate !== undefined && (
                          <span
                            className={cn(
                              "text-xs tabular-nums",
                              profitClass(stock.returnRate),
                            )}
                          >
                            {formatPercent(stock.returnRate)}
                          </span>
                        )}
                      </span>
                    </Link>
                  </li>
                ))}
              </ul>
            </div>
          )}
          {holdingCount > Math.min(ranked.length, MAX_ROWS) && (
            // inline-flex + min-h-11: 글자 링크도 누르기 쉬운 높이(44px)
            <Link
              to="/investments"
              className="inline-flex min-h-11 items-center self-start text-sm text-primary underline-offset-4 hover:underline"
            >
              보유 종목 {holdingCount}개 모두 보기
            </Link>
          )}
        </>
      )}
    </WidgetCard>
  );
}

export default InvestmentPerformanceWidget;
