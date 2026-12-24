// Одноразовая проверка промптов: dotnet run -- input.json report.md [id,id]. Базу и LLM берёт из окружения (ConnectionStrings__Default, Llm__*)
using System.Text; using System.Text.Json;
using HhAutoApplier.Application; using HhAutoApplier.Application.Abstractions; using HhAutoApplier.Application.Commands.Llm;
using HhAutoApplier.Domain.Applications; using HhAutoApplier.Domain.Candidates; using HhAutoApplier.Domain.Resumes; using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Services; using HhAutoApplier.Domain.Vacancies;
using HhAutoApplier.Infrastructure; using HhAutoApplier.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore; using Microsoft.Extensions.Hosting;
var input = JsonDocument.Parse(File.ReadAllText(args[0])).RootElement;
var only = args.Length > 2 ? args[2].Split(',') : null;
string? S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
string[] L(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetString()!).ToArray() : [];
var b = WebApplication.CreateBuilder();
b.Services.AddHttpContextAccessor(); b.Services.AddAuthentication(); b.Services.AddDataProtection(); b.Services.AddApplication(); b.Services.AddInfrastructure(b.Configuration);
foreach (var d in b.Services.Where(d => d.ServiceType == typeof(IHostedService)).ToList()) b.Services.Remove(d);
// Лимит Groq — 8000 токенов в минуту вместе с запасом на ответ: между запросами к нему пауза
var real = b.Services.Last(d => d.ServiceType == typeof(ILlmClient)); b.Services.Remove(real);
b.Services.AddSingleton<ILlmClient>(sp => new Paced(() => (ILlmClient)real.ImplementationFactory!(sp)));
var app = b.Build();
var now = DateTimeOffset.UtcNow;
using (var s = app.Services.CreateScope())
{
    var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.GetDbConnection() is not { DataSource: var host, Database: "probe" } || !(host.Contains("probe-db") || host.Contains("127.0.0.1"))) throw new InvalidOperationException("Только одноразовая база probe");
    await db.Database.EnsureDeletedAsync(); await db.Database.MigrateAsync();
    var user = new HhAutoApplier.Infrastructure.Identity.AppUser { UserName = "probe@test.local", Email = "probe@test.local", NormalizedUserName = "PROBE@TEST.LOCAL", NormalizedEmail = "PROBE@TEST.LOCAL" };
    db.Users.Add(user); await db.SaveChangesAsync();
    var resumes = input.GetProperty("resumes").EnumerateArray().Select(r => ResumeProfile.Create(S(r, "name")!, S(r, "match") ?? "x", L(r, "keywords"), S(r, "summary"), S(r, "template"), user.Id)).ToList();
    db.Resumes.AddRange(resumes);
    var p = input.GetProperty("profile"); var profile = CandidateProfile.Create(user.Id);
    profile.Update(S(p, "general"), p.GetProperty("skills").EnumerateArray().Select(x => new SkillFact { Skill = S(x, "skill")!, Facts = S(x, "facts")! }));
    db.CandidateProfiles.Add(profile); await db.SaveChangesAsync();
    foreach (var v in input.GetProperty("vacancies").EnumerateArray().Where(v => only is null || only.Contains(S(v, "id"))))
    {
        var vac = Vacancy.Create(S(v, "id")!, S(v, "title")!, "https://hh.ru/vacancy/" + S(v, "id"), "probe", now);
        vac.UpdateCard(S(v, "company"), null, null, null, null, now); vac.UpdateDetails(S(v, "title"), S(v, "description")!, L(v, "stack"));
        var a = JobApplication.Create(vac, user.Id, now);
        a.Evaluate(new VacancyEvaluator(), new FilterRules(), resumes, now, awaitLlm: true);
        db.Vacancies.Add(vac); db.JobApplications.Add(a);
    }
    await db.SaveChangesAsync();
}
async Task<object> Run<H>(Func<H, Task<object>> f) where H : notnull { using var s = app.Services.CreateScope(); return await f(s.ServiceProvider.GetRequiredService<H>()); }
var pause = int.Parse(Environment.GetEnvironmentVariable("PROBE_WAIT") ?? "65");
var rounds = int.Parse(Environment.GetEnvironmentVariable("PROBE_ROUNDS") ?? "6");
for (var i = 0; i < rounds; i++)
{
    var before = await Calls();
    object[] steps =
    [
        await Run<EvaluatePendingVacanciesCommandHandler>(async h => (await h.Handle(new EvaluatePendingVacanciesCommand { Limit = 20 })).Value),
        await Run<WriteCoverLettersCommandHandler>(async h => (await h.Handle(new WriteCoverLettersCommand { Limit = 20 })).Value),
        await Run<AnswerLetterRequestsCommandHandler>(async h => (await h.Handle(new AnswerLetterRequestsCommand { Limit = 20 })).Value),
    ];
    foreach (var step in steps) Console.WriteLine($"{DateTime.UtcNow:HH:mm} {step}");
    // Провайдер остановил — ждём и продолжаем; ни остановки, ни новых запросов — всё сделано
    var stopped = steps.Any(x => !x.ToString()!.Contains("StoppedBy =  }"));
    await Report();
    if (!stopped && await Calls() == before) break;
    // Ключ не принят — ждать нечего
    if (steps.Any(x => x.ToString()!.Contains("401"))) { Console.WriteLine("Ключ LLM отклонён, проба остановлена"); break; }
    if (stopped) await Task.Delay(TimeSpan.FromSeconds(pause));
}
async Task<int> Calls() { using var s = app.Services.CreateScope(); return await s.ServiceProvider.GetRequiredService<AppDbContext>().LlmCalls.CountAsync(); }
async Task Report()
{
    using var s = app.Services.CreateScope(); var db = s.ServiceProvider.GetRequiredService<AppDbContext>(); var o = new StringBuilder();
    var old = input.GetProperty("vacancies").EnumerateArray().ToDictionary(v => S(v, "id")!, v => S(v, "oldLetter"));
    foreach (var a in await db.JobApplications.Include(a => a.Vacancy).ToListAsync())
    {
        o.AppendLine($"## {a.VacancyId} {a.Vacancy.Title} — {a.Vacancy.Company}\nСтатус {a.Status}: {a.StatusReason}\nПросьбы {a.LetterRequestsState}:");
        foreach (var r in a.LetterRequests) o.AppendLine($"- {r.Type} закрыта={r.Closed} «{r.Text}»");
        o.AppendLine($"\n### Было\n{old[a.VacancyId]}\n\n### Стало ({a.CoverLetterModel})\n{a.CoverLetter}\n\n### Вызовы");
        foreach (var c in await db.LlmCalls.Where(c => c.VacancyId == a.VacancyId).OrderBy(c => c.Id).ToListAsync())
        {
            o.AppendLine($"- {c.Purpose} {c.Model} токены {c.PromptTokens}+{c.CompletionTokens} ошибка: {c.Error ?? "нет"}");
            if (c.Purpose != "vacancy-evaluation") o.AppendLine($"  ответ: {c.Response?.Replace("\n", " / ")}");
        }
        o.AppendLine();
    }
    File.WriteAllText(args[1], o.ToString());
}

class Paced(Func<ILlmClient> real) : ILlmClient
{
    static readonly int Gap = int.Parse(Environment.GetEnvironmentVariable("PROBE_GAP") ?? "50");
    DateTimeOffset _next = DateTimeOffset.MinValue;
    public bool IsConfigured => real().IsConfigured;
    public async Task<LlmResult> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        if (request.Purpose is "vacancy-evaluation" or "letter-requests") return await real().CompleteAsync(request, ct);
        if (_next - DateTimeOffset.UtcNow is { Ticks: > 0 } wait) await Task.Delay(wait, ct);
        try { return await real().CompleteAsync(request, ct); }
        finally { _next = DateTimeOffset.UtcNow.AddSeconds(Gap); }
    }
}
