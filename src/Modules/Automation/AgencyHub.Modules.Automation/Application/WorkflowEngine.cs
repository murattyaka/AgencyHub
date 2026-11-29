using System.Globalization;
using AgencyHub.Infrastructure.Persistence;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Settings.Contracts;
using AgencyHub.Modules.Automation.Domain;
using AgencyHub.Modules.Automation.Infrastructure;
using AgencyHub.SharedKernel.Errors;
using AgencyHub.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgencyHub.Modules.Automation.Application;

internal sealed class AutomationOptions
{
    public const string SectionName = "Automation";

    public bool Enabled { get; set; } = true;

    public int TickSeconds { get; set; } = 30;

    /// <summary>Protects against event storms and runaway workflows (more runs are recorded as "rate limited").</summary>
    public int MaxRunsPerWorkflowPerHour { get; set; } = 30;

    public int BatchSize { get; set; } = 100;

    public int MaxEventAttempts { get; set; } = 3;

    /// <summary>A run still "running" this long after its last progress was interrupted (e.g. Worker restart).</summary>
    public int StaleRunMinutes { get; set; } = 30;

    public int EventRetentionDays { get; set; } = 30;

    /// <summary>Finished runs only; waiting runs are kept until they end.</summary>
    public int RunRetentionDays { get; set; } = 90;

    /// <summary>Outgoing webhooks: attempts per step (1 = no retry, at most 5) for temporary failures.</summary>
    public int WebhookMaxAttempts { get; set; } = 3;

    /// <summary>Seconds before the 2nd attempt; each further attempt waits one more multiple.</summary>
    public int WebhookRetryDelaySeconds { get; set; } = 2;
}

internal enum StepStatus
{
    Succeeded = 1,
    Failed = 2,
    Skipped = 3,

    /// <summary>Wait or approval step the run is paused at.</summary>
    Waiting = 4,
}

/// <param name="Index">Program instruction (phase 1 runs: action index).</param>
/// <param name="Type">Catalog type.</param>
/// <param name="Label">Turkish step name.</param>
/// <param name="Status">Outcome.</param>
/// <param name="Message">Turkish detail.</param>
/// <param name="Path">Position such as "3 › Evet 1" (null in phase 1 runs).</param>
/// <param name="Depth">0 main list, 1 inside a branch path.</param>
internal sealed record StepResult(int Index, string Type, string Label, StepStatus Status, string? Message, string? Path = null, int Depth = 0);

/// <summary>
/// Runs published workflows for the current tenant: queues due schedules, dispatches inbox events, executes the
/// compiled step program and continues paused runs (wait / approval, ADR-045). Must run in a DI scope whose tenant
/// is set (Worker).
/// </summary>
internal sealed partial class WorkflowEngine
{
    private readonly AutomationModuleDbContext _db;
    private readonly IEnumerable<IActionExecutor> _executors;
    private readonly IEnumerable<IAutomationDataRefresher> _refreshers;
    private readonly ApprovalNotifier _approvalNotifier;
    private readonly TenantCatalogLoader _catalogLoader;
    private readonly IEnumerable<ISettingsReader> _settings;
    private TenantCatalog? _tenantCatalog;
    private EffectiveSettings? _effective;
    private readonly IOptions<AutomationOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WorkflowEngine> _logger;

    public WorkflowEngine(
        AutomationModuleDbContext db,
        IEnumerable<IActionExecutor> executors,
        IEnumerable<IAutomationDataRefresher> refreshers,
        ApprovalNotifier approvalNotifier,
        TenantCatalogLoader catalogLoader,
        IEnumerable<ISettingsReader> settings,
        IOptions<AutomationOptions> options,
        TimeProvider timeProvider,
        ILogger<WorkflowEngine> logger)
    {
        _db = db;
        _executors = executors;
        _refreshers = refreshers;
        _approvalNotifier = approvalNotifier;
        _catalogLoader = catalogLoader;
        _settings = settings;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private AutomationOptions Options => _options.Value;

    /// <returns>Number of inbox events and paused runs handled.</returns>
    public async Task<int> RunPendingAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        await FailStaleRunsAsync(now, cancellationToken);
        await QueueDueSchedulesAsync(now, cancellationToken);

        var maxAttempts = Options.MaxEventAttempts;
        var batch = Math.Max(1, Options.BatchSize);
        var eventIds = await _db.Events.AsNoTracking()
            .Where(e => e.ProcessedAtUtc == null && e.Attempts < maxAttempts)
            .OrderBy(e => e.OccurredAtUtc).ThenBy(e => e.Id)
            .Select(e => e.Id)
            .Take(batch)
            .ToListAsync(cancellationToken);

        foreach (var eventId in eventIds)
        {
            await HandleEventAsync(eventId, cancellationToken);
        }

        var runIds = await _db.Runs.AsNoTracking()
            .Where(r => (r.Status == RunStatus.Waiting || r.Status == RunStatus.AwaitingApproval) && r.ResumeAtUtc <= now)
            .OrderBy(r => r.ResumeAtUtc).ThenBy(r => r.Id)
            .Select(r => r.Id)
            .Take(batch)
            .ToListAsync(cancellationToken);

        foreach (var runId in runIds)
        {
            await ResumeSafelyAsync(runId, cancellationToken);
        }

        return eventIds.Count + runIds.Count;
    }

    private async Task HandleEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        try
        {
            var inbox = await _db.Events.SingleAsync(e => e.Id == eventId, cancellationToken);
            await DispatchAsync(inbox, cancellationToken);
            inbox.MarkProcessed(_timeProvider.GetUtcNow());
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogEventFailed(_logger, ex, eventId);
            _db.ChangeTracker.Clear();
            var inbox = await _db.Events.SingleOrDefaultAsync(e => e.Id == eventId, cancellationToken);
            if (inbox is not null)
            {
                inbox.RecordFailure(ex.GetType().Name, _timeProvider.GetUtcNow(), Options.MaxEventAttempts);
                await _db.SaveChangesAsync(cancellationToken);
            }
        }
    }

    private async Task DispatchAsync(InboxEvent inbox, CancellationToken cancellationToken)
    {
        List<Workflow> workflows;
        if (inbox.TargetWorkflowId is { } target)
        {
            var mustBeEnabled = inbox.Type is InboxEvent.ScheduleType or InboxEvent.WebhookType;
            workflows = await _db.Workflows
                .Where(w => w.Id == target && w.PublishedVersion > 0 && (!mustBeEnabled || w.IsEnabled))
                .ToListAsync(cancellationToken);
        }
        else
        {
            var type = inbox.Type;
            workflows = await _db.Workflows
                .Where(w => w.IsEnabled && w.TriggerKind == TriggerKind.Event && w.EventType == type)
                .OrderBy(w => w.CreatedAtUtc).ThenBy(w => w.Id)
                .ToListAsync(cancellationToken);
        }

        var data = AutomationJson.ReadData(inbox.DataJson);
        foreach (var workflow in workflows)
        {
            await RunWorkflowAsync(workflow, inbox, data, cancellationToken);
        }
    }

    private async Task RunWorkflowAsync(Workflow workflow, InboxEvent inbox, IReadOnlyDictionary<string, string?> eventData, CancellationToken cancellationToken)
    {
        if (await _db.Runs.AnyAsync(r => r.WorkflowId == workflow.Id && r.EventId == inbox.Id, cancellationToken))
        {
            return; // already handled (event replay)
        }

        var version = workflow.PublishedVersion;
        var definition = await DefinitionAsync(workflow.Id, version, cancellationToken);
        if (definition.Trigger.EventType == AutomationEventTypes.FormSubmitted
            && !string.Equals(eventData.GetValueOrDefault("formId"), definition.Trigger.FormId?.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return; // another form: not this workflow's trigger (no run is recorded)
        }

        var fields = AutomationCatalog.FieldsFor(definition.Trigger, await TenantAsync(cancellationToken));

        var now = _timeProvider.GetUtcNow();
        var data = new Dictionary<string, string?>(eventData)
        {
            ["workflowName"] = workflow.Name,
            ["runDate"] = ScheduleCalculator.LocalDate(now, (await EffectiveAsync(cancellationToken)).TimeZone).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        };
        var dataJson = AutomationEventPublisher.SerializeData(data);
        var trigger = inbox.Type switch
        {
            InboxEvent.ManualType => "Elle çalıştırıldı",
            InboxEvent.ScheduleType => "Zamanlanmış çalışma",
            InboxEvent.WebhookType => "Webhook çağrısı",
            _ => AutomationCatalog.FindEvent(inbox.Type)?.Label ?? inbox.Type,
        };

        var hourAgo = now.AddHours(-1);
        var workflowId = workflow.Id;
        var recent = await _db.Runs.CountAsync(r => r.WorkflowId == workflowId && r.StartedAtUtc >= hourAgo && r.Status != RunStatus.RateLimited, cancellationToken);
        var maxRuns = await MaxRunsPerHourAsync(cancellationToken);
        if (recent >= maxRuns)
        {
            var limited = new WorkflowRun(workflow.Id, version, inbox.Id, trigger, dataJson, now, RunStatus.RateLimited);
            limited.Finish(RunStatus.RateLimited, "[]", $"Saatlik çalıştırma sınırı ({maxRuns}) aşıldı; eylemler çalıştırılmadı.", now);
            _db.Runs.Add(limited);
            workflow.RecordRun(RunStatus.RateLimited, now);
            await _db.SaveChangesAsync(cancellationToken);
            LogRateLimited(_logger, workflow.Id);
            return;
        }

        // Claim the (workflow, event) pair before any side effect: a concurrent or repeated dispatch stops here.
        var run = new WorkflowRun(workflow.Id, version, inbox.Id, trigger, dataJson, now);
        _db.Runs.Add(run);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            _db.Entry(run).State = EntityState.Detached;
            return;
        }

        var conditions = ConditionEvaluator.Evaluate(definition.Conditions, data, fields);
        if (!conditions.Matched)
        {
            run.Finish(RunStatus.ConditionsNotMet, "[]", "Koşullar sağlanmadı; eylemler çalıştırılmadı.", _timeProvider.GetUtcNow());
            workflow.RecordRun(RunStatus.ConditionsNotMet, now);
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        await ContinueAsync(workflow, run, WorkflowProgram.Compile(definition.Actions), 0, data, fields, [], cancellationToken);
    }

    /// <summary>Executes the program from <paramref name="start"/> until it ends, fails or pauses.</summary>
    private async Task ContinueAsync(
        Workflow workflow,
        WorkflowRun run,
        IReadOnlyList<Instruction> program,
        int start,
        Dictionary<string, string?> data,
        IReadOnlyList<TriggerField> fields,
        List<StepResult> steps,
        CancellationToken cancellationToken)
    {
        var zone = (await EffectiveAsync(cancellationToken)).TimeZone;
        var pc = start;
        while (pc < program.Count)
        {
            var instruction = program[pc];
            var action = instruction.Action;
            if (instruction.Kind == InstructionKind.Jump || action is null)
            {
                pc = instruction.Kind == InstructionKind.Jump ? instruction.Target : pc + 1;
                continue;
            }

            var label = AutomationCatalog.FindAction(action.Type)?.Label ?? action.Type;
            var now = _timeProvider.GetUtcNow();
            if (instruction.Kind == InstructionKind.Branch)
            {
                var outcome = ConditionEvaluator.Evaluate(action.Conditions, data, fields);
                steps.Add(Step(pc, instruction, label, StepStatus.Succeeded, outcome.Matched ? "Koşullar sağlandı → \"Evet\" yolu." : "Koşullar sağlanmadı → \"Hayır\" yolu."));
                pc = outcome.Matched ? pc + 1 : instruction.Target;
                continue;
            }

            if (action.Type == AutomationCatalog.WaitAction)
            {
                var duration = AutomationCatalog.WaitDuration(action.Parameters) ?? TimeSpan.FromDays(1);
                var resumeAt = now + duration;
                var message = $"{AutomationCatalog.DescribeDuration(duration)} bekleniyor; {AgencyTimeZone.Format(resumeAt, zone)} sonrasında devam edecek.";
                steps.Add(Step(pc, instruction, label, StepStatus.Waiting, message));
                run.Pause(RunStatus.Waiting, pc + 1, resumeAt, AutomationJson.Serialize(steps), AutomationEventPublisher.SerializeData(data), message);
                workflow.RecordRun(RunStatus.Waiting, now);
                await _db.SaveChangesAsync(cancellationToken);
                return;
            }

            if (action.Type == AutomationCatalog.ApprovalAction)
            {
                await RequestApprovalAsync(workflow, run, instruction, pc, label, data, fields, steps, cancellationToken);
                return;
            }

            try
            {
                var executor = _executors.FirstOrDefault(e => e.Type == action.Type)
                    ?? throw new ActionFailedException("Bu eylem bu sunucuda kullanılamıyor.");
                var outputs = new Dictionary<string, string?>();
                var message = await executor.ExecuteAsync(new ActionContext(run.Id, pc, workflow.Name, action, data, fields, now, workflow.Id, run.Trigger, zone, outputs), cancellationToken);
                foreach (var (key, value) in outputs)
                {
                    data[key] = value; // the steps after this one see the result (kept when the run pauses)
                }

                steps.Add(Step(pc, instruction, label, StepStatus.Succeeded, message));
            }
            catch (Exception ex) when (ex is ActionFailedException or BusinessRuleException or NotFoundException or ConflictException or FluentValidation.ValidationException)
            {
                steps.Add(Step(pc, instruction, label, StepStatus.Failed, ex.Message));
                await FinishAsync(workflow, run, RunStatus.Failed, steps, $"{ex.Message} Sonraki adımlar çalıştırılmadı.", cancellationToken);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogActionFailed(_logger, ex, run.Id, action.Type);
                const string unexpected = "Beklenmeyen bir hata oluştu; ayrıntı sunucu kayıtlarında.";
                steps.Add(Step(pc, instruction, label, StepStatus.Failed, unexpected));
                await FinishAsync(workflow, run, RunStatus.Failed, steps, $"{unexpected} Sonraki adımlar çalıştırılmadı.", cancellationToken);
                return;
            }

            pc++;
        }

        await FinishAsync(workflow, run, RunStatus.Succeeded, steps, null, cancellationToken);
    }

    private async Task RequestApprovalAsync(
        Workflow workflow,
        WorkflowRun run,
        Instruction instruction,
        int pc,
        string label,
        Dictionary<string, string?> data,
        IReadOnlyList<TriggerField> fields,
        List<StepResult> steps,
        CancellationToken cancellationToken)
    {
        var action = instruction.Action!;
        var zone = (await EffectiveAsync(cancellationToken)).TimeZone;
        var context = new ActionContext(run.Id, pc, workflow.Name, action, data, fields, _timeProvider.GetUtcNow(), workflow.Id, run.Trigger, zone);
        var approverId = context.Raw("approver") == "Member" ? context.Member("approverUserId") : null;
        var days = Math.Clamp(context.Number("timeoutDays") ?? 3, 1, 30);
        var approval = new ApprovalRequest(workflow.Id, run.Id, pc, workflow.Name, context.Text("title", ApprovalRequest.TitleMaxLength),
            context.Text("message", ApprovalRequest.MessageMaxLength), approverId, context.Now, context.Now.AddDays(days));
        _db.Approvals.Add(approval);

        var who = approverId is null ? "yöneticilerden birinin" : "seçili üyenin";
        var message = $"{who} onayı bekleniyor (son karar: {AgencyTimeZone.Format(approval.ExpiresAtUtc, zone)}).";
        steps.Add(Step(pc, instruction, label, StepStatus.Waiting, char.ToUpper(message[0], CultureInfo.GetCultureInfo("tr-TR")) + message[1..]));
        run.Pause(RunStatus.AwaitingApproval, pc, approval.ExpiresAtUtc, AutomationJson.Serialize(steps), AutomationEventPublisher.SerializeData(data), "Onay bekleniyor.");
        workflow.RecordRun(RunStatus.AwaitingApproval, context.Now);
        await _db.SaveChangesAsync(cancellationToken);

        try
        {
            await _approvalNotifier.NotifyAsync(approval, zone, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogApprovalMailFailed(_logger, ex, approval.Id); // the request is still listed under "Onaylarım"
        }
    }

    private async Task ResumeSafelyAsync(Guid runId, CancellationToken cancellationToken)
    {
        try
        {
            await ResumeAsync(runId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogResumeFailed(_logger, ex, runId);
            _db.ChangeTracker.Clear();
            var run = await _db.Runs.SingleOrDefaultAsync(r => r.Id == runId, cancellationToken);
            if (run is not null && run.Status == RunStatus.Running)
            {
                run.Finish(RunStatus.Failed, run.StepsJson, "Akış devam ettirilirken beklenmeyen bir hata oluştu; ayrıntı sunucu kayıtlarında.", _timeProvider.GetUtcNow());
                await _db.SaveChangesAsync(cancellationToken);
            }
        }
    }

    /// <summary>Continues a paused run whose time has come (wait over, approval decided or expired).</summary>
    private async Task ResumeAsync(Guid runId, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var paused = await _db.Runs.AsNoTracking().Where(r => r.Id == runId).Select(r => new { r.Status, r.WorkflowId }).SingleOrDefaultAsync(cancellationToken);
        if (paused is null || paused.Status is not (RunStatus.Waiting or RunStatus.AwaitingApproval))
        {
            return;
        }

        // Claim: only one engine continues a paused run.
        var previous = paused.Status;
        var claimed = await _db.Runs
            .Where(r => r.Id == runId && r.Status == previous && r.ResumeAtUtc <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RunStatus.Running).SetProperty(r => r.HeartbeatAtUtc, now), cancellationToken);
        if (claimed == 0)
        {
            return;
        }

        var run = await _db.Runs.SingleAsync(r => r.Id == runId, cancellationToken);
        var workflow = await _db.Workflows.SingleAsync(w => w.Id == paused.WorkflowId, cancellationToken);
        var steps = AutomationJson.Deserialize<List<StepResult>>(run.StepsJson);
        var waitingIndex = steps.FindLastIndex(s => s.Status == StepStatus.Waiting);
        var approval = previous == RunStatus.AwaitingApproval
            ? await _db.Approvals.SingleOrDefaultAsync(a => a.RunId == run.Id && a.Step == run.NextStep, cancellationToken)
            : null;

        if (!workflow.IsEnabled)
        {
            approval?.Expire(now);
            Replace(steps, waitingIndex, StepStatus.Skipped, "Akış kapatıldığı için devam edilmedi.");
            await FinishAsync(workflow, run, RunStatus.Stopped, steps, "Akış kapatıldığı için durduruldu.", cancellationToken);
            return;
        }

        var definition = await DefinitionAsync(workflow.Id, run.Version, cancellationToken);
        var fields = AutomationCatalog.FieldsFor(definition.Trigger, await TenantAsync(cancellationToken));
        var data = new Dictionary<string, string?>(AutomationJson.ReadData(run.DataJson));
        var start = run.NextStep;

        if (previous == RunStatus.Waiting)
        {
            Replace(steps, waitingIndex, StepStatus.Succeeded, "Bekleme tamamlandı.");
        }
        else
        {
            if (approval is null)
            {
                Replace(steps, waitingIndex, StepStatus.Failed, "Onay kaydı bulunamadı.");
                await FinishAsync(workflow, run, RunStatus.Failed, steps, "Onay kaydı bulunamadı; akış durduruldu.", cancellationToken);
                return;
            }

            if (approval.Status == ApprovalStatus.Pending && now >= approval.ExpiresAtUtc)
            {
                approval.Expire(now);
            }

            switch (approval.Status)
            {
                case ApprovalStatus.Pending:
                    // Woken without a decision (should not happen): wait for the decision or the deadline again.
                    run.Pause(RunStatus.AwaitingApproval, run.NextStep, approval.ExpiresAtUtc, run.StepsJson, run.DataJson, run.Message);
                    await _db.SaveChangesAsync(cancellationToken);
                    return;
                case ApprovalStatus.Approved:
                    var note = string.IsNullOrWhiteSpace(approval.Comment) ? string.Empty : $" Not: {approval.Comment}";
                    Replace(steps, waitingIndex, StepStatus.Succeeded, $"{approval.DecidedByName} onayladı.{note}");
                    data["approvedBy"] = approval.DecidedByName;
                    data["approvalComment"] = approval.Comment;
                    start = run.NextStep + 1;
                    break;
                case ApprovalStatus.Rejected:
                    var reason = string.IsNullOrWhiteSpace(approval.Comment) ? string.Empty : $" Gerekçe: {approval.Comment}";
                    Replace(steps, waitingIndex, StepStatus.Failed, $"{approval.DecidedByName} reddetti.{reason}");
                    await FinishAsync(workflow, run, RunStatus.Stopped, steps, "Onay reddedildi; akış durduruldu.", cancellationToken);
                    return;
                default:
                    Replace(steps, waitingIndex, StepStatus.Failed, "Süresi içinde karar verilmedi.");
                    await FinishAsync(workflow, run, RunStatus.Stopped, steps, "Onay süresi doldu; akış durduruldu.", cancellationToken);
                    return;
            }
        }

        await RefreshAsync(definition.Trigger, data, cancellationToken);
        await ContinueAsync(workflow, run, WorkflowProgram.Compile(definition.Actions), start, data, fields, steps, cancellationToken);
    }

    /// <summary>Re-reads live values (e.g. invoice payment state) so steps after a pause see today's data.</summary>
    private async Task RefreshAsync(TriggerDefinition trigger, Dictionary<string, string?> data, CancellationToken cancellationToken)
    {
        if (trigger.Kind != TriggerKind.Event || _refreshers.FirstOrDefault(r => r.EventType == trigger.EventType) is not { } refresher)
        {
            return;
        }

        var fresh = await refresher.RefreshAsync(data, cancellationToken);
        foreach (var (key, value) in fresh ?? new Dictionary<string, string?>())
        {
            data[key] = value;
        }
    }

    private async Task FinishAsync(Workflow workflow, WorkflowRun run, RunStatus status, List<StepResult> steps, string? message, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        run.Finish(status, AutomationJson.Serialize(steps), message, now);
        workflow.RecordRun(status, now);
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The agency's (and platform's) explicit settings, loaded once per engine pass (ADR-048).</summary>
    private async Task<EffectiveSettings> EffectiveAsync(CancellationToken cancellationToken) =>
        _effective ??= _settings.FirstOrDefault() is { } reader ? await reader.GetAsync(cancellationToken) : EffectiveSettings.Empty;

    /// <summary>Hourly run cap: the agency's (or platform's) setting, else the appsettings value.</summary>
    private async Task<int> MaxRunsPerHourAsync(CancellationToken cancellationToken) =>
        (await EffectiveAsync(cancellationToken)).GetInt(SettingKeys.AutomationMaxRunsPerHour, Options.MaxRunsPerWorkflowPerHour);
    /// <summary>The agency's custom fields and forms, loaded once per engine pass.</summary>
    private async Task<TenantCatalog> TenantAsync(CancellationToken cancellationToken) =>
        _tenantCatalog ??= await _catalogLoader.LoadAsync(cancellationToken);

    private async Task<WorkflowDefinition> DefinitionAsync(Guid workflowId, int version, CancellationToken cancellationToken)
    {
        var json = await _db.Versions.AsNoTracking()
            .Where(v => v.WorkflowId == workflowId && v.Version == version)
            .Select(v => v.DefinitionJson)
            .SingleAsync(cancellationToken);
        return AutomationJson.Deserialize<WorkflowDefinition>(json);
    }

    private static StepResult Step(int pc, Instruction instruction, string label, StepStatus status, string? message) =>
        new(pc, instruction.Action?.Type ?? string.Empty, label, status, message, instruction.Path, instruction.Depth);

    private static void Replace(List<StepResult> steps, int index, StepStatus status, string message)
    {
        if (index >= 0)
        {
            steps[index] = steps[index] with { Status = status, Message = message };
        }
    }

    private async Task QueueDueSchedulesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var settings = await EffectiveAsync(cancellationToken);
        var zone = settings.TimeZone;
        var zoneId = settings.TimeZoneId;
        await ReplanSchedulesAsync(now, zone, zoneId, cancellationToken);

        var due = await _db.Workflows
            .Where(w => w.IsEnabled && w.TriggerKind == TriggerKind.Schedule && w.NextRunAtUtc != null && w.NextRunAtUtc <= now)
            .ToListAsync(cancellationToken);

        foreach (var workflow in due)
        {
            var schedule = (await DefinitionAsync(workflow.Id, workflow.PublishedVersion, cancellationToken)).Trigger.Schedule;
            var slot = workflow.NextRunAtUtc!.Value;
            var key = $"schedule:{workflow.Id:N}:{slot.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
            if (!await _db.Events.AnyAsync(e => e.Type == InboxEvent.ScheduleType && e.SourceKey == key, cancellationToken))
            {
                _db.Events.Add(new InboxEvent(InboxEvent.ScheduleType, key, "{}", slot, workflow.Id));
            }

            // Missed slots (Worker was down) are not replayed one by one: one catch-up run, then the next future slot.
            workflow.ScheduleNext(schedule is null ? null : ScheduleCalculator.Next(schedule, now, zone), zoneId);
        }

        if (due.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// The agency changed its time zone: the planned next runs of enabled schedules were computed in the old zone, so they
    /// are planned again in the new one (the clock time stays, the instant moves).
    /// </summary>
    private async Task ReplanSchedulesAsync(DateTimeOffset now, TimeZoneInfo zone, string zoneId, CancellationToken cancellationToken)
    {
        var stale = await _db.Workflows
            .Where(w => w.IsEnabled && w.TriggerKind == TriggerKind.Schedule && w.NextRunAtUtc != null && (w.ScheduleZoneId == null ? AgencyTimeZone.DefaultId : w.ScheduleZoneId) != zoneId)
            .ToListAsync(cancellationToken);
        foreach (var workflow in stale)
        {
            var schedule = (await DefinitionAsync(workflow.Id, workflow.PublishedVersion, cancellationToken)).Trigger.Schedule;
            workflow.ScheduleNext(schedule is null ? null : ScheduleCalculator.Next(schedule, now, zone), zoneId);
        }

        if (stale.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task FailStaleRunsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var before = now.AddMinutes(-Math.Max(1, Options.StaleRunMinutes));
        var stale = await _db.Runs.Where(r => r.Status == RunStatus.Running && r.HeartbeatAtUtc < before).ToListAsync(cancellationToken);
        foreach (var run in stale)
        {
            run.Finish(RunStatus.Failed, run.StepsJson, "Çalıştırma yarıda kaldı (sunucu yeniden başlatılmış olabilir). Eylemlerin bir kısmı yapılmış olabilir.", now);
        }

        if (stale.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Automation event {EventId} could not be dispatched")]
    private static partial void LogEventFailed(ILogger logger, Exception exception, Guid eventId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Workflow action {ActionType} failed in run {RunId}")]
    private static partial void LogActionFailed(ILogger logger, Exception exception, Guid runId, string actionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Workflow {WorkflowId} hit its hourly run limit")]
    private static partial void LogRateLimited(ILogger logger, Guid workflowId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Paused workflow run {RunId} could not be continued")]
    private static partial void LogResumeFailed(ILogger logger, Exception exception, Guid runId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Approval e-mail for request {ApprovalId} could not be sent")]
    private static partial void LogApprovalMailFailed(ILogger logger, Exception exception, Guid approvalId);
}

/// <summary>Worker-only: finds agencies with pending automation work and runs <see cref="WorkflowEngine"/> per agency.</summary>
internal sealed partial class AutomationScheduler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<AutomationOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AutomationScheduler> _logger;
    private DateTimeOffset _lastCleanup = DateTimeOffset.MinValue;
    private DateTimeOffset _lastZoneCheck = DateTimeOffset.MinValue;

    public AutomationScheduler(IServiceScopeFactory scopes, IOptions<AutomationOptions> options, TimeProvider timeProvider, ILogger<AutomationScheduler> logger)
    {
        _scopes = scopes;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Value.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, _options.Value.TickSeconds)), _timeProvider);
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogTickFailed(_logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task TickAsync(CancellationToken cancellationToken)
    {
        var options = _options.Value;
        var now = _timeProvider.GetUtcNow();
        var staleBefore = now.AddMinutes(-Math.Max(1, options.StaleRunMinutes));
        var maxAttempts = options.MaxEventAttempts;

        List<Guid> agencies;
        using (var scope = _scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AutomationModuleDbContext>();

            // SECURITY REVIEWED: platform scheduler reads only agency ids across tenants; workflows run per tenant.
            var pending = db.Events.IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
                .Where(e => e.ProcessedAtUtc == null && e.Attempts < maxAttempts).Select(e => e.AgencyId);
            var schedules = db.Workflows.IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
                .Where(w => w.IsEnabled && w.TriggerKind == TriggerKind.Schedule && w.NextRunAtUtc != null && w.NextRunAtUtc <= now).Select(w => w.AgencyId);
            var stale = db.Runs.IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
                .Where(r => r.Status == RunStatus.Running && r.HeartbeatAtUtc < staleBefore).Select(r => r.AgencyId);
            var resumable = db.Runs.IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
                .Where(r => (r.Status == RunStatus.Waiting || r.Status == RunStatus.AwaitingApproval) && r.ResumeAtUtc <= now).Select(r => r.AgencyId);
            var candidates = pending.Union(schedules).Union(stale).Union(resumable);

            // Every few minutes the agencies with enabled schedules get an engine pass too, so a changed time zone
            // re-plans their next runs before the old instant arrives (ADR-049).
            if (now - _lastZoneCheck > TimeSpan.FromMinutes(5))
            {
                candidates = candidates.Union(db.Workflows.IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
                    .Where(w => w.IsEnabled && w.TriggerKind == TriggerKind.Schedule && w.NextRunAtUtc != null).Select(w => w.AgencyId));
                _lastZoneCheck = now;
            }

            agencies = await candidates.Distinct().ToListAsync(cancellationToken);

            if (now - _lastCleanup > TimeSpan.FromHours(1))
            {
                // Retention periods are platform parameters (ADR-048); appsettings stays the fallback.
                var platform = scope.ServiceProvider.GetServices<ISettingsReader>().FirstOrDefault() is { } reader ? await reader.GetPlatformAsync(cancellationToken) : EffectiveSettings.Empty;
                await CleanupAsync(db, now, options.EventRetentionDays, options.RunRetentionDays, platform, cancellationToken);
                _lastCleanup = now;
            }
        }

        foreach (var agencyId in agencies)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().SetTenant(agencyId);
                await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().RunPendingAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogAgencyFailed(_logger, ex, agencyId);
            }
        }
    }

    /// <summary>Retention: processed events and old finished runs (with their approvals) are deleted for all agencies (date-based only).</summary>
    private static async Task CleanupAsync(AutomationModuleDbContext db, DateTimeOffset now, int eventDays, int runDays, EffectiveSettings platform, CancellationToken cancellationToken)
    {
        var eventsBefore = now.AddDays(-Math.Max(1, platform.GetInt(SettingKeys.AutomationEventRetentionDays, eventDays)));
        var runsBefore = now.AddDays(-Math.Max(1, platform.GetInt(SettingKeys.AutomationRunRetentionDays, runDays)));

        // SECURITY REVIEWED: retention deletes by age across tenants; no tenant data is read or returned.
        await db.Events.IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
            .Where(e => e.ProcessedAtUtc != null && e.ProcessedAtUtc < eventsBefore)
            .ExecuteDeleteAsync(cancellationToken);
        await db.Runs.IgnoreQueryFilters([TenantAwareDbContext.TenantFilterName])
            .Where(r => r.Status != RunStatus.Running && r.Status != RunStatus.Waiting && r.Status != RunStatus.AwaitingApproval && r.StartedAtUtc < runsBefore)
            .ExecuteDeleteAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Automation tick failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Automation run failed for agency {AgencyId}")]
    private static partial void LogAgencyFailed(ILogger logger, Exception exception, Guid agencyId);
}
