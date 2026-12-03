using LibrusNotifier.Data;

namespace LibrusNotifier.Mail;

/// <summary>Nowy element.</summary>
/// <param name="SubjectGrades">Nowa ocena: oceny z tego samego przedmiotu do raportu pod treścią (<see cref="Processing.GradeHistory.ForSubject"/>);
/// bez nich mail nie ma raportu.</param>
public sealed record NewElement(IReadOnlyList<ElementEntity>? SubjectGrades = null);

/// <summary>Zmiana terminu: element zastąpił inny, który zniknął z listy.</summary>
/// <param name="Previous">Poprzedni (zniknięty) element.</param>
/// <param name="DetectedUtc">Kiedy wykryto zmianę.</param>
public sealed record MovedElement(ElementEntity Previous, DateTime DetectedUtc);

/// <summary>Element zniknął z listy w Librusie (usunięty).</summary>
/// <param name="PossiblyMovedTo">Element, na który wpis prawdopodobnie przeniesiono; <c>null</c>, gdy takiego nie ma.</param>
/// <param name="DetectedUtc">Kiedy wykryto usunięcie.</param>
public sealed record RemovedElement(ElementEntity? PossiblyMovedTo, DateTime DetectedUtc);

/// <summary>
/// Czego dotyczy mail o elemencie (<see cref="MailTemplates.ForElement"/>). W bazie zapisane jako <see cref="NotificationKind"/>
/// z <see cref="NotificationEntity.RelatedElementId"/>; zamiana na unię jest w <see cref="Processing.NotificationDispatcher.ChangeFor"/>.
/// </summary>
public union ElementChange(NewElement, MovedElement, RemovedElement);
