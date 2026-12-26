using HhAutoApplier.Application.Llm;
using HhAutoApplier.Domain.Applications;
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

    [Fact]
    public void Polish_cuts_explaining_clause() =>
        Assert.Equal("Собрал дашборды в Grafana.", LetterStyle.Polish("Собрал дашборды в Grafana, которые позволяют быстро обнаруживать падения."));

    // Примеры — из прогона на настоящей модели 2026-12-23
    [Fact]
    public void Polish_removes_empty_words_and_keeps_facts_and_signature()
    {
        const string letter = "Здравствуйте!\nМеня заинтересовала ваша вакансия.\nСтроил Docker\u2011сети и деплой через GitLab, что позволило быстро поднимать стенды.  \n"
                              + "Опыт с SQL помогает эффективно решать такие задачи, так что готов быстро включиться в работу.\nБуду рад обсудить детали.\n\nС уважением,\nИван\n@ivan";

        Assert.Equal("Здравствуйте!\n\nСтроил Docker-сети и деплой через GitLab. Опыт с SQL помогает решать такие задачи.\n\nС уважением,\nИван\n@ivan",
            LetterStyle.Polish(letter));
    }

    [Theory]
    [InlineData("Здравствуйте!\n\nПишу на C#.\n\nПоследний год переносил API с PHP на .NET.\n\nС уважением,\nИван")]
    [InlineData("Ускоряя запросы, переписал индексы и убрал лишние JOIN.")]
    [InlineData("Буду рад обсудить.")]
    [InlineData("Поднял мониторинг, которым пользуется вся команда.")]
    public void Polish_leaves_the_rest(string letter) => Assert.Equal(letter, LetterStyle.Polish(letter));

    [Fact]
    public void Unconfirmed_sentences_are_cut_unless_letter_falls_apart()
    {
        const string letter = "Здравствуйте!\n\nНастраивал GitLab CI. Делал копии через restic. Веду свой сервер на Debian.\n\nС уважением,\nИван";

        Assert.Equal("Здравствуйте!\n\nНастраивал GitLab CI. Веду свой сервер на Debian.\n\nС уважением,\nИван", CoverLetterCheck.Cut(letter, ["копии через restic"]));
        Assert.Null(CoverLetterCheck.Cut(letter, ["копии через restic", "Настраивал GitLab CI"]));
        Assert.Null(CoverLetterCheck.Cut(letter, ["restic. Веду свой сервер"]));
        Assert.Null(CoverLetterCheck.Cut("Пишу на C#. Делал копии через restic. Поэтому сбоев не боюсь. Веду сервер.", ["копии через restic"]));
    }

    [Fact]
    public void Retold_resume_is_noticed()
    {
        Assert.Contains(LetterStyle.ResumeProblems("Здравствуйте!\n\nЯ C#/.NET backend-разработчик с более чем 3-летним опытом."), p => p.Contains("должность и стаж"));
        Assert.Contains(LetterStyle.ResumeProblems("Снизил нагрузку на 30%, время ответа до 70 мс, трафик на 40%."), p => p.Contains("цифр"));
        Assert.Contains(LetterStyle.ResumeProblems("Брал C#, PostgreSQL, Redis. Ещё RabbitMQ, Docker, GitLab. Потом PHP, Laravel, Kafka."), p => p.Contains("технологий"));
        Assert.Empty(LetterStyle.ResumeProblems("Здравствуйте!\n\nПереносил API с PHP на .NET, сервис при этом не останавливали."));
    }

    [Theory]
    [InlineData("Делал резервные копии через restic.", "restic")]
    [InlineData("Верстал страницы по макетам из Figma.", "Figma")]
    [InlineData("С Terraform пока не работал.", null)]
    [InlineData("У вас, судя по описанию, Magento.", null)]
    [InlineData("Пишу backend и API на C#, веду сервер на Debian.", null)]
    public void Names_outside_dictionary_need_facts(string letter, string? unknown) =>
        Assert.Equal(unknown is null ? [] : [unknown], CoverLetterClaims.Technologies(letter, "C#, свой сервер на Debian 13", Card("")));

    [Fact]
    public void Letter_prompt_hides_requests_answered_separately()
    {
        var vacancy = Card("Пишем на C#.\nНапишите в отклике,\n  почему вы подходите. Удалёнка.");
        var request = LetterRequest.Extracted(LetterRequestType.Other, "Напишите в отклике, почему вы подходите.", null, vacancy.Description);

        var text = CoverLetterWriting.BuildRequest(vacancy, null, null, [request]).Messages[^1].Content;

        Assert.DoesNotContain("почему вы подходите", text);
        Assert.Contains("Удалёнка", text);
    }

    // Прогон 2026-12-23: модель приписала кандидату Trivy и Terraform из вакансии
    [Fact]
    public void Vacancy_technologies_missing_in_facts_are_listed_and_cut()
    {
        var vacancy = Card("Нужны Docker, Terraform и Trivy. Команда: kubectl apply.");

        Assert.Equal(["Terraform", "Trivy"], CoverLetterClaims.Missing(vacancy, "Docker, GitLab CI"));
        Assert.Contains("Нет в фактах", CoverLetterWriting.BuildRequest(vacancy, null).Messages[^1].Content);
        Assert.Equal("Собирал образы в GitLab. Веду свой сервер.", CoverLetterClaims.Cut("Собирал образы в GitLab. Добавил проверку Trivy. Веду свой сервер.", ["Trivy"]));
    }

    // Прогон 2026-12-23: рассказ о сбое, которого не было, модель назвала разбором задания — сверка с профилем его не видела
    [Theory]
    [InlineData("Опишите самый серьёзный сбой, который вы разбирали.", "Упала база, помог бэкап.", true)]
    [InlineData("Найдите ошибки и как вы исправите каждую.", "У базы нет тома, данные пропадут. Добавить том.", false)]
    [InlineData("Найдите ошибки и как вы исправите каждую.", "Я бы вынес пароль из файла.", false)]
    [InlineData("Найдите ошибки в конфигурации.", "Я однажды восстановил такую базу из копии.", true)]
    public void Story_about_candidate_is_never_a_task(string request, string answer, bool candidate) =>
        Assert.Equal(candidate, LetterAnswering.AboutCandidate(new LetterAnswer(answer, Task: true),
            LetterRequest.Extracted(LetterRequestType.Other, request, null, request)));

    [Fact]
    public void Greeting_and_signature_come_from_template_when_model_lost_them()
    {
        const string template = "Здравствуйте!\n\nПишу на C#.\n\nС уважением,\nИван";

        Assert.Equal("Здравствуйте!\n\nПереносил API на .NET.\n\nС уважением,\nИван", LetterStyle.WithFrame("Переносил API на .NET.", template));
        Assert.Equal("Добрый день! Переносил API.\n\nС уважением,\nИ.", LetterStyle.WithFrame("Добрый день! Переносил API.\n\nС уважением,\nИ.", template));
        Assert.Equal("Переносил API.", LetterStyle.WithFrame("Переносил API.", null));
    }

    [Fact]
    public void Technical_answer_may_be_a_list()
    {
        const string text = "1. Нет тома – данные пропадут. Исправление – добавить том.\n2. Порт 3306 открыт – закрыть.";

        Assert.NotEmpty(LetterStyle.Problems(text, 500));
        Assert.Empty(LetterStyle.Problems(text, 500, technical: true));
    }

    // Проба 2026-12-24: сверка той же моделью пропустила сочинённый сбой
    [Theory]
    [InlineData("Однажды после обновления база не поднялась.")]
    [InlineData("Я восстанавливал базу из резервной копии.")]
    [InlineData("Прошлые задачи закрыты соглашением о неразглашении.")]
    public void Incident_must_be_in_profile(string text)
    {
        Assert.NotEmpty(LetterAnswering.Problems(new LetterAnswer(text, Task: false), "Свой сервер, бэкапы базы", Card("")));
        Assert.Empty(LetterAnswering.Problems(new LetterAnswer(text, Task: false), "Однажды восстановил базу после сбоя. Проекты под NDA.", Card("")));
        Assert.Empty(LetterAnswering.Problems(new LetterAnswer(text, Task: true), "Свой сервер", Card("")));
    }

    [Fact]
    public void Short_letter_is_thin_only_with_rich_profile()
    {
        const string letter = "Здравствуйте!\n\nПереносил API на .NET 8. Настраивал деплой.\n\nС уважением,\nИван";

        Assert.NotEmpty(CoverLetterWriting.Thin(letter, new string('ф', 2000)));
        Assert.Empty(CoverLetterWriting.Thin(letter, "Коротко"));
        Assert.Empty(CoverLetterWriting.Thin(letter.Replace("деплой.", "деплой. Веду сервер."), new string('ф', 2000)));
    }

    // Проба 2026-12-27: причину модель придумала
    [Fact]
    public void Invented_cause_is_cut_or_reported()
    {
        const string facts = "Настроил exchange-топологию, обработка с минут до 2–3 секунд. Убрал тяжёлые JOIN, добавил индексы";

        Assert.Equal("Обработка занимала минуты. Я настроил топологию.",
            CoverLetterWriting.WithoutCauses("Обработка занимала минуты из-за отсутствия нормальной маршрутизации. Я настроил топологию.", facts));
        Assert.Equal("Запросы тормозили из-за тяжёлых JOIN.", CoverLetterWriting.WithoutCauses("Запросы тормозили из-за тяжёлых JOIN.", facts));

        const string middle = "Занимался базой, где из-за отсутствия индексов росла нагрузка.";
        Assert.Equal(middle, CoverLetterWriting.WithoutCauses(middle, facts));
        Assert.Contains(CoverLetterWriting.StyleProblems(middle, facts), p => p.StartsWith("причины «из-за"));
    }

    [Fact]
    public void Arrow_in_facts_allows_range_in_words()
    {
        Assert.Empty(FactFigures.Unsupported("Точность выросла с 60% до 85%.", "Точность: 60% → 85%"));
        Assert.NotEmpty(FactFigures.Unsupported("Точность до 60%.", "Точность: 60% → 85%"));
    }
}
