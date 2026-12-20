using Microsoft.AspNetCore.Identity;

namespace Finora.Api.Data.Entities;

// Finora 사용자. IdentityUser를 상속해서 Id, UserName, PasswordHash, 로그인 실패 횟수·잠금 정보 등을 그대로 쓴다.
// (상속: ": IdentityUser"는 IdentityUser가 가진 속성을 모두 물려받는다는 뜻)
// Id는 문자열(GUID)이다. 다른 테이블의 UserId도 이 값을 가리킨다.
// Finora에만 필요한 사용자 정보가 생기면 여기에 속성을 추가한다.
public class FinoraUser : IdentityUser
{
    public DateTime CreatedAt { get; set; }

    // AI 분석 동의 시각 (결정 D38). null = 동의하지 않음.
    // 동의(consent) 설계: 외부 AI로 데이터를 보내기 전에 "사용자 본인이 켰는지"를 서버가 확인한다.
    //   - bool이 아니라 시각으로 두면 "언제 동의했는지"도 함께 남는다 (설정 화면에 표시)
    //   - 사용자마다 따로 저장한다 (가족 중 한 명이 켜도 다른 사람 데이터는 보내지 않는다)
    //   - 끄면 null로 돌리고 저장된 AI 분석도 모두 지운다 (AiReportService.SetConsentAsync)
    public DateTime? AiConsentAt { get; set; }

    // 하루 AI 분석 횟수 제한용 (결정 D38). AiRequestDate(한국 날짜)가 오늘이면 AiRequestCount가 오늘 횟수다.
    // 분석 결과는 같은 달을 다시 만들면 덮어써서 "만든 시각"으로는 셀 수 없으므로 횟수를 따로 둔다
    public DateOnly? AiRequestDate { get; set; }

    public int AiRequestCount { get; set; }
}
