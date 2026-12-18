import { Wallet } from "lucide-react";
import { Link } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { Cell, Label, Pie, PieChart } from "recharts";
import MoneyText from "@/components/common/MoneyText";
import MoneyTooltip from "@/components/statistics/MoneyTooltip";
import WidgetCard from "@/components/statistics/WidgetCard";
import { seriesColor, seriesKey } from "@/components/statistics/categorySeries";
import type { ChartConfig } from "@/components/ui/chart";
import { ChartContainer } from "@/components/ui/chart";
import { assetSummaryQueryKey, getAssetSummary } from "@/services/assetService";
import { formatMoneyCompact } from "@/utils/format";

// 위젯 ⑫ 자산 배분: 지금 총자산이 계좌 / 저금 / 주식에 얼마씩 있는지 (결정 D31 ⑦의 자산 화면 총자산과 같은 값).
// 기간과 상관없는 "지금" 값이라 period를 쓰지 않는다 (WidgetProps는 받지만 무시)
function AssetAllocationWidget() {
  // 자산 화면과 같은 queryKey → 이미 불러온 값이 있으면 다시 요청하지 않고, 계좌·주식이 바뀌면 같이 새로 불러온다
  const summaryQuery = useQuery({
    queryKey: assetSummaryQueryKey,
    queryFn: getAssetSummary,
  });
  const summary = summaryQuery.data;

  // 표에는 세 부분을 모두 보여주고, 원그래프에는 0보다 큰 것만 그린다 (마이너스 통장처럼 음수인 계좌 합계는 조각으로 그릴 수 없다)
  const parts = summary
    ? [
        {
          key: seriesKey(0),
          name: "계좌",
          amount: summary.accountTotal,
          color: seriesColor(0, false),
        },
        {
          key: seriesKey(1),
          name: "저금",
          amount: summary.savingTotal,
          color: seriesColor(1, false),
        },
        {
          key: seriesKey(2),
          name: "주식",
          amount: summary.stockTotal,
          color: seriesColor(2, false),
        },
      ]
    : [];
  const slices = parts.filter((part) => part.amount > 0);
  const isEmpty = parts.every((part) => part.amount === 0);
  const hasNegative = parts.some((part) => part.amount < 0);
  // 툴팁이 조각 키(s0...)로 이름표·색을 찾는 설정 (categorySeries.buildSeriesConfig와 같은 모양)
  const config: ChartConfig = Object.fromEntries(
    parts.map((part) => [part.key, { label: part.name, color: part.color }]),
  );

  return (
    <WidgetCard
      icon={Wallet}
      tone="green"
      title="자산 배분"
      description="지금 기준, 주식은 평가금액"
      error={summaryQuery.error}
      isLoading={summary === undefined}
    >
      {summary &&
        (isEmpty ? (
          <p className="text-muted-foreground">
            자산이 없습니다.{" "}
            <Link
              to="/assets"
              className="text-primary underline-offset-4 hover:underline"
            >
              자산 화면
            </Link>
            에서 계좌를 추가하세요.
          </p>
        ) : (
          // 좁으면 도넛 아래 표, 넓으면 옆에 표 (CategoryDonutWidget과 같은 배치)
          <div className="@container min-w-0">
            <div className="grid min-w-0 items-center gap-4 @lg:grid-cols-[auto_minmax(0,1fr)]">
              {/* 0보다 큰 부분이 하나도 없으면(마이너스 통장만 있는 경우 등) 원그래프 없이 표만 */}
              {slices.length > 0 && (
                <ChartContainer
                  config={config}
                  className="mx-auto aspect-square h-48 w-48"
                >
                  <PieChart accessibilityLayer>
                    <MoneyTooltip config={config} />
                    <Pie
                      data={slices}
                      dataKey="amount"
                      nameKey="key"
                      innerRadius={55}
                      outerRadius={85}
                      paddingAngle={2}
                      strokeWidth={0}
                    >
                      {slices.map((slice) => (
                        <Cell key={slice.key} fill={slice.color} />
                      ))}
                      {/* 가운데: 총자산 (Backend가 더한 값을 그대로 쓴다. 화면에서 더하지 않는다) */}
                      <Label
                        content={({ viewBox }) => {
                          if (
                            !viewBox ||
                            !("cx" in viewBox) ||
                            viewBox.cx === undefined ||
                            viewBox.cy === undefined
                          )
                            return null;
                          return (
                            <text
                              x={viewBox.cx}
                              y={viewBox.cy}
                              textAnchor="middle"
                              dominantBaseline="middle"
                            >
                              <tspan
                                x={viewBox.cx}
                                y={viewBox.cy - 8}
                                className="fill-foreground text-lg font-bold"
                              >
                                {formatMoneyCompact(summary.totalAssets)}
                              </tspan>
                              <tspan
                                x={viewBox.cx}
                                y={viewBox.cy + 14}
                                className="fill-muted-foreground text-xs"
                              >
                                총자산
                              </tspan>
                            </text>
                          );
                        }}
                      />
                    </Pie>
                  </PieChart>
                </ChartContainer>
              )}

              {/* 범례 겸 표: 색만으로 구분하지 않도록 이름과 금액을 글자로 함께 */}
              <ul className="flex min-w-0 flex-col text-sm">
                {parts.map((part) => (
                  <li
                    key={part.key}
                    className="flex min-w-0 items-center gap-2 border-b py-2"
                  >
                    {/* 색 표시는 그래프에 그려진 부분만. 그래프에 없는 부분(0·음수)은 빈 테두리 상자 */}
                    <span
                      aria-hidden="true"
                      className="size-2.5 shrink-0 rounded-[2px] border border-border"
                      style={
                        part.amount > 0
                          ? {
                              backgroundColor: part.color,
                              borderColor: part.color,
                            }
                          : undefined
                      }
                    />
                    <span className="min-w-0 break-words">{part.name}</span>
                    <MoneyText
                      amount={part.amount}
                      className="ml-auto font-medium whitespace-nowrap"
                    />
                  </li>
                ))}
                {/* 가운데는 짧게(208.9만) 보여주므로 정확한 총자산을 표 끝에 한 번 더 (자산 화면과 같은 값) */}
                <li className="flex min-w-0 items-center gap-2 py-2 font-semibold">
                  <span>총자산</span>
                  <MoneyText
                    amount={summary.totalAssets}
                    className="ml-auto whitespace-nowrap"
                  />
                </li>
              </ul>
              {hasNegative && (
                <p className="text-xs text-muted-foreground @lg:col-span-2">
                  마이너스 금액은 그래프에서 빠지고 총자산에는 더해집니다.
                </p>
              )}
            </div>
          </div>
        ))}
    </WidgetCard>
  );
}

export default AssetAllocationWidget;
