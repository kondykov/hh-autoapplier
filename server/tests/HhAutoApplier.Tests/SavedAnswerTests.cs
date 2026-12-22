using HhAutoApplier.Domain;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Candidates;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Services;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Tests;

// Сохранённые ответы анкет (#205): какой вопрос считается тем же, что не запоминается, срок
public class SavedAnswerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static VacancyQuestion Text(string text, params string[] answer)
    {
        var question = VacancyQuestion.Create(text, QuestionType.Text, []);
        if (answer.Length > 0)
            question.SetAnswer(answer);
        return question;
    }

    private static VacancyQuestion Radio(string text, string? own = null, params string[] options) =>
        VacancyQuestion.Create(text, QuestionType.Radio, options, own);

    private static JobApplication Application(params VacancyQuestion[] questions)
    {
        var vacancy = Vacancy.Create("1", "C# разработчик", "https://hh.ru/vacancy/1", "dotnet", Now);
        vacancy.UpdateCard("ООО «Acme»", null, null, null, null, null);
        vacancy.UpdateDetails(null, "Пишем на ASP.NET Core", []);
        var application = JobApplication.Create(vacancy, null, Now);
        application.Evaluate(VacancyEvaluator.Default, new FilterRules(), [], Now);
        application.RequireAnswers(questions, Now);
        return application;
    }

    [Fact]
    public void Key_IgnoresCaseOrderAndTrailingMarks_ButNotMeaning()
    {
        var key = SavedAnswer.KeyOf(Radio("Готовы к офису?", null, "Да", "Нет"));

        Assert.Equal(key, SavedAnswer.KeyOf(Radio("готовы  к офису:", null, "нет", "ДА")));
        Assert.NotEqual(key, SavedAnswer.KeyOf(Radio("Готовы к офису?", null, "Да", "Нет", "Гибрид")));
        Assert.NotEqual(key, SavedAnswer.KeyOf(Radio("Готовы к офису?", "Нет", "Да", "Нет")));
        Assert.NotEqual(key, SavedAnswer.KeyOf(Text("Готовы к офису?")));
        Assert.NotEqual(SavedAnswer.KeyOf(Text("Сколько лет на C?")), SavedAnswer.KeyOf(Text("Сколько лет на C#?")));
        Assert.NotEqual(SavedAnswer.KeyOf(Text("Опыт на C")), SavedAnswer.KeyOf(Text("Опыт на C++")));
    }

    [Theory]
    [InlineData("Зарплатные ожидания?", true)]
    [InlineData("Есть ли опыт работы с базами данных?", true)]
    [InlineData("В каком городе вы живёте?", true)]
    [InlineData("Почему хотите работать у нас?", false)]
    [InlineData("Чем вас заинтересовала вакансия?", false)]
    [InlineData("Вы принимаете это условие?", false)]
    [InlineData("Подходит ли вам данный график?", false)]
    [InlineData("Что вы знаете об ACME?", false)]
    [InlineData("Why do you want to join our team?", false)]
    public void Reusable_SkipsQuestionsAboutEmployer(string text, bool reusable) =>
        Assert.Equal(reusable, SavedAnswer.Reusable(Application(Text(text))).Count == 1);

    [Fact]
    public void Reusable_SkipsCompanyInAnswer_UnknownAndRepeated_KeepsIndexes()
    {
        var application = Application(
            Text("Комментарий", "первый"),
            Text("О себе", "Давно слежу за Acme"),
            VacancyQuestion.Create("Файл", QuestionType.Unknown, []),
            Text("Комментарий", "второй"),
            Text("Город?", "Тверь"));

        Assert.Equal([4], SavedAnswer.Reusable(application).Select(x => x.Index));
    }

    [Fact]
    public void Stale_SalaryAndDatesSooner_ConfirmRenews()
    {
        var salary = SavedAnswer.Create(Guid.NewGuid(), Text("Зарплатные ожидания?", "от 250 000"), Now);
        var start = SavedAnswer.Create(Guid.NewGuid(), Text("Когда готовы выйти?", "через 2 недели"), Now);
        var city = SavedAnswer.Create(Guid.NewGuid(), Text("Город?", "Тверь"), Now);

        Assert.Equal((false, false, false), (salary.IsStale(Now.AddDays(30)), start.IsStale(Now.AddDays(30)), city.IsStale(Now.AddDays(180))));
        Assert.Equal((true, true, true), (salary.IsStale(Now.AddDays(31)), start.IsStale(Now.AddDays(31)), city.IsStale(Now.AddDays(181))));

        salary.Confirm(Text("зарплатные ожидания", "от 300 000"), Now.AddDays(40));
        Assert.False(salary.IsStale(Now.AddDays(60)));
        Assert.Equal(["от 300 000"], salary.Answer);
        Assert.Throws<DomainException>(() => salary.Confirm(Text("Город?", "Тверь"), Now));
    }

    [Fact]
    public void Change_ChecksOptions_KeepsOwnText()
    {
        var question = Radio("Откуда узнали?", "Другое", "Друзья", "Другое");
        question.SetAnswer(["Друзья"]);
        var saved = SavedAnswer.Create(Guid.NewGuid(), question, Now);

        saved.Change(["другое: DotNext"], Now.AddDays(1));
        Assert.Equal(["Другое: DotNext"], saved.Answer);
        Assert.Equal(Now.AddDays(1), saved.ConfirmedAt);
        Assert.Throws<DomainException>(() => saved.Change(["Реклама"], Now));
        Assert.Throws<DomainException>(() => saved.Change([], Now));
        Assert.Throws<DomainException>(() => saved.Change(["Другое: " + new string('а', SavedAnswer.MaxAnswer)], Now));
        Assert.Equal(["Другое: DotNext"], saved.Answer);
    }
}
