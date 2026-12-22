using HhAutoApplier.Domain;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Tests;

public class VacancySitesTests
{
    private static Vacancy Habr(string id, string url) => Vacancy.Create(id, "C#", url, "s", DateTimeOffset.UtcNow, source: VacancySites.Habr);

    [Theory]
    [InlineData("https://career.habr.com/vacancies/7?from=rss", "https://career.habr.com/vacancies/7?from=rss")]
    [InlineData("http://career.habr.com/vacancies/7", "https://career.habr.com/vacancies/7")]
    [InlineData("https://hh.ru/vacancy/7", "https://career.habr.com/vacancies/7")]
    [InlineData("https://evilcareer.habr.com.example/7", "https://career.habr.com/vacancies/7")]
    [InlineData("javascript:alert(1)", "https://career.habr.com/vacancies/7")]
    public void Link_OnlyToOwnSite(string url, string expected) => Assert.Equal(expected, Habr("habr-7", url).Url);

    [Fact]
    public void Id_PrefixedExceptHh()
    {
        Assert.Equal(("7", "habr-7"), (VacancySites.VacancyId("hh", "7"), VacancySites.VacancyId("habr", "7")));
        Assert.Equal("7", Habr("habr-7", "").ExternalId);
        Assert.Throws<DomainException>(() => Habr("7", ""));
        Assert.Throws<DomainException>(() => Habr("habr-", ""));
        Assert.Throws<DomainException>(() => Vacancy.Create("x-7", "C#", "", "s", DateTimeOffset.UtcNow, source: "x"));
    }
}
