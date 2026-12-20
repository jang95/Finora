using Finora.Api.Services.Ai;

namespace Finora.Api.Tests;

// AI 답 검사 (결정 D38): 모양이 틀리면 null(저장 안 함), 길이·개수가 넘치면 잘라서 맞춘다. DB가 필요 없는 순수 함수 테스트
public class AiReportParserTests
{
    [Fact]
    public void Parse_ValidJson_ReturnsContent()
    {
        var content = AiReportParser.Parse(FakeAiAnalysisClient.ValidJson("요약"));

        Assert.NotNull(content);
        Assert.Equal("요약", content.Summary);
        Assert.Single(content.Highlights);
        Assert.Equal("식비", content.Spending[0].Category);
        Assert.Single(content.Suggestions);
    }

    [Theory]
    [InlineData("")] // 빈 답
    [InlineData("요약입니다")] // JSON이 아님
    [InlineData("[1, 2]")] // object가 아님
    [InlineData("{\"summary\": \"\", \"highlights\": [], \"spending\": [], \"suggestions\": []}")] // 빈 요약
    [InlineData("{\"summary\": 1, \"highlights\": [], \"spending\": [], \"suggestions\": []}")] // 타입이 다름
    [InlineData("{\"summary\": \"요약\", \"spending\": [], \"suggestions\": []}")] // highlights 없음
    [InlineData("{\"summary\": \"요약\", \"highlights\": {}, \"spending\": [], \"suggestions\": []}")] // 배열이 아님
    [InlineData("{\"summary\": \"잘린")] // 잘린 JSON
    public void Parse_InvalidShape_ReturnsNull(string text)
    {
        Assert.Null(AiReportParser.Parse(text));
    }

    [Fact]
    public void Parse_TooLongOrTooMany_TruncatesToLimits()
    {
        var longText = new string('가', 1000);
        var text = System.Text.Json.JsonSerializer.Serialize(new
        {
            summary = longText,
            highlights = Enumerable.Range(0, 8).Select(i => new { title = longText, detail = longText }),
            spending = new[] { new { category = "식비", comment = longText } },
            suggestions = Enumerable.Range(0, 7).Select(_ => longText),
        });

        var content = AiReportParser.Parse(text)!;

        Assert.Equal(AiReportParser.SummaryMax, content.Summary.Length);
        Assert.EndsWith("…", content.Summary);
        Assert.Equal(AiReportParser.ItemsMax, content.Highlights.Count);
        Assert.All(content.Highlights, h => Assert.Equal(AiReportParser.TitleMax, h.Title.Length));
        Assert.All(content.Highlights, h => Assert.Equal(AiReportParser.DetailMax, h.Detail.Length));
        Assert.Equal(AiReportParser.CommentMax, content.Spending[0].Comment.Length);
        Assert.Equal(AiReportParser.ItemsMax, content.Suggestions.Count);
        Assert.All(content.Suggestions, s => Assert.Equal(AiReportParser.SuggestionMax, s.Length));
    }

    [Fact]
    public void Schema_IsStrictObjectWithAllFieldsRequired()
    {
        var schema = AiReportParser.Schema;

        Assert.Equal("object", schema["type"].GetString());
        Assert.False(schema["additionalProperties"].GetBoolean());
        Assert.Equal(["summary", "highlights", "spending", "suggestions"], schema["required"].EnumerateArray().Select(e => e.GetString()));
    }
}
