using LibrusNotifier.Calendar;
using LibrusNotifier.Data;
using LibrusNotifier.Diagnostics;
using LibrusNotifier.Librus;
using LibrusNotifier.Logging;
using LibrusNotifier.Mail;
using LibrusNotifier.Reporting;
using LibrusNotifier.Timing;
using Microsoft.EntityFrameworkCore;

namespace LibrusNotifier.Processing;

/// <summary>
/// Wysyła oczekujące powiadomienia, od najstarszych, najwyżej <see cref="MaxMailsPerCycle"/> maili na cykl (łącznie dla grup).
/// Znacznik „wysłano” jest zapisywany dopiero po udanej wysyłce; pozostałe czekają na kolejne pingi.
/// Z <paramref name="diagnostics"/> każdy mail dostaje w stopce linię stanu technicznego.
/// </summary>
public sealed class NotificationDispatcher(IMailSender sender, IReadOnlyList<string> parentRecipients, IReadOnlyList<string> studentRecipients,
    AdminReporter admin, Clock clock, IAppLog log, DailyStats stats, SchoolCalendar? calendar = null, DiagnosticsCollector? diagnostics = null)
{
    public const int MaxMailsPerCycle = 20;

    public async Task<int> DispatchAsync(NotifierDbContext db, CancellationToken cancellationToken)
    {
        var pending = await db.Notifications
            .Include(n => n.Element)
            .Where(n => n.Status == NotificationStatus.Pending)
            .OrderBy(n => n.Element.FirstSeenUtc).ThenBy(n => n.ElementId).ThenBy(n => n.Id)
            .ToListAsync(cancellationToken);
        if (pending.Count == 0) return 0;

        // Elementy powiązane (poprzedni termin / możliwe przeniesienie) do maili o zmianie terminu i usunięciu.
        var relatedIds = pending.Where(n => n.RelatedElementId is not null).Select(n => n.RelatedElementId!.Value).Distinct().ToList();
        var related = relatedIds.Count == 0
            ? []
            : await db.Elements.AsNoTracking().Where(e => relatedIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, cancellationToken);

        // Oceny i znaczniki pobrań list do raportu pod powiadomieniem o ocenie; wczytywane dopiero przy pierwszej takiej ocenie.
        List<ElementEntity>? grades = null;
        List<BaselineEntity>? baselines = null;

        var attempts = 0;
        var sent = 0;
        foreach (var notification in pending)
        {
            var recipients = notification.Group == RecipientGroup.Parents ? parentRecipients : studentRecipients;
            if (recipients.Count == 0)
            {
                notification.Status = NotificationStatus.Skipped;
                notification.LastError = "Brak adresów odbiorców tej grupy.";
                await db.SaveChangesAsync(CancellationToken.None);
                continue;
            }
            if (attempts >= MaxMailsPerCycle) break;
            attempts++;

            IReadOnlyList<ElementEntity>? subjectGrades = null;
            if (notification.Element.Type == ElementTypes.Grade && notification.Kind == NotificationKind.New)
            {
                grades ??= await db.Elements.AsNoTracking().Where(e => e.Type == ElementTypes.Grade).ToListAsync(cancellationToken);
                baselines ??= await db.Baselines.AsNoTracking().ToListAsync(cancellationToken);
                subjectGrades = GradeHistory.ForSubject(notification.Element, grades, baselines, notification.Group);
            }

            var relatedElement = notification.RelatedElementId is { } relatedId ? related.GetValueOrDefault(relatedId) : null;
            var change = ChangeFor(notification, relatedElement, subjectGrades);
            var snapshot = diagnostics is null ? null : await diagnostics.CaptureAsync(db, notification.Id, cancellationToken);
            var mail = MailTemplates.ForElement(notification.Element, recipients, clock, calendar, change, snapshot);
            var group = GroupName(notification.Group);
            try
            {
                await sender.SendAsync(mail, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                notification.Attempts++;
                notification.LastError = e.Message.Length > 500 ? e.Message[..500] : e.Message;
                await db.SaveChangesAsync(CancellationToken.None);
                stats.RecordMail(notification.Group, success: false);
                log.Error($"Nieudana wysyłka powiadomienia ({group}): {mail.Subject}: {e.Message}");
                await admin.ReportCriticalAsync($"mail|{e.GetType().FullName}|{e.Message}", "nieudana wysyłka powiadomienia",
                    $"Nie udało się wysłać powiadomienia do grupy „{group}”.\nBłąd: {e.Message}\n\nPowiadomienie zostanie ponowione w kolejnym pingu.");
                if (e is MailTransportException) break;
                continue;
            }

            notification.Attempts++;
            notification.Status = NotificationStatus.Sent;
            notification.SentUtc = clock.UtcNow.UtcDateTime;
            notification.LastError = null;
            await db.SaveChangesAsync(CancellationToken.None);
            sent++;
            stats.RecordMail(notification.Group, success: true);
            stats.RecordNotificationDelay(notification.SentUtc.Value - DetectedUtc(notification, change));
            log.Info($"Wysłano powiadomienie ({group}, {recipients.Count} adr.): {mail.Subject}");
        }

        var remaining = pending.Count(n => n.Status == NotificationStatus.Pending);
        log.Info($"Powiadomienia: wysłano {sent}, oczekuje {remaining}.");
        return sent;
    }

    /// <summary>
    /// Zdarzenie do maila z zapisanego powiadomienia. Zmiana terminu, której poprzedniego elementu nie ma już w bazie,
    /// idzie jako mail o nowym wpisie.
    /// </summary>
    /// <param name="related">Element wskazany przez <see cref="NotificationEntity.RelatedElementId"/>, jeśli jest w bazie.</param>
    /// <param name="subjectGrades">Oceny z przedmiotu do raportu pod nową oceną.</param>
    internal static ElementChange ChangeFor(NotificationEntity notification, ElementEntity? related, IReadOnlyList<ElementEntity>? subjectGrades) =>
        notification.Kind switch
        {
            NotificationKind.Moved when related is not null => new MovedElement(related, notification.CreatedUtc),
            NotificationKind.Removed => new RemovedElement(related, notification.CreatedUtc),
            _ => new NewElement(subjectGrades)
        };

    /// <summary>Chwila wykrycia, ta sama co „Wykryto” w mailu: pierwsze zauważenie elementu albo wykrycie zmiany terminu lub usunięcia.</summary>
    private static DateTime DetectedUtc(NotificationEntity notification, ElementChange change) => change switch
    {
        NewElement => notification.Element.FirstSeenUtc,
        MovedElement moved => moved.DetectedUtc,
        RemovedElement removed => removed.DetectedUtc
    };

    public static string GroupName(RecipientGroup group) => group == RecipientGroup.Parents ? "rodzice" : "uczeń";
}
