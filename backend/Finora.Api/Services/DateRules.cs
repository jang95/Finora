namespace Finora.Api.Services;

// Finora가 다루는 날짜의 범위: 2000-01-01 ~ 2100-12-31. 저장할 때와 조회할 때 모두 이 값을 쓴다.
// 범위를 한 곳에 두는 이유: 저장은 되는데 조회는 안 되는 날짜가 있으면, 화면에는 안 보이면서 총자산에는 들어가는 기록이 생긴다.
// (연도 칸에 "26"만 치면 브라우저는 0026년을 보낸다 → 서기 26년으로 저장됐던 문제)
// 화면의 날짜 칸(frontend의 DateInput)도 같은 범위로 막지만, 화면 검사는 편의용이고 최종 검사는 여기서 한다.
public static class DateRules
{
    // const: 컴파일할 때 정해지는 값. 그래서 [Range(DateRules.MinYear, DateRules.MaxYear)]처럼 특성(attribute) 안에도 쓸 수 있다.
    // static readonly: 한 번 만들어 두고 바꾸지 않는 값. const는 숫자·문자열 같은 기본 값만 되고
    // DateOnly처럼 new로 만드는 값은 안 되므로 static readonly를 쓴다.
    public const int MinYear = 2000;
    public const int MaxYear = 2100;
    private static readonly DateOnly Min = new(MinYear, 1, 1);
    private static readonly DateOnly Max = new(MaxYear, 12, 31);

    public static bool IsInRange(DateOnly date) => date >= Min && date <= Max;

    // 저장할 날짜 검사. 범위를 벗어나면 안내 문구, 괜찮으면 null.
    // "오늘까지"나 "가입일 이후"처럼 칸마다 다른 규칙은 각 서비스가 따로 확인한다
    public static string? Error(DateOnly date) => IsInRange(date)
        ? null
        : $"날짜는 {MinYear}년 1월 1일부터 {MaxYear}년 12월 31일까지 입력할 수 있습니다. 연도를 확인하세요.";
}
