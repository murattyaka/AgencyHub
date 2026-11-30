using System.Globalization;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Automation.Infrastructure;
using AgencyHub.Modules.Identity.Contracts;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Pagination;
using AgencyHub.SharedKernel.Security;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace AgencyHub.Modules.Automation.Application;

internal sealed record WorkflowRequest(string Name, string? Description, WorkflowDefinition? Definition);

internal sealed record TestRequest(IReadOnlyDictionary<string, string?>? Data);

internal sealed record RunRequest(IReadOnlyDictionary<string, string?>? Data);

internal sealed record RunListQuery(int? Page, int? PageSize);

internal sealed record WorkflowListItem(
    Guid Id,
    string Name,
    string? Description,
    bool IsEnabled,
    int PublishedVersion,
    bool HasUnpublishedChanges,
    TriggerKind TriggerKind,
    string TriggerSummary,
    int ActionCount,
    DateTimeOffset? NextRunAtUtc,
    DateTimeOffset? LastRunAtUtc,
    RunStatus? LastRunStatus,
    int RunsLast7Days,
    int FailuresLast7Days,
    DateTimeOffset? UpdatedAtUtc);

internal sealed record VersionInfo(int Version, DateTimeOffset PublishedAtUtc, string? PublishedByName);

internal sealed record WorkflowDetail(
    Guid Id,
    string Name,
    string? Description,
    bool IsEnabled,
    int PublishedVersion,
    bool HasUnpublishedChanges,
    WorkflowDefinition Draft,
    WorkflowDefinition? Published,
    string TriggerSummary,
    IReadOnlyList<VersionInfo> Versions,
    DateTimeOffset? NextRunAtUtc,
    DateTimeOffset? LastRunAtUtc,
    RunStatus? LastRunStatus,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc);

internal sealed record PreviewValue(string Label, string Value);

internal sealed record ActionPreview(int Index, string Type, string Label, IReadOnlyList<PreviewValue> Values, string? Warning, string? Path = null, int Depth = 0);

internal sealed record TestResponse(
    bool Valid,
    IReadOnlyList<DefinitionError> Errors,
    bool ConditionsMatched,
    IReadOnlyList<ConditionResult> Conditions,
    IReadOnlyList<ActionPreview> Actions,
    IReadOnlyDictionary<string, string?> Data);

internal sealed record RunAccepted(Guid EventId);

/// <summary>Catalog for the editor: fixed building blocks + the agency's custom fields per event and its forms.</summary>
internal sealed record StudioCatalog(
    IReadOnlyList<EventTriggerInfo> Events,
    IReadOnlyList<TriggerField> CommonFields,
    IReadOnlyList<OperatorInfo> Operators,
    IReadOnlyList<ActionInfo> Actions,
    IReadOnlyList<WorkflowTemplate> Templates,
    IReadOnlyDictionary<string, IReadOnlyList<TriggerField>> EventFields,
    IReadOnlyList<FormTriggerInfo> Forms);

/// <param name="Path">Relative URL external systems POST to (the API's own origin).</param>
/// <param name="TokenHeader">Header carrying <paramref name="TriggerToken"/>.</param>
/// <param name="TriggerToken">Secret that lets an external system start the workflow (null: key ring lost, rotate).</param>
/// <param name="SigningSecret">HMAC key that signs this workflow's outgoing webhook calls.</param>
internal sealed record WebhookInfo(string Path, string TokenHeader, string? TriggerToken, string? SigningSecret);

internal static class WebhookIngressHeaders
{
    public const string Token = "X-Yaka-Token";
    public const string IdempotencyKey = "Idempotency-Key";
}

internal sealed record RunResponse(
    Guid Id,
    int Version,
    string Trigger,
    RunStatus Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    string? Message,
    IReadOnlyList<StepResult> Steps,
    IReadOnlyList<PreviewValue> Data,
    DateTimeOffset? ResumeAtUtc = null);

internal sealed class WorkflowRequestValidator : AbstractValidator<WorkflowRequest>
{
    public WorkflowRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Workflow.NameMaxLength);
        RuleFor(x => x.Description).MaximumLength(Workflow.DescriptionMaxLength);
        RuleFor(x => x.Definition).NotNull();
    }
}

/// <summary>Akış Stüdyosu API (Owner/Admin): drafts, publishing, dry runs, manual runs and run history.</summary>
internal sealed class AutomationService
{
    private static readonly string[] DayNames = ["pazar", "pazartesi", "salı", "çarşamba", "perşembe", "cuma", "cumartesi"];
    private const int MaxDataValueLength = 500;

    private readonly AutomationModuleDbContext _db;
    private readonly IAgencyMemberDirectory _members;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly IValidator<WorkflowRequest> _validator;
    private readonly WorkflowSecrets _secrets;
    private readonly TenantCatalogLoader _catalogLoader;
    private readonly IEnumerable<ISettingsReader> _settings;

    public AutomationService(
        AutomationModuleDbContext db,
        IAgencyMemberDirectory members,
        ICurrentUser currentUser,
        TimeProvider timeProvider,
        IValidator<WorkflowRequest> validator,
        WorkflowSecrets secrets,
        TenantCatalogLoader catalogLoader,
        IEnumerable<ISettingsReader> settings)
    {
        _db = db;
        _members = members;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _validator = validator;
        _secrets = secrets;
        _catalogLoader = catalogLoader;
        _settings = settings;
    }

    private DateTimeOffset Now => _timeProvider.GetUtcNow();

    // ---- Queries ----------------------------------------------------------------------------------

    /// <summary>Fixed catalog plus the agency's custom fields and forms (ADR-046).</summary>
    public async Task<StudioCatalog> CatalogAsync(CancellationToken ct)
    {
        var tenant = await _catalogLoader.LoadAsync(ct);
        var c = AutomationCatalog.Response;
        return new StudioCatalog(c.Events, c.CommonFields, c.Operators, c.Actions, c.Templates, tenant.EventFields, tenant.Forms);
    }

    public async Task<IReadOnlyList<WorkflowListItem>> ListAsync(CancellationToken ct)
    {
        var workflows = await _db.Workflows.AsNoTracking().OrderBy(w => w.Name).ThenBy(w => w.Id).ToListAsync(ct);
        var published = await PublishedJsonAsync(workflows, ct);

        var since = Now.AddDays(-7);
        var stats = await _db.Runs.AsNoTracking()
            .Where(r => r.StartedAtUtc >= since)
            .GroupBy(r => r.WorkflowId)
            .Select(g => new { WorkflowId = g.Key, Total = g.Count(), Failed = g.Count(r => r.Status == RunStatus.Failed) })
            .ToDictionaryAsync(x => x.WorkflowId, ct);

        return workflows.Select(w =>
        {
            var draft = AutomationJson.Deserialize<WorkflowDefinition>(w.DraftJson);
            var live = published.TryGetValue(w.Id, out var json) ? AutomationJson.Deserialize<WorkflowDefinition>(json) : null;
            var shown = live ?? draft;
            stats.TryGetValue(w.Id, out var s);
            return new WorkflowListItem(
                w.Id,
                w.Name,
                w.Description,
                w.IsEnabled,
                w.PublishedVersion,
                json is null || json != w.DraftJson,
                shown.Trigger.Kind,
                DescribeTrigger(shown.Trigger),
                AutomationCatalog.Flatten(shown.Actions).Count(),
                w.IsEnabled ? w.NextRunAtUtc : null,
                w.LastRunAtUtc,
                w.LastRunStatus,
                s?.Total ?? 0,
                s?.Failed ?? 0,
                w.UpdatedAtUtc);
        }).ToList();
    }

    public async Task<WorkflowDetail> GetAsync(Guid id, CancellationToken ct)
    {
        var workflow = await FindAsync(id, tracking: false, ct);
        return await ToDetailAsync(workflow, ct);
    }

    public async Task<PagedResult<RunResponse>> RunsAsync(Guid id, RunListQuery query, CancellationToken ct)
    {
        await FindAsync(id, tracking: false, ct);
        var page = await _db.Runs.AsNoTracking()
            .Where(r => r.WorkflowId == id)
            .OrderByDescending(r => r.StartedAtUtc).ThenBy(r => r.Id)
            .ToPagedResultAsync(new PageRequest { Page = query.Page ?? 1, PageSize = query.PageSize ?? PageRequest.DefaultPageSize }, ct);

        var versions = await _db.Versions.AsNoTracking().Where(v => v.WorkflowId == id).ToDictionaryAsync(v => v.Version, v => v.DefinitionJson, ct);
        var tenant = await _catalogLoader.LoadAsync(ct);
        return new PagedResult<RunResponse>(page.Items.Select(r => ToRunResponse(r, versions, tenant)).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    // ---- Commands ---------------------------------------------------------------------------------

    public async Task<WorkflowDetail> CreateAsync(WorkflowRequest request, CancellationToken ct)
    {
        var definition = await ValidateAsync(request, ct);
        var workflow = new Workflow(request.Name, request.Description, AutomationJson.Serialize(definition));
        _secrets.Ensure(workflow);
        _db.Workflows.Add(workflow);
        await _db.SaveChangesAsync(ct);
        return await ToDetailAsync(workflow, ct);
    }

    public async Task<WorkflowDetail> UpdateAsync(Guid id, WorkflowRequest request, CancellationToken ct)
    {
        var definition = await ValidateAsync(request, ct);
        var workflow = await FindAsync(id, tracking: true, ct);
        workflow.UpdateDraft(request.Name, request.Description, AutomationJson.Serialize(definition));
        _secrets.Ensure(workflow); // workflows created before webhooks existed
        await _db.SaveChangesAsync(ct);
        return await ToDetailAsync(workflow, ct);
    }

    /// <summary>Freezes the draft into a new immutable version and makes it live.</summary>
    public async Task<WorkflowDetail> PublishAsync(Guid id, CancellationToken ct)
    {
        var workflow = await FindAsync(id, tracking: true, ct);
        var definition = AutomationJson.Deserialize<WorkflowDefinition>(workflow.DraftJson);
        await ThrowIfInvalidAsync(definition, ct); // members may have left since the draft was saved

        var version = workflow.PublishedVersion + 1;
        _secrets.Ensure(workflow);
        _db.Versions.Add(new WorkflowVersion(workflow.Id, version, workflow.DraftJson, Now, _currentUser.UserId));
        var (next, zoneId) = await NextRunAsync(definition, ct);
        workflow.Publish(version, definition.Trigger.Kind, definition.Trigger.Kind == TriggerKind.Event ? definition.Trigger.EventType : null, next, zoneId);
        await _db.SaveChangesAsync(ct);
        return await ToDetailAsync(workflow, ct);
    }

    public async Task<WorkflowDetail> EnableAsync(Guid id, CancellationToken ct)
    {
        var workflow = await FindAsync(id, tracking: true, ct);
        var published = await PublishedDefinitionAsync(workflow, ct) ?? throw new BusinessRuleException("Publish the workflow before enabling it.");
        var (next, zoneId) = await NextRunAsync(published, ct);
        workflow.Enable(next, zoneId);
        await _db.SaveChangesAsync(ct);
        return await ToDetailAsync(workflow, ct);
    }

    public async Task<WorkflowDetail> DisableAsync(Guid id, CancellationToken ct)
    {
        var workflow = await FindAsync(id, tracking: true, ct);
        workflow.Disable();
        await _db.SaveChangesAsync(ct);
        return await ToDetailAsync(workflow, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var workflow = await FindAsync(id, tracking: true, ct);
        _db.Workflows.Remove(workflow); // versions and runs cascade; queued events for it are simply ignored
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Dry run of the draft with sample data: evaluates conditions and renders the actions. No side effects.</summary>
    public async Task<TestResponse> TestAsync(Guid id, TestRequest request, CancellationToken ct)
    {
        var workflow = await FindAsync(id, tracking: false, ct);
        var definition = AutomationJson.Deserialize<WorkflowDefinition>(workflow.DraftJson);
        var tenant = await _catalogLoader.LoadAsync(ct);
        var fields = AutomationCatalog.FieldsFor(definition.Trigger, tenant);
        var data = SampleData(fields, request.Data, workflow.Name);
        var errors = DefinitionValidator.Validate(definition, tenant).Concat(await MemberErrorsAsync(definition, ct)).ToList();

        var conditions = ConditionEvaluator.Evaluate(definition.Conditions, data, fields);
        var members = (await _members.GetActiveMembersAsync(ct)).ToDictionary(m => m.UserId, m => m.DisplayName);
        var previews = WorkflowProgram.Compile(definition.Actions)
            .Select((instruction, pc) => (instruction, pc))
            .Where(x => x.instruction.Kind != InstructionKind.Jump && x.instruction.Action is not null)
            .Select(x => Preview(x.instruction, x.pc, data, fields, members))
            .ToList();
        var shownData = data.Where(p => fields.Any(f => f.Key == p.Key && !f.Hidden)).ToDictionary(p => p.Key, p => p.Value);
        return new TestResponse(errors.Count == 0, errors, conditions.Matched, conditions.Results, previews, shownData);
    }

    /// <summary>Queues a manual run of the published version; the Worker executes it within a minute.</summary>
    public async Task<RunAccepted> RunNowAsync(Guid id, RunRequest request, CancellationToken ct)
    {
        var workflow = await FindAsync(id, tracking: false, ct);
        var definition = await PublishedDefinitionAsync(workflow, ct) ?? throw new BusinessRuleException("Publish the workflow before running it.");
        var fields = AutomationCatalog.FieldsFor(definition.Trigger, await _catalogLoader.LoadAsync(ct));
        var data = (request.Data ?? new Dictionary<string, string?>())
            .Where(p => fields.Any(f => f.Key == p.Key && !f.Hidden) && !string.IsNullOrWhiteSpace(p.Value))
            .ToDictionary(p => p.Key, p => (string?)Cut(p.Value!.Trim(), MaxDataValueLength));

        var inbox = new InboxEvent(InboxEvent.ManualType, $"manual:{Guid.NewGuid():N}", AutomationEventPublisher.SerializeData(data), Now, workflow.Id);
        _db.Events.Add(inbox);
        await _db.SaveChangesAsync(ct);
        return new RunAccepted(inbox.Id);
    }

    /// <summary>Webhook address and secrets of a workflow (Owner/Admin only; secrets are never listed elsewhere).</summary>
    public async Task<WebhookInfo> WebhookAsync(Guid id, CancellationToken ct)
    {
        var workflow = await FindAsync(id, tracking: true, ct);
        if (workflow.TriggerTokenProtected is null || workflow.SigningSecretProtected is null)
        {
            _secrets.Ensure(workflow);
            await _db.SaveChangesAsync(ct);
        }

        return ToWebhookInfo(workflow);
    }

    /// <summary>Issues new secrets; the old trigger token and signing key stop working at once.</summary>
    public async Task<WebhookInfo> RotateWebhookAsync(Guid id, CancellationToken ct)
    {
        var workflow = await FindAsync(id, tracking: true, ct);
        _secrets.Ensure(workflow, rotate: true);
        await _db.SaveChangesAsync(ct);
        return ToWebhookInfo(workflow);
    }

    private WebhookInfo ToWebhookInfo(Workflow workflow) =>
        new(
            $"/api/v1/hooks/automation/{workflow.Id}",
            WebhookIngressHeaders.Token,
            _secrets.Reveal(workflow.TriggerTokenProtected),
            _secrets.Reveal(workflow.SigningSecretProtected));

    // ---- Helpers ----------------------------------------------------------------------------------

    private async Task<Workflow> FindAsync(Guid id, bool tracking, CancellationToken ct)
    {
        var query = tracking ? _db.Workflows : _db.Workflows.AsNoTracking();
        return await query.SingleOrDefaultAsync(w => w.Id == id, ct) ?? throw new NotFoundException("Workflow", id);
    }

    private async Task<WorkflowDefinition> ValidateAsync(WorkflowRequest request, CancellationToken ct)
    {
        await _validator.ValidateAndThrowAsync(request, ct);
        var definition = Normalize(request.Definition!);
        await ThrowIfInvalidAsync(definition, ct);
        return definition;
    }

    private async Task ThrowIfInvalidAsync(WorkflowDefinition definition, CancellationToken ct)
    {
        var errors = DefinitionValidator.Validate(definition, await _catalogLoader.LoadAsync(ct)).Concat(await MemberErrorsAsync(definition, ct)).ToList();
        if (errors.Count > 0)
        {
            throw new ValidationException(errors.Select(e => new ValidationFailure("definition." + e.Path, e.Message)));
        }
    }

    /// <summary>
    /// Member settings must point to active members. Assignees, owners and approvers may not be viewers; e-mail
    /// recipients may. Settings switched off by their "RequiredWhen" choice are ignored.
    /// </summary>
    private async Task<IReadOnlyList<DefinitionError>> MemberErrorsAsync(WorkflowDefinition definition, CancellationToken ct)
    {
        var errors = new List<DefinitionError>();
        IReadOnlyList<AgencyMemberContact>? members = null;
        foreach (var (action, path) in WithPaths(definition.Actions, "actions"))
        {
            var info = AutomationCatalog.FindAction(action.Type);
            if (action.Parameters is null || info is null)
            {
                continue;
            }

            foreach (var parameter in info.Parameters.Where(p => p.Type == ParameterType.Member))
            {
                if (!action.Parameters.TryGetValue(parameter.Key, out var raw) || !Guid.TryParse(raw, out var userId))
                {
                    continue;
                }

                if (parameter.RequiredWhen?.Split('=', 2) is [var key, var expected] && action.Parameters.GetValueOrDefault(key) != expected)
                {
                    continue;
                }

                members ??= await _members.GetActiveMembersAsync(ct);
                var member = members.FirstOrDefault(m => m.UserId == userId);
                var mayWork = parameter.Key == "userId" || member?.Role != AgencyRole.Viewer;
                if (member is null || !mayWork)
                {
                    errors.Add(new($"{path}.{parameter.Key}", $"\"{parameter.Label}\" için ajansın etkin (izleyici olmayan) bir üyesini seçin."));
                }
            }
        }

        return errors;
    }

    /// <summary>Every step with its error path ("actions[2].then[0]"), branch paths included.</summary>
    private static IEnumerable<(ActionDefinition Action, string Path)> WithPaths(IReadOnlyList<ActionDefinition>? actions, string prefix)
    {
        var list = actions ?? [];
        for (var i = 0; i < list.Count; i++)
        {
            var action = list[i];
            if (action is null)
            {
                continue;
            }

            var path = $"{prefix}[{i}]";
            yield return (action, path);
            foreach (var inner in WithPaths(action.Then, $"{path}.then").Concat(WithPaths(action.Else, $"{path}.else")))
            {
                yield return inner;
            }
        }
    }

    /// <summary>Drops settings that do not apply to the chosen trigger kind or step type and trims texts.</summary>
    private static WorkflowDefinition Normalize(WorkflowDefinition definition)
    {
        var trigger = definition.Trigger;
        if (trigger is not null)
        {
            trigger = trigger.Kind switch
            {
                TriggerKind.Event => trigger with { Schedule = null, WebhookFields = null, FormId = trigger.EventType == Contracts.AutomationEventTypes.FormSubmitted ? trigger.FormId : null },
                TriggerKind.Schedule => trigger with { EventType = null, WebhookFields = null, FormId = null },
                TriggerKind.Webhook => trigger with
                {
                    EventType = null,
                    Schedule = null,
                    FormId = null,
                    WebhookFields = (trigger.WebhookFields ?? []).Select(f => f is null ? f! : f with { Key = f.Key?.Trim() ?? string.Empty, Label = f.Label?.Trim() ?? string.Empty }).ToList(),
                },
                _ => trigger with { EventType = null, Schedule = null, WebhookFields = null, FormId = null },
            };
        }

        return new WorkflowDefinition(trigger!, NormalizeConditions(definition.Conditions), NormalizeActions(definition.Actions));
    }

    private static ConditionGroup? NormalizeConditions(ConditionGroup? group) =>
        group is { Rules.Count: > 0 }
            ? group with { Rules = group.Rules.Select(r => r is null ? r! : r with { Value = r.Value?.Trim() }).ToList() }
            : null;

    private static List<ActionDefinition> NormalizeActions(IReadOnlyList<ActionDefinition>? actions) =>
        (actions ?? []).Select(a =>
        {
            if (a is null)
            {
                return a!;
            }

            var branch = a.Type == AutomationCatalog.BranchAction;
            return a with
            {
                Parameters = (a.Parameters ?? new Dictionary<string, string?>())
                    .Where(p => !string.IsNullOrWhiteSpace(p.Value))
                    .ToDictionary(p => p.Key, p => (string?)p.Value!.Trim()),
                Conditions = branch ? NormalizeConditions(a.Conditions) ?? new ConditionGroup(ConditionMatch.All, []) : null,
                Then = branch ? NormalizeActions(a.Then) : null,
                Else = branch ? NormalizeActions(a.Else) : null,
                // A node back at its automatic place stores nothing.
                OffsetX = a.OffsetX is null or 0 && a.OffsetY is null or 0 ? null : a.OffsetX ?? 0,
                OffsetY = a.OffsetX is null or 0 && a.OffsetY is null or 0 ? null : a.OffsetY ?? 0,
            };
        }).ToList();

    /// <summary>Next run of a schedule trigger in the agency's time zone (and the zone id it was planned in).</summary>
    private async Task<(DateTimeOffset? Next, string? ZoneId)> NextRunAsync(WorkflowDefinition definition, CancellationToken ct)
    {
        if (definition.Trigger is not { Kind: TriggerKind.Schedule, Schedule: { } schedule })
        {
            return (null, null);
        }

        var settings = _settings.FirstOrDefault() is { } reader ? await reader.GetAsync(ct) : EffectiveSettings.Empty;
        return (ScheduleCalculator.Next(schedule, Now, settings.TimeZone), settings.TimeZoneId);
    }

    private async Task<Dictionary<Guid, string>> PublishedJsonAsync(IReadOnlyCollection<Workflow> workflows, CancellationToken ct)
    {
        var keys = workflows.Where(w => w.IsPublished).Select(w => new { w.Id, w.PublishedVersion }).ToList();
        if (keys.Count == 0)
        {
            return [];
        }

        var ids = keys.Select(k => k.Id).ToList();
        var rows = await _db.Versions.AsNoTracking().Where(v => ids.Contains(v.WorkflowId)).Select(v => new { v.WorkflowId, v.Version, v.DefinitionJson }).ToListAsync(ct);
        return rows.Where(r => keys.Any(k => k.Id == r.WorkflowId && k.PublishedVersion == r.Version)).ToDictionary(r => r.WorkflowId, r => r.DefinitionJson);
    }

    private async Task<WorkflowDefinition?> PublishedDefinitionAsync(Workflow workflow, CancellationToken ct)
    {
        if (!workflow.IsPublished)
        {
            return null;
        }

        var version = workflow.PublishedVersion;
        var json = await _db.Versions.AsNoTracking().Where(v => v.WorkflowId == workflow.Id && v.Version == version).Select(v => v.DefinitionJson).SingleAsync(ct);
        return AutomationJson.Deserialize<WorkflowDefinition>(json);
    }

    private async Task<WorkflowDetail> ToDetailAsync(Workflow workflow, CancellationToken ct)
    {
        var versions = await _db.Versions.AsNoTracking().Where(v => v.WorkflowId == workflow.Id).OrderByDescending(v => v.Version).ToListAsync(ct);
        var names = (await _members.GetActiveMembersAsync(ct)).ToDictionary(m => m.UserId, m => m.DisplayName);
        var publishedJson = versions.FirstOrDefault(v => v.Version == workflow.PublishedVersion)?.DefinitionJson;
        var draft = AutomationJson.Deserialize<WorkflowDefinition>(workflow.DraftJson);
        var published = publishedJson is null ? null : AutomationJson.Deserialize<WorkflowDefinition>(publishedJson);

        return new WorkflowDetail(
            workflow.Id,
            workflow.Name,
            workflow.Description,
            workflow.IsEnabled,
            workflow.PublishedVersion,
            publishedJson is null || publishedJson != workflow.DraftJson,
            draft,
            published,
            DescribeTrigger((published ?? draft).Trigger),
            versions.Select(v => new VersionInfo(v.Version, v.PublishedAtUtc, v.PublishedBy is { } by && names.TryGetValue(by, out var n) ? n : null)).ToList(),
            workflow.IsEnabled ? workflow.NextRunAtUtc : null,
            workflow.LastRunAtUtc,
            workflow.LastRunStatus,
            workflow.CreatedAtUtc,
            workflow.UpdatedAtUtc);
    }

    private static RunResponse ToRunResponse(WorkflowRun run, Dictionary<int, string> versions, TenantCatalog tenant)
    {
        var fields = versions.TryGetValue(run.Version, out var json)
            ? AutomationCatalog.FieldsFor(AutomationJson.Deserialize<WorkflowDefinition>(json).Trigger, tenant)
            : AutomationCatalog.CommonFields;
        var data = AutomationJson.ReadData(run.DataJson);
        var shown = fields.Where(f => !f.Hidden)
            .Select(f => new PreviewValue(f.Label, TemplateRenderer.Display(f.Key, data, fields)))
            .Where(v => v.Value.Length > 0)
            .ToList();
        var steps = AutomationJson.Deserialize<List<StepResult>>(run.StepsJson);
        return new RunResponse(run.Id, run.Version, run.Trigger, run.Status, run.StartedAtUtc, run.FinishedAtUtc, run.Message, steps, shown,
            run.IsPaused ? run.ResumeAtUtc : null);
    }

    private static Dictionary<string, string?> SampleData(IReadOnlyList<TriggerField> fields, IReadOnlyDictionary<string, string?>? given, string workflowName)
    {
        var data = fields.Where(f => f.Sample is not null).ToDictionary(f => f.Key, f => f.Sample);
        foreach (var (key, value) in given ?? new Dictionary<string, string?>())
        {
            if (fields.Any(f => f.Key == key && !f.Hidden))
            {
                data[key] = value is null ? null : Cut(value.Trim(), MaxDataValueLength);
            }
        }

        data["workflowName"] = workflowName;
        data["clientId"] = fields.Any(f => f.Key == "clientId") ? Guid.Empty.ToString() : null;
        return data.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value);
    }

    private static ActionPreview Preview(Instruction instruction, int index, Dictionary<string, string?> data, IReadOnlyList<TriggerField> fields, Dictionary<Guid, string> members)
    {
        var action = instruction.Action!;
        var info = AutomationCatalog.FindAction(action.Type);
        if (info is null)
        {
            return new ActionPreview(index, action.Type, action.Type, [], "Bilinmeyen eylem.", instruction.Path, instruction.Depth);
        }

        if (instruction.Kind == InstructionKind.Branch)
        {
            var outcome = ConditionEvaluator.Evaluate(action.Conditions, data, fields);
            return new ActionPreview(index, action.Type, info.Label,
                [new PreviewValue("Örnek veriyle sonuç", outcome.Matched ? "Koşullar sağlanıyor → \"Evet\" yolu" : "Koşullar sağlanmıyor → \"Hayır\" yolu")],
                null, instruction.Path, instruction.Depth);
        }

        var values = new List<PreviewValue>();
        foreach (var parameter in info.Parameters)
        {
            var raw = action.Parameters.GetValueOrDefault(parameter.Key);
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var shown = parameter.Type switch
            {
                ParameterType.Choice => parameter.Options?.FirstOrDefault(o => o.Value == raw)?.Label ?? raw,
                ParameterType.Member => Guid.TryParse(raw, out var uid) && members.TryGetValue(uid, out var name) ? name : "(ajansta olmayan üye)",
                _ when parameter.Template => TemplateRenderer.Render(raw, data, fields, parameter.MaxLength),
                _ => raw,
            };
            values.Add(new PreviewValue(parameter.Label, shown));
        }

        var warning = info.Type switch
        {
            AutomationCatalog.ChatAction => "Mesaj, Entegrasyonlar sayfasında \"Akış Stüdyosu\" bildirimini seçen kanallara gider.",
            AutomationCatalog.TaskAction when data.ContainsKey("websiteId") => "Olaydaki site göreve bağlanır.",
            AutomationCatalog.WaitAction => "Testte beklenmez; gerçek çalışmada sonraki adımlar süre dolunca çalışır.",
            AutomationCatalog.ApprovalAction => "Gerçek çalışmada akış, karar verilene kadar burada durur; onaycılara e-posta gider.",
            AutomationCatalog.WebhookAction => "Testte istek gönderilmez. Gerçek istek akışın imza anahtarıyla imzalanır.",
            _ => null,
        };
        return new ActionPreview(index, action.Type, info.Label, values, warning, instruction.Path, instruction.Depth);
    }

    internal static string DescribeTrigger(TriggerDefinition trigger)
    {
        if (trigger.Kind == TriggerKind.Schedule && trigger.Schedule is { } s)
        {
            var time = string.Create(CultureInfo.InvariantCulture, $"{s.Hour:00}:{s.Minute:00}");
            return s.Frequency switch
            {
                ScheduleFrequency.Daily => $"Her gün {time}",
                ScheduleFrequency.Weekly when s.DayOfWeek is { } d => $"Her {DayNames[(int)d]} {time}",
                ScheduleFrequency.Monthly => $"Her ayın {s.DayOfMonth}. günü {time}",
                _ => "Zamanlanmış",
            };
        }

        return trigger.Kind switch
        {
            TriggerKind.Event => $"Olay: {AutomationCatalog.TriggerLabel(trigger)}",
            TriggerKind.Webhook => "Webhook çağrısı",
            _ => "Elle çalıştırma",
        };
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}
