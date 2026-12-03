using System.Globalization;
using System.Net;
using AgencyHub.Infrastructure.Email;
using AgencyHub.Modules.Crm.Contracts;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Integrations.Contracts;
using AgencyHub.Modules.Work.Contracts;
using AgencyHub.SharedKernel;

namespace AgencyHub.Modules.Automation.Application;

/// <summary>A step failed for a reason the user can act on; the message is shown in the run history.</summary>
internal sealed class ActionFailedException : Exception
{
    public ActionFailedException(string message)
        : base(message)
    {
    }

    public ActionFailedException()
    {
    }

    public ActionFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Everything an action needs: its own settings, the event data and the run identity.</summary>
/// <param name="RunId">The run.</param>
/// <param name="Index">Program instruction of the step (unique within the run; used for idempotency keys).</param>
/// <param name="WorkflowName">Shown in messages.</param>
/// <param name="Action">The step's settings.</param>
/// <param name="Data">Event data plus common fields.</param>
/// <param name="Fields">Field catalog of the trigger.</param>
/// <param name="Now">Execution time.</param>
/// <param name="WorkflowId">The workflow (webhook signing key).</param>
/// <param name="Trigger">Human-readable trigger of the run.</param>
/// <param name="TimeZone">The agency's time zone (default Türkiye).</param>
/// <param name="Outputs">Collects the step's results for later steps (null = discarded).</param>
internal sealed record ActionContext(
    Guid RunId,
    int Index,
    string WorkflowName,
    ActionDefinition Action,
    IReadOnlyDictionary<string, string?> Data,
    IReadOnlyList<TriggerField> Fields,
    DateTimeOffset Now,
    Guid WorkflowId = default,
    string Trigger = "",
    TimeZoneInfo? TimeZone = null,
    IDictionary<string, string?>? Outputs = null)
{
    /// <summary>Publishes a result for later steps ({{placeholder}} / conditions); see <see cref="OutputKeys"/>.</summary>
    public void SetOutput(string key, string? value)
    {
        if (Outputs is not null)
        {
            Outputs[key] = value;
        }
    }

    public string? Raw(string key) =>
        Action.Parameters.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    public string Text(string key, int maxLength) => TemplateRenderer.Render(Raw(key), Data, Fields, maxLength);

    public Guid? Member(string key) => Guid.TryParse(Raw(key), out var id) ? id : null;

    public int? Number(string key) => int.TryParse(Raw(key), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    public Guid? DataId(string key) => Data.TryGetValue(key, out var value) && Guid.TryParse(value, out var id) ? id : null;

    /// <summary>Today in the agency's time zone.</summary>
    public DateOnly LocalToday => ScheduleCalculator.LocalDate(Now, TimeZone);
}

/// <summary>Data keys that actions fill for the steps after them (they are catalog common fields).</summary>
internal static class OutputKeys
{
    public const string CreatedTaskTitle = "createdTaskTitle";
    public const string EmailRecipientCount = "emailRecipientCount";

    /// <summary>Due date (dd.MM.yyyy) of the task the "Görev oluştur" step made; empty when it has none.</summary>
    public const string CreatedTaskDue = "createdTaskDue";

    /// <summary>"true" when the CRM step opened a new follow-up, "false" when the same one already existed.</summary>
    public const string CrmFollowUpCreated = "crmFollowUpCreated";
}

internal interface IActionExecutor
{
    string Type { get; }

    /// <returns>Short Turkish summary for the run history.</returns>
    Task<string> ExecuteAsync(ActionContext context, CancellationToken cancellationToken);
}

internal sealed class ChatActionExecutor : IActionExecutor
{
    private readonly IEnumerable<IAgencyNotifier> _notifiers;

    public ChatActionExecutor(IEnumerable<IAgencyNotifier> notifiers) => _notifiers = notifiers;

    public string Type => AutomationCatalog.ChatAction;

    public async Task<string> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        var notifiers = _notifiers.ToList();
        if (notifiers.Count == 0)
        {
            throw new ActionFailedException("Sohbet entegrasyonu bu sunucuda etkin değil.");
        }

        var facts = new List<NotificationFact> { new("Akış", context.WorkflowName) };
        var message = context.Text("message", 2000);
        if (message.Length > 0)
        {
            facts.Add(new NotificationFact("Mesaj", message));
        }

        var notification = new AgencyNotification(AgencyNotificationKind.Automation, context.Text("title", 200), facts);
        foreach (var notifier in notifiers)
        {
            await notifier.NotifyAsync(notification, cancellationToken);
        }

        return "\"Akış Stüdyosu\" bildirimlerine abone kanallara gönderildi.";
    }
}

internal sealed class EmailActionExecutor : IActionExecutor
{
    private readonly IAgencyMemberDirectory _members;
    private readonly IEmailSender _email;

    public EmailActionExecutor(IAgencyMemberDirectory members, IEmailSender email)
    {
        _members = members;
        _email = email;
    }

    public string Type => AutomationCatalog.EmailAction;

    public async Task<string> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<AgencyMemberContact> recipients = context.Raw("recipients") switch
        {
            "AllMembers" => await _members.GetActiveMembersAsync(cancellationToken),
            "Member" => (await _members.GetActiveMembersAsync(cancellationToken)).Where(m => m.UserId == context.Member("userId")).ToList(),
            _ => await _members.GetAdministratorsAsync(cancellationToken),
        };
        var addresses = recipients.Select(m => m.Email).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (addresses.Length == 0)
        {
            throw new ActionFailedException(context.Raw("recipients") == "Member" ? "Seçili üye artık ajansta etkin değil." : "Gönderilecek üye bulunamadı.");
        }

        var subject = context.Text("subject", 200);
        var body = context.Text("body", 4000);
        var footer = $"Bu e-posta {ProductInfo.Name} Akış Stüdyosu'ndaki \"{context.WorkflowName}\" akışı tarafından gönderildi.";
        var html = $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#1b2333">
              <p>{WebUtility.HtmlEncode(body).Replace("\n", "<br>", StringComparison.Ordinal)}</p>
              <p style="color:#5b6b85;font-size:12px">{WebUtility.HtmlEncode(footer)}</p>
            </div>
            """;
        var text = $"{body}{Environment.NewLine}{Environment.NewLine}{footer}";

        try
        {
            await _email.SendAsync(new EmailMessage(addresses, subject, html, text), cancellationToken);
        }
        catch (Exception ex) when (EmailFailure.IsDeliveryFailure(ex))
        {
            throw new ActionFailedException("E-posta gönderilemedi (e-posta sunucusu hatası).", ex);
        }

        context.SetOutput(OutputKeys.EmailRecipientCount, addresses.Length.ToString(CultureInfo.InvariantCulture));
        return $"{addresses.Length} alıcıya gönderildi.";
    }
}

internal sealed class TaskActionExecutor : IActionExecutor
{
    private readonly IEnumerable<IWorkItemWriter> _writers;

    public TaskActionExecutor(IEnumerable<IWorkItemWriter> writers) => _writers = writers;

    public string Type => AutomationCatalog.TaskAction;

    public async Task<string> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        var writer = _writers.FirstOrDefault() ?? throw new ActionFailedException("Görev modülü bu sunucuda etkin değil.");
        var priority = Enum.TryParse<AutomatedTaskPriority>(context.Raw("priority"), out var p) ? p : AutomatedTaskPriority.Medium;
        var due = context.Number("dueInDays") is { } days ? context.LocalToday.AddDays(days) : (DateOnly?)null;
        var description = context.Text("description", 4000);

        var title = context.Text("title", 200);
        await writer.CreateAsync(
            new AutomatedTask(
                title,
                description.Length == 0 ? null : description,
                priority,
                context.Member("assigneeUserId"),
                due,
                context.DataId("websiteId"),
                $"Akış Stüdyosu: {context.WorkflowName}"),
            cancellationToken);
        context.SetOutput(OutputKeys.CreatedTaskTitle, title);
        context.SetOutput(OutputKeys.CreatedTaskDue, due?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? string.Empty);
        return "Görev oluşturuldu.";
    }
}

internal sealed class CrmActionExecutor : IActionExecutor
{
    private readonly IEnumerable<ICrmFollowUpWriter> _writers;
    private readonly IAgencyMemberDirectory _members;

    public CrmActionExecutor(IEnumerable<ICrmFollowUpWriter> writers, IAgencyMemberDirectory members)
    {
        _writers = writers;
        _members = members;
    }

    public string Type => AutomationCatalog.CrmAction;

    public async Task<string> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        var writer = _writers.FirstOrDefault() ?? throw new ActionFailedException("CRM modülü bu sunucuda etkin değil.");
        var clientId = context.DataId("clientId") ?? throw new ActionFailedException("Olayda müşteri bilgisi yok.");

        var owner = context.Member("ownerUserId");
        if (owner is { } ownerId && (await _members.GetActiveMembersAsync(cancellationToken)).All(m => m.UserId != ownerId || m.Role == AgencyRole.Viewer))
        {
            throw new ActionFailedException("Seçili sorumlu artık ajansta etkin değil.");
        }

        var body = context.Text("body", 2000);
        var created = await writer.CreateFollowUpAsync(
            new CrmFollowUp(
                clientId,
                context.DataId("opportunityId"),
                context.Text("subject", 200),
                body.Length == 0 ? null : body,
                context.Now.AddDays(context.Number("dueInDays") ?? 1),
                owner,
                $"workflow:{context.RunId:N}:{context.Index}"),
            cancellationToken);
        context.SetOutput(OutputKeys.CrmFollowUpCreated, created ? "true" : "false");
        return created ? "CRM takip görevi oluşturuldu." : "CRM takip görevi zaten vardı.";
    }
}
