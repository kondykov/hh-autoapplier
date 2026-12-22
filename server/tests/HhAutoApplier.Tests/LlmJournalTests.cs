using HhAutoApplier.Application.Llm;
using HhAutoApplier.Application.Queries.Llm;

namespace HhAutoApplier.Tests;

// Журнал LLM (#127): итог оценки, маска ключа и адрес без пути для «Подключений».
// Свёртка повторов — Api/LlmJournalPagesTests: её делает база
public class LlmJournalTests
{
    [Theory]
    [InlineData("""{"verdict":"fit","score":82,"reason":"ok"}""", "подходит 82")]
    [InlineData("""{"verdict":"reject","score":30,"reason":"стек"}""", "не подходит 30")]
    [InlineData("не JSON", null)]
    public void Verdict_FromEvaluationResponse(string response, string? expected) =>
        Assert.Equal(expected, LlmJournal.Verdict("vacancy-evaluation", response));

    [Fact]
    public void Verdict_OnlyForEvaluation() => Assert.Null(LlmJournal.Verdict("cover-letter", """{"verdict":"fit","score":82}"""));

    [Theory]
    [InlineData("gsk_abcdefghijklmnopqrstuv1234", "…1234")]
    [InlineData("short-key", LlmKeyMask.Set)]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void KeyMask_Last4OrSet(string? key, string? expected) => Assert.Equal(expected, LlmKeyMask.Of(key));

    [Theory]
    [InlineData("https://api.groq.com/openai/v1", "https://api.groq.com")]
    [InlineData("http://10.0.0.5:11434/v1?key=secret", "http://10.0.0.5:11434")]
    [InlineData("", null)]
    public void Host_WithoutPath(string url, string? expected) => Assert.Equal(expected, GetLlmServerConnectionsQueryHandler.Host(url));

    [Fact]
    public void LetterReason_WithoutPrefix() =>
        Assert.Equal("цифры не из фактов: 15", GetLlmLettersQueryHandler.Reason("письмо: проверить — цифры не из фактов: 15"));
}
