using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Candidates;
using HhAutoApplier.Domain.Dialogs;
using HhAutoApplier.Domain.Links;
using HhAutoApplier.Domain.Llm;
using HhAutoApplier.Domain.Notifications;
using HhAutoApplier.Domain.Organizations;
using HhAutoApplier.Domain.Resumes;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Telegram;
using HhAutoApplier.Domain.Users;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace HhAutoApplier.Application.Abstractions;

public interface IAppDbContext
{
    DbSet<Vacancy> Vacancies { get; }

    DbSet<JobApplication> JobApplications { get; }

    DbSet<SearchProfile> Searches { get; }

    DbSet<ResumeProfile> Resumes { get; }

    DbSet<CandidateProfile> CandidateProfiles { get; }

    DbSet<SavedAnswer> SavedAnswers { get; }

    DbSet<LlmCall> LlmCalls { get; }

    DbSet<UserLlmSettings> UserLlmSettings { get; }

    DbSet<ApiToken> ApiTokens { get; }

    DbSet<TelegramChat> TelegramChats { get; }

    DbSet<Notification> Notifications { get; }

    DbSet<NotificationSettings> NotificationSettings { get; }

    DbSet<WebPushSubscription> WebPushSubscriptions { get; }

    DbSet<EmployerMessage> EmployerMessages { get; }

    DbSet<ChatMessage> ChatMessages { get; }

    DbSet<LinkOutage> LinkOutages { get; }

    DbSet<OrganizationProfile> OrganizationProfiles { get; }

    // Сброс отслеживания после неудачного сохранения (сбор продолжает со следующего поиска)
    ChangeTracker ChangeTracker { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}
