using HhAutoApplier.Application.Llm;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Tests;

// Проверка кодом, что письмо и ответы на просьбы не звучат как шаблон нейросети (решение владельца 2026-12-23)
public class LetterStyleTests
{
    [Theory]
    [InlineData("Меня заинтересовала ваша вакансия.", "Меня заинтересовала")]
    [InlineData("Буду рад обсудить детали.", "Буду рад")]
    [InlineData("Настроил кэш, что позволило ускорить ответ.", "что позволило")]
    [InlineData("Перенёс отчёты, обеспечивая стабильность.", "обеспечивая")]
    [InlineData("Успешно перенёс отчёты.", "Успешно")]
    [InlineData("Готов ответить на вопросы.", "Готов ответить на")]
    public void Cliches_are_named(string text, string cliche) =>
        Assert.Contains(LetterStyle.Problems(text, 1000), p => p.Contains(cliche, StringComparison.Ordinal));

    [Fact]
    public void Same_scheme_paragraphs_and_lists_are_named()
    {
        // Черновик, в котором владелец узнал нейросеть
        const string labels = "Потеря данных. У базы нет тома.\n\nВзлом. Порты открыты наружу.\n\nОстановка. Магазин гаснет при выкладке.";

        Assert.Contains("абзацы начинаются с ярлыков", LetterStyle.Problems(labels, 1000));
        Assert.Contains("список вместо обычного текста", LetterStyle.Problems("Делал такое:\n- отчёты\n- выгрузки", 1000));
        Assert.Contains(LetterStyle.Problems("Настроил сборку. Настроил выкладку. Настроил бэкапы.", 1000), p => p.StartsWith("три предложения подряд", StringComparison.Ordinal));
        Assert.Contains(LetterStyle.Problems("Работал с Docker, Redis, Kafka, RabbitMQ, PostgreSQL.", 1000), p => p.Contains("технологий подряд", StringComparison.Ordinal));
    }

    [Fact]
    public void Plain_human_text_passes()
    {
        const string text = "Здравствуйте! Я бэкенд-разработчик на C#, коммерческого опыта чуть больше трёх лет. Docker и деплой через GitLab CI настраивал по работе, " +
            "а дома держу свой сервер на Debian.\n\nПосмотрел ваш конфиг. Больше всего смутила база без тома: после выкладки она поднимется пустой, и магазин останется без данных.\n\n" +
            "С уважением,\nИван\nTelegram: @ivan";

        Assert.Empty(LetterStyle.Problems(text, 1100));
    }

    private static Vacancy Card(string description)
    {
        var vacancy = Vacancy.Create("1", "DevOps", "https://hh.ru/vacancy/1", "dotnet", new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
        vacancy.UpdateDetails("DevOps", description, []);
        return vacancy;
    }

    [Fact]
    public void Task_answer_may_use_vacancy_figures_but_candidate_answer_may_not()
    {
        var vacancy = Card("ports: 3306, Redis");
        const string text = "Порт 3306 открыт наружу, его надо убрать.";

        Assert.Empty(LetterAnswering.Problems(new LetterAnswer(text, Task: true), "Опыт на C#", vacancy));
        Assert.NotEmpty(LetterAnswering.Problems(new LetterAnswer(text, Task: false), "Опыт на C#", vacancy));
    }

    [Theory]
    [InlineData("Мой ник @stranger.")]
    [InlineData("Код на github.com/stranger/repo, посмотрите.")]
    [InlineData("Пишите на stranger@mail.example.")]
    public void Links_and_contacts_come_only_from_facts(string text)
    {
        Assert.NotEmpty(LetterAnswering.Problems(new LetterAnswer(text, Task: false), "github.com/ivan/repo, @ivan", Card("")));
        Assert.Empty(LetterAnswering.Problems(new LetterAnswer("Код на github.com/ivan/repo, ник @ivan.", Task: false), "github.com/ivan/repo, @ivan", Card("")));
    }

    [Fact]
    public void Answers_are_read_by_number()
    {
        var answers = LetterAnswering.Parse(
            """{"answers":[{"number":"1","kind":"task","answer":"Ответ"},{"number":2,"answer":null},{"number":7,"answer":"лишний"}]}""", [1, 2])!;

        Assert.Equal(new LetterAnswer("Ответ", true), answers[1]);
        Assert.Null(answers[2]);
        Assert.Equal(2, answers.Count);
        Assert.Null(LetterAnswering.Parse("не JSON", [1]));
    }
}
