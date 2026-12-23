using System.Security.Claims;

namespace Finora.Api.Auth;

// 현재 요청을 보낸 사용자. 값은 항상 인증 Cookie에서 꺼낸다. (요청 Body/URL의 UserId는 믿지 않는다 — 계획서 9장)
// IHttpContextAccessor = Controller 밖(DbContext, Service)에서도 지금 처리 중인 요청 정보를 볼 수 있게 해 주는 도구.
//
// 뒤에서 도는 작업(AiGenerationWorker, 결정 D39)에는 요청(HttpContext)이 없어서 Id가 null이 된다.
//   그러면 Global Query Filter가 아무 행도 보여 주지 않아 AI 입력을 만들 수 없다.
//   → 작업자가 "이 작업을 요청한 사용자"를 UseBackgroundUser로 정한다. 이 값은 요청 때 Cookie에서 꺼내 DB 행에 저장해 둔 UserId다
//     (요청 Body/URL 값이 아니다). CurrentUser는 Scoped라 작업 하나마다 만든 scope 안에서만 그 사용자로 보이고,
//     같은 scope의 DbContext·서비스(AiInputBuilder → StatisticsService 등)가 모두 이 값으로 걸러서 그 사용자 데이터만 읽고 쓴다.
//     scope가 끝나면 함께 버려지므로 다음 작업·다른 요청으로 새지 않는다.
public class CurrentUser(IHttpContextAccessor httpContextAccessor)
{
    private string? _backgroundUserId;

    // 로그인한 사용자의 Id (AspNetUsers.Id). 로그인 전이거나 요청 밖(명령어 실행 등)이면 null.
    // ClaimTypes.NameIdentifier = Identity가 Cookie에 넣어 두는 사용자 Id 항목.
    public string? Id => _backgroundUserId ?? httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);

    // 뒤 작업 전용: 이 scope의 사용자를 정한다. 웹 요청 안에서 부르면 다른 사람으로 바꿔치기할 수 있게 되므로 예외로 막는다.
    // 한 scope에서 한 번만 정할 수 있다 (중간에 다른 사용자로 바뀌지 않게)
    public void UseBackgroundUser(string userId)
    {
        if (httpContextAccessor.HttpContext is not null)
            throw new InvalidOperationException("웹 요청 안에서는 사용자를 바꿀 수 없습니다.");
        if (_backgroundUserId is not null)
            throw new InvalidOperationException("이 작업의 사용자가 이미 정해졌습니다.");
        ArgumentException.ThrowIfNullOrEmpty(userId);
        _backgroundUserId = userId;
    }
}
