using System.Text.Json.Serialization;
using HhAutoApplier.Api;
using HhAutoApplier.Api.Auth;
using HhAutoApplier.Application;
using HhAutoApplier.Infrastructure;
using HhAutoApplier.Infrastructure.Persistence;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddAuth();
builder.Services.AddLoginRateLimit(builder.Configuration);
builder.Services.AddTrustedProxy(builder.Configuration);
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi();
// CORS по умолчанию выключен: расширение ходит из service worker с host_permissions (Chrome CORS не проверяет),
// страницы backend — с того же адреса. Чужой источник — только явно: Cors:Origins (CORS_ORIGINS через запятую), например chrome-extension://<id>
var corsOrigins = (builder.Configuration["Cors:Origins"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

await app.Services.InitializeDatabaseAsync();

// Первым: от схемы и адреса клиента зависят cookie, HSTS и ограничение частоты входа
app.UseForwardedHeaders();
// Снаружи остальных: в журнал попадает итоговый статус, в том числе 409 и 500 (#184)
app.UseMiddleware<RequestLog>();
app.UseHsts();
app.UseSecurityHeaders();
app.UseMiddleware<HhAutoApplier.Api.ConcurrencyConflictMiddleware>();
app.UseCors();
// Веб-интерфейс (wwwroot, сборка web/) — без входа: данных в страницах нет, вход они спрашивают сами (WebInterface.cs)
app.UseWebInterface();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

// Документация API — только после входа (#174): политика по умолчанию требует вошедшего
app.MapOpenApi();
app.MapScalarApiReference();
// Без входа: проверка живости
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapControllers();
// Пути разделов веба (/vacancies, /kit/frame) — index.html; после API, неизвестный /api/... — 404
app.MapWebInterface();

app.Run();

public partial class Program;