using System.Net.Http.Json;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Commands.Collecting;
using HhAutoApplier.Application.Telegram;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Vacancies;
using HhAutoApplier.Infrastructure.Identity;
using HhAutoApplier.Infrastructure.Links;
using HhAutoApplier.Infrastructure.Llm;
using HhAutoApplier.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;

namespace HhAutoApplier.Tests.Api;

// API целиком в памяти теста поверх настоящего Postgres 17 в контейнере: миграции, JSON-колонки, text[] — как в бою.
// hh.ru не используется: источник вакансий подменён, фоновый сбор не стартует
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{

    public const string AdminEmail = "admin@test.local";

    public const string AdminPassword = "admin-password-1";

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public FakeVacancySource Source { get; } = new();

    // Второй сайт (#32): по умолчанию поиски его не выбирают
    public FakeVacancySource Habr { get; } = new(VacancySites.Habr, "fake-habr");

    public FakeLlmClient Llm { get; } = new();

    public FakeTelegramBot Telegram { get; } = new();

    public FakeOrganizationSearch Organizations { get; } = new();

    public bool CheckLetters
    {
        set => Services.GetRequiredService<IOptions<LlmOptions>>().Value.CheckLetters = value;
    }

    public async Task InitializeAsync() => await _db.StartAsync();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _db.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Default", _db.GetConnectionString());
        builder.UseSetting("Admin:Email", AdminEmail);
        builder.UseSetting("Admin:Password", AdminPassword);
        builder.UseSetting("Hh:Enabled", "false");
        // Тесты входят десятками в минуту с одного адреса; само ограничение проверяет LoginProtectionTests
        builder.UseSetting("Auth:LoginRequestsPerMinute", "100000");
        builder.UseSetting("Collector:CollectOnStartup", "false");
        builder.UseSetting("Collector:IntervalMinutes", "10080");
        builder.UseSetting("Collector:DelayMinMs", "0");
        builder.UseSetting("Collector:DelayMaxMs", "0");
        builder.UseSetting("Collector:BlockPauseSeconds", "0");
        // Второй запрос на каждое письмо (#134) включают тесты, которые его проверяют: остальные считают вызовы LLM
        builder.UseSetting("Llm:CheckLetters", "false");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IVacancySource>();
            services.AddSingleton<IVacancySource>(Source);
            services.AddSingleton<IVacancySource>(Habr);
            // Подключения сервера для выбора пользователем (#107): два выдуманных, ключей нет
            services.RemoveAll<ILlmConnections>();
            services.AddSingleton<ILlmConnections>(new FakeLlmConnections());
            services.RemoveAll<ILlmClient>();
            services.AddSingleton<ILlmClient>(Llm);
            services.RemoveAll<IOrganizationSearch>();
            services.AddSingleton<IOrganizationSearch>(Organizations);
            services.RemoveAll<ITelegramBot>();
            services.AddSingleton<ITelegramBot>(Telegram);
            // LLM-проходы тесты вызывают явно: фоновый проход раз в минуту забирал бы ответы FakeLlm
            services.Remove(services.Single(d => d.ImplementationType == typeof(LlmPipelineHostedService)));
            // Проверку связи тесты подают в обработчик сами: настоящая ходила бы в интернет (#132)
            services.Remove(services.Single(d => d.ImplementationType == typeof(LinkMonitorHostedService)));
            // Блокировка и смена пароля обрывают сессию сразу, а не через минуту
            services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
        });
    }

    // Клиент администратора: вход по паролю (cookie) при первом запросе — уже после ResetAsync, когда учётка пересоздана
    public HttpClient CreateApiClient() => CreateLoggedInClient(AdminEmail, AdminPassword);

    // Клиент с входом по паролю при первом запросе; cookie сессии сохраняются между запросами
    public HttpClient CreateLoggedInClient(string email, string password) =>
        CreateDefaultClient(new Uri("http://localhost"), new LoginHandler(email, password), new CookieContainerHandler());

    // Клиент как у расширения: персональный токен администратора в X-Api-Key (роль User). Токен выпускается при первом
    // запросе — уже после ResetAsync, когда учётка пересоздана
    public HttpClient CreateTokenClient() =>
        CreateDefaultClient(new Uri("http://localhost"), new TokenHandler(CreateApiClient()));

    // Чистая база перед каждым тестом: начальные резюме — как после первого старта
    public async Task ResetAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync("""TRUNCATE "Vacancies", "Searches", "Resumes", "LlmCalls", "ApiTokens", "LinkOutages", "AspNetUsers", "AspNetRoles" RESTART IDENTITY CASCADE""");
        await DbSeeder.SeedAsync(db);
        await IdentitySeeder.SeedAsync(scope.ServiceProvider);
        Source.Reset();
        Habr.Reset();
        Llm.Reset();
        Organizations.Reset();
        CheckLetters = false;
        Services.GetRequiredService<DeepPasses>().Clear();
        Telegram.Configured = false;
        // Ограничение ответов незнакомцам (#118) живёт в памяти: тесты переиспользуют одни и те же чаты
        Services.GetRequiredService<BotStrangerThrottle>().Clear();
        Services.GetRequiredService<LoginThrottle>().Clear();
    }

    // Импорт ждёт подтверждения карточки (#55). Для тестов оценки, писем и очереди источник подтверждает ждущие карточки
    // как есть, по лимиту за проход — столько сборов, сколько нужно; само подтверждение проверяет ImportConfirmationTests
    public async Task ConfirmImportedAsync()
    {
        var waiting = await WithDbAsync(db => db.JobApplications.AsNoTracking()
            .Where(a => a.Status == VacancyStatus.New && a.Vacancy.Imported).Select(a => a.Vacancy).Distinct().ToListAsync());
        Source.ConfirmAsIs(waiting);

        var admin = CreateApiClient();
        for (var pass = 0; pass <= waiting.Count / 20; pass++)
            (await admin.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
    }

    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}

// Перед первым запросом клиента входит по паролю; ответ входа проверяется, чтобы тест падал с понятной причиной
public sealed class LoginHandler(string email, string password) : DelegatingHandler
{
    private bool _loggedIn;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!_loggedIn)
        {
            var login = new HttpRequestMessage(HttpMethod.Post, new Uri(request.RequestUri!, "/api/auth/login"))
            {
                Content = JsonContent.Create(new { email, password }),
            };
            var response = await base.SendAsync(login, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Вход {email} не удался: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(ct)}");

            _loggedIn = true;
        }

        return await base.SendAsync(request, ct);
    }
}

// Перед первым запросом выпускает токен через клиент с входом по паролю и дальше шлёт его в X-Api-Key
public sealed class TokenHandler(HttpClient issuer) : DelegatingHandler
{
    private string? _token;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (_token is null)
        {
            var response = await issuer.PostAsJsonAsync("/api/tokens", new { name = "тест" }, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Токен не выпущен: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(ct)}");

            _token = (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct)).GetProperty("value").GetString();
        }

        request.Headers.Add("X-Api-Key", _token);
        return await base.SendAsync(request, ct);
    }
}

// Источник вакансий для тестов сбора: отдаёт заданные карточки или «блокируется», как hh.ru при капче
public sealed class FakeVacancySource(string key = VacancySites.Hh, string name = "fake") : IVacancySource
{
    private readonly List<(string Id, string Title, string Description, bool Listed, int Page, int? SalaryFrom)> _cards = [];

    private readonly Dictionary<string, Vacancy> _asIs = [];

    // Страницы вакансии нет (404)
    public HashSet<string> NoDetails { get; } = [];

    // Вакансия в архиве: страница открывается как обычно
    public HashSet<string> ArchivedPages { get; } = [];

    // Отклик только на сайте работодателя (#94)
    public HashSet<string> ExternalPages { get; } = [];

    // То же видно уже в выдаче: страницу загружать незачем
    public HashSet<string> ExternalCards { get; } = [];

    // Страница отвечает 5xx
    public HashSet<string> ErrorPages { get; } = [];

    public bool Blocked { get; set; }

    // Страница этой вакансии отвечает капчей: LoadDetailsAsync — SourceBlockedException
    public HashSet<string> BlockedDetails { get; } = [];

    // Требуемый опыт со страницы вакансии (#72)
    public Dictionary<string, string> WorkExperience { get; } = [];

    public Dictionary<string, (string Region, string Format)> RegionalCards { get; } = [];

    // Число откликов в выдаче и на странице вакансии (#148)
    public Dictionary<string, int> SearchResponses { get; } = [];

    public Dictionary<string, int> PageResponses { get; } = [];

    // Пока грузится страница вакансии: действие пользователя в это время
    public Func<string, Task>? WhileLoadingDetails { get; set; }

    // Задан — поиск ждёт, пока тест его не отпустит: проход сбора остаётся «идущим»
    public TaskCompletionSource? Hold { get; set; }

    public int DetailsLoaded { get; private set; }

    public string Key => key;

    public string Name => name;

    public int Searches { get; private set; }

    public void Add(string id, string title, string description, int page = 0) => _cards.Add((id, title, description, true, page, null));

    // Вакансия есть на hh.ru, но в выдачу поисков не попадает: доступна только по странице вакансии
    public void AddUnlisted(string id, string title, string description, int? salaryFrom = null) =>
        _cards.Add((id, title, description, false, 0, salaryFrom));

    // Страница вакансии отдаёт те же данные, что уже в карточке; DetailsLoaded не считается — это подготовка теста
    public void ConfirmAsIs(IEnumerable<Vacancy> vacancies)
    {
        foreach (var vacancy in vacancies)
            _asIs[vacancy.Id] = vacancy;
    }

    public void Reset()
    {
        _cards.Clear();
        _asIs.Clear();
        NoDetails.Clear();
        ArchivedPages.Clear();
        ExternalPages.Clear();
        ExternalCards.Clear();
        ErrorPages.Clear();
        BlockedDetails.Clear();
        WorkExperience.Clear();
        RegionalCards.Clear();
        SearchResponses.Clear();
        Total = null;
        PartsRequested.Clear();
        OnlyInPart.Clear();
        PageResponses.Clear();
        WhileLoadingDetails = null;
        Blocked = false;
        Hold = null;
        DetailsLoaded = 0;
        Searches = 0;
    }

    public void ResetCounters() => DetailsLoaded = 0;

    public int ResultLimit => 2000;

    // Сколько «нашлось» по запросу целиком и какие части выдачи запрашивались (#161)
    public int? Total { get; set; }

    public List<string> PartsRequested { get; } = [];

    public IReadOnlyList<SearchPart> Parts(SearchProfile search) => [new("часть 1", "0"), new("часть 2", "1")];

    // Карточка только в этой части выдачи: в запросе целиком её не видно
    public Dictionary<string, string> OnlyInPart { get; } = [];

    public async Task<SearchPage> SearchAsync(SearchProfile search, int page, SearchPart? part, CancellationToken ct)
    {
        Searches++;
        if (part is not null)
            PartsRequested.Add($"{part.Params}:{page}");

        if (Hold is { } hold)
            await hold.Task.WaitAsync(ct);

        if (Blocked)
            throw new SourceBlockedException(Name, "капча");

        return new SearchPage(_cards.Where(c => c.Listed && c.Page == page && (!OnlyInPart.TryGetValue(c.Id, out var only) || only == part?.Params))
            .Select(c =>
            {
                var v = Vacancy.Create(c.Id, c.Title, "", search.Name, DateTimeOffset.UtcNow, source: Key);
                v.RecordResponses(SearchResponses.TryGetValue(c.Id, out var n) ? n : null, DateTimeOffset.UtcNow);
                return v;
            }).ToList(), part is null ? Total : null, ExternalCards);
    }

    // Как HhWebSource: страница вакансии даёт и название, и описание, и зарплату
    public async Task<VacancyPageState> LoadDetailsAsync(Vacancy vacancy, CancellationToken ct)
    {
        if (_asIs.TryGetValue(vacancy.Id, out var same))
        {
            vacancy.UpdateCard(same.Company, same.Area, same.Salary, same.WorkFormat, same.HasTest, same.PublishedAt);
            vacancy.UpdateDetails(same.Title, same.Description, same.Stack);
            return VacancyPageState.Available;
        }

        DetailsLoaded++;
        if (BlockedDetails.Contains(vacancy.Id))
            throw new SourceBlockedException(Name, "капча");

        if (WhileLoadingDetails is { } action)
            await action(vacancy.Id);

        if (ErrorPages.Contains(vacancy.Id))
            return VacancyPageState.TemporaryError;

        var card = _cards.FirstOrDefault(c => c.Id == vacancy.Id);
        if (card.Id is null || NoDetails.Contains(vacancy.Id))
            return VacancyPageState.Unavailable;

        vacancy.UpdateCard(null, null, Salary.From(card.SalaryFrom, null, card.SalaryFrom is null ? null : "RUR"), null, null, null);
        if (RegionalCards.TryGetValue(vacancy.Id, out var regional))
            vacancy.UpdateCard("Acme", regional.Region, null, regional.Format, null, null);
        vacancy.UpdateDetails(card.Title, card.Description, [], WorkExperience.GetValueOrDefault(vacancy.Id));
        vacancy.RecordResponses(PageResponses.TryGetValue(vacancy.Id, out var responses) ? responses : null, DateTimeOffset.UtcNow);
        return ArchivedPages.Contains(vacancy.Id) ? VacancyPageState.Archived
            : ExternalPages.Contains(vacancy.Id) ? VacancyPageState.External : VacancyPageState.Available;
    }
}

// LLM для тестов: по умолчанию не настроена, как без LLM_API_KEY; ответы — по очереди из Answers
public sealed class FakeLlmConnections : ILlmConnections
{
    public const string Fast = "groq-fast";

    public const string Giga = "gigachat";

    public IReadOnlyList<LlmConnectionStatus> Named() =>
    [
        new(Fast, "openai", "openai/gpt-oss-20b", true, null, null, 3, 300),
        new(Giga, "gigachat", "GigaChat-2-Max", true, DateTimeOffset.UtcNow.AddMinutes(5), "провайдер ограничил частоту запросов", 10, 0),
    ];

    public LlmConnectionStatus DefaultFor(string task) => new("main", "openai", "openai/gpt-oss-120b", true, null, null, 0, 300);

    public bool Exists(string name) => Named().Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
}

public sealed class FakeLlmClient : ILlmClient
{
    public Queue<string> Answers { get; } = new();

    public bool Configured { get; set; }

    // Ответы кончились — отказ «до запроса», как у настоящего клиента на паузе и лимите (#113); иначе — сбой провайдера
    public bool UnsentWhenEmpty { get; set; }

    public int Calls { get; private set; }

    // Запросы к LLM по порядку: что попало в промпт
    public List<LlmRequest> Requests { get; } = [];

    public bool IsConfigured => Configured;

    // Пока «LLM думает»: действие пользователя или второй проход в это время (#54)
    public Func<Task>? WhileThinking { get; set; }

    public void Reset()
    {
        Answers.Clear();
        WhileThinking = null;
        Configured = false;
        UnsentWhenEmpty = false;
        Calls = 0;
        Requests.Clear();
    }

    public async Task<LlmResult> CompleteAsync(LlmRequest request, CancellationToken ct = default)
    {
        if (!Configured)
            throw new LlmUnavailableException("LLM не настроена: задайте LLM_API_KEY");

        Calls++;
        Requests.Add(request);
        if (!Answers.TryDequeue(out var answer))
            throw new LlmUnavailableException("дневной лимит запросов исчерпан", notSent: UnsentWhenEmpty);

        if (WhileThinking is { } action)
            await action();
        return new LlmResult(answer, "fake-model", 100, 20);
    }
}

// Поиск о компаниях для тестов (#189): по умолчанию не настроен; ответы — по очереди, кончились — сбой провайдера
public sealed class FakeOrganizationSearch : IOrganizationSearch
{
    public Queue<OrganizationSearchAnswer> Answers { get; } = new();

    public List<OrganizationQuestion> Questions { get; } = [];

    public string Engine => OrganizationSearchOptions.Google;

    public Func<Task>? WhileSearching { get; set; }

    public bool IsConfigured { get; set; }

    public string Model => "gemini-test";

    public int UsedToday => Questions.Count;

    public int DailyLimit => 20;

    public void Reset()
    {
        Answers.Clear();
        Questions.Clear();
        WhileSearching = null;
        IsConfigured = false;
    }

    public async Task<OrganizationSearchAnswer> SearchAsync(OrganizationQuestion question, CancellationToken ct)
    {
        Questions.Add(question);
        if (WhileSearching is { } action)
            await action();
        return Answers.TryDequeue(out var answer) ? answer : throw new LlmUnavailableException("Gemini ответил 429");
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}

// Бот для тестов: по умолчанию не настроен, как без TELEGRAM_BOT_TOKEN. Транспорт (опрос и отправка) в тестах не запускается
public sealed class FakeTelegramBot : ITelegramBot
{
    public bool Configured { get; set; }

    public bool IsConfigured => Configured;

    public Task<string?> GetUsernameAsync(CancellationToken ct = default) => Task.FromResult<string?>("test_bot");
}
