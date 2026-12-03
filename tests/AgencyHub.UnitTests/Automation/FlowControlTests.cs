using System.Security.Cryptography;
using System.Text;
using AgencyHub.Modules.Automation.Application;
using AgencyHub.Modules.Automation.Contracts;
using AgencyHub.Modules.Automation.Domain;

namespace AgencyHub.UnitTests.Automation;

/// <summary>Akış Stüdyosu phase 2 (ADR-045): branches, waits, approvals and webhooks.</summary>
public sealed class FlowControlTests
{
    [Fact]
    public void A_branch_compiles_to_a_test_two_paths_and_a_jump()
    {
        var program = WorkflowProgram.Compile(
        [
            Task("Önce"),
            Branch(Rule("source", "Website"), then: [Task("Evet 1"), Wait("2", "Hours")], @else: [Task("Hayır 1")]),
            Task("Sonra"),
        ]);

        Assert.Equal(
            [InstructionKind.Step, InstructionKind.Branch, InstructionKind.Step, InstructionKind.Step, InstructionKind.Jump, InstructionKind.Step, InstructionKind.Step],
            program.Select(i => i.Kind));
        Assert.Equal(5, program[1].Target); // "Hayır" path starts after the jump
        Assert.Equal(6, program[4].Target); // jump lands after the "Hayır" path
        Assert.Equal(["1", "2", "2 › Evet 1", "2 › Evet 2", "2", "2 › Hayır 1", "3"], program.Select(i => i.Path));
        Assert.Equal([0, 0, 1, 1, 1, 1, 0], program.Select(i => i.Depth));
    }

    [Fact]
    public void An_empty_no_path_jumps_straight_past_the_branch()
    {
        var program = WorkflowProgram.Compile([Branch(Rule("source", "Website"), then: [Task("Evet")], @else: [])]);

        Assert.Equal(3, program.Count);
        Assert.Equal(3, program[0].Target);
        Assert.Equal(3, program[2].Target);
    }

    [Fact]
    public void Branches_need_conditions_and_steps_and_cannot_be_nested()
    {
        var errors = DefinitionValidator.Validate(Lead(
            Branch(null, then: [], @else: []),
            Branch(Rule("source", "Website"), then: [Branch(Rule("source", "Website"), then: [Task("İç")], @else: [])], @else: [])));

        Assert.Contains(errors, e => e.Path == "actions[0].conditions");
        Assert.Contains(errors, e => e.Path == "actions[0].then");
        Assert.Contains(errors, e => e.Path == "actions[1].then[0].type" && e.Message.Contains("içine", StringComparison.Ordinal));
    }

    [Fact]
    public void Branch_conditions_are_checked_like_workflow_conditions()
    {
        var errors = DefinitionValidator.Validate(Lead(Branch(Rule("source", "Gazete"), then: [Task("{{yok}}")], @else: [])));

        Assert.Equal(["actions[0].conditions.rules[0].value", "actions[0].then[0].title"], errors.Select(e => e.Path));
    }

    [Fact]
    public void Only_a_branch_may_carry_sub_steps()
    {
        var task = Task("Görev") with { Then = [Task("Gizli")] };

        Assert.Contains(DefinitionValidator.Validate(Lead(task)), e => e.Path == "actions[0].type");
    }

    [Fact]
    public void A_workflow_has_at_most_thirty_steps_including_branch_paths()
    {
        var full = Enumerable.Range(0, 10).Select(_ => Branch(Rule("source", "Website"), then: [Task("a"), Task("b"), Task("c")], @else: [])).ToArray(); // 40 steps

        Assert.Contains(DefinitionValidator.Validate(Lead(full)), e => e.Path == "actions" && e.Message.Contains("30", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("3", "Days", 3 * 24 * 60)]
    [InlineData("90", "Days", 90 * 24 * 60)]
    [InlineData("15", "Minutes", 15)]
    [InlineData("36", "Hours", 36 * 60)]
    public void Wait_durations_are_read_from_amount_and_unit(string amount, string unit, int minutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(minutes), AutomationCatalog.WaitDuration(Wait(amount, unit).Parameters));
        Assert.Empty(DefinitionValidator.Validate(Lead(Wait(amount, unit), Task("Sonra"))));
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(2000, -2000, true)]
    [InlineData(2001, 0, false)]
    [InlineData(0, -2001, false)]
    public void Node_positions_are_limited_but_never_block_a_valid_flow(int x, int y, bool valid)
    {
        var errors = DefinitionValidator.Validate(Lead(Task("a") with { OffsetX = x, OffsetY = y }));

        Assert.Equal(valid, errors.Count == 0);
        Assert.Equal(!valid, errors.Any(e => e.Path is "actions[0].offsetX" or "actions[0].offsetY"));
    }

    [Fact]
    public void Waits_longer_than_ninety_days_are_refused()
    {
        Assert.Contains(DefinitionValidator.Validate(Lead(Wait("91", "Days"))), e => e.Path == "actions[0].amount");
        Assert.Contains(DefinitionValidator.Validate(Lead(Wait("999", "Weeks"))), e => e.Path == "actions[0].unit");
    }

    [Theory]
    [InlineData(1, "1 dakika")]
    [InlineData(90, "90 dakika")]
    [InlineData(120, "2 saat")]
    [InlineData(4320, "3 gün")]
    public void Durations_are_described_in_turkish(int minutes, string expected)
    {
        Assert.Equal(expected, AutomationCatalog.DescribeDuration(TimeSpan.FromMinutes(minutes)));
    }

    [Theory]
    [InlineData("https://hooks.zapier.com/hooks/catch/1/abc", true)]
    [InlineData("https://example.com:443/x?y=1", true)]
    [InlineData("https://8.8.8.8/hook", true)]
    [InlineData("http://example.com/hook", false)] // not HTTPS
    [InlineData("https://example.com:8443/hook", false)] // port
    [InlineData("https://user:pass@example.com/hook", false)] // credentials
    [InlineData("https://localhost/hook", false)]
    [InlineData("https://intranet/hook", false)] // single-label host
    [InlineData("https://server.local/hook", false)]
    [InlineData("https://127.0.0.1/hook", false)]
    [InlineData("https://10.1.2.3/hook", false)]
    [InlineData("https://169.254.169.254/latest", false)] // cloud metadata
    [InlineData("https://[::1]/hook", false)]
    [InlineData("ftp://example.com/hook", false)]
    [InlineData("/relative", false)]
    public void Webhook_addresses_must_be_public_https(string url, bool valid)
    {
        Assert.Equal(valid, WebhookAddress.IsValid(url));
        var errors = DefinitionValidator.Validate(Lead(Hook(url)));
        Assert.Equal(valid, errors.All(e => e.Path != "actions[0].url"));
    }

    [Fact]
    public void Webhook_trigger_fields_are_validated_and_offered_to_conditions()
    {
        var trigger = new TriggerDefinition(TriggerKind.Webhook, null, null,
        [
            new WebhookFieldDefinition("orderNo", "Sipariş no", FieldType.Text),
            new WebhookFieldDefinition("amount", "Tutar", FieldType.Number),
        ]);
        var valid = new WorkflowDefinition(trigger, new ConditionGroup(ConditionMatch.All, [new ConditionRule("amount", ConditionOperator.GreaterThan, "100")]), [Task("Sipariş {{orderNo}}")]);
        var invalid = trigger with
        {
            WebhookFields =
            [
                new WebhookFieldDefinition("1abc", "Rakamla başlar", FieldType.Text),
                new WebhookFieldDefinition("runDate", "Ayrılmış", FieldType.Text),
                new WebhookFieldDefinition("orderNo", "Bir", FieldType.Text),
                new WebhookFieldDefinition("OrderNo", "İki", FieldType.Text),
                new WebhookFieldDefinition("status", "", FieldType.Choice),
            ],
        };

        Assert.Empty(DefinitionValidator.Validate(valid));
        Assert.Equal(
            ["trigger.webhookFields[0].key", "trigger.webhookFields[1].key", "trigger.webhookFields[3].key", "trigger.webhookFields[4].label", "trigger.webhookFields[4].type"],
            DefinitionValidator.Validate(valid with { Trigger = invalid }).Select(e => e.Path).Where(p => p.StartsWith("trigger", StringComparison.Ordinal)));
        Assert.Equal("Webhook çağrısı", AutomationService.DescribeTrigger(trigger));
    }

    [Fact]
    public void An_approver_member_is_required_only_when_a_member_is_chosen()
    {
        static ActionDefinition Approval(string approver) => new(AutomationCatalog.ApprovalAction, new Dictionary<string, string?>
        {
            ["approver"] = approver,
            ["title"] = "{{leadName}} için onay",
            ["timeoutDays"] = "3",
        });

        Assert.Empty(DefinitionValidator.Validate(Lead(Approval("Admins"))));
        Assert.Contains(DefinitionValidator.Validate(Lead(Approval("Member"))), e => e.Path == "actions[0].approverUserId");
        Assert.Contains(DefinitionValidator.Validate(Lead(Approval("Admins") with
        {
            Parameters = new Dictionary<string, string?> { ["approver"] = "Admins", ["title"] = "x", ["timeoutDays"] = "31" },
        })), e => e.Path == "actions[0].timeoutDays");
    }

    [Fact]
    public void Inbound_webhook_bodies_keep_only_declared_fields_as_text()
    {
        IReadOnlyList<TriggerField> fields =
        [
            new("orderNo", "Sipariş no", FieldType.Text),
            new("amount", "Tutar", FieldType.Number),
            new("paid", "Ödendi", FieldType.Text),
        ];
        var body = Encoding.UTF8.GetBytes("""{"OrderNo":"  S-42 ","amount":1250.5,"paid":true,"secret":"x","nested":{"a":1}}""");

        Assert.True(WebhookIngress.TryReadFields(body, fields, out var data));
        Assert.Equal(new Dictionary<string, string?> { ["orderNo"] = "S-42", ["amount"] = "1250.5", ["paid"] = "true" }, data);
        Assert.False(WebhookIngress.TryReadFields("[1,2]"u8.ToArray(), fields, out _));
        Assert.False(WebhookIngress.TryReadFields("{bozuk"u8.ToArray(), fields, out _));
        Assert.True(WebhookIngress.TryReadFields([], fields, out var empty));
        Assert.Empty(empty);
    }

    [Fact]
    public void Outgoing_calls_are_signed_with_hmac_sha256_over_timestamp_and_body()
    {
        const string secret = "s3cr3t";
        const string body = """{"a":1}""";
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes("1700000000." + body)));

        Assert.Equal("sha256=" + expected, WorkflowSecrets.Sign(secret, "1700000000", body));
        Assert.NotEqual(WorkflowSecrets.NewSecret(), WorkflowSecrets.NewSecret());
        Assert.Equal(43, WorkflowSecrets.NewSecret().Length); // 256 bits, base64url without padding
    }

    [Fact]
    public void Paused_runs_remember_where_to_continue()
    {
        var now = DateTimeOffset.UtcNow;
        var run = new WorkflowRun(Guid.NewGuid(), 1, Guid.NewGuid(), "Elle çalıştırıldı", "{}", now);

        run.Pause(RunStatus.AwaitingApproval, 3, now.AddDays(3), "[]", "{}", "Onay bekleniyor.");
        run.WakeUp(now.AddHours(1));

        Assert.True(run.IsPaused);
        Assert.Equal((3, now.AddHours(1)), (run.NextStep, run.ResumeAtUtc));
        Assert.Throws<InvalidOperationException>(() => run.Pause(RunStatus.Succeeded, 0, now, "[]", "{}", null));
    }

    [Fact]
    public void An_approval_is_decided_once_and_never_after_its_deadline()
    {
        var now = DateTimeOffset.UtcNow;
        var approval = new ApprovalRequest(Guid.NewGuid(), Guid.NewGuid(), 0, "Akış", "Onay", null, null, now, now.AddDays(1));
        var late = new ApprovalRequest(Guid.NewGuid(), Guid.NewGuid(), 0, "Akış", "Onay", null, null, now, now.AddDays(1));

        approval.Decide(approve: true, Guid.NewGuid(), "Murat", "  Uygun.  ", now);

        Assert.Equal((ApprovalStatus.Approved, "Uygun."), (approval.Status, approval.Comment));
        Assert.Throws<InvalidOperationException>(() => approval.Decide(false, Guid.NewGuid(), "Ayşe", null, now));
        Assert.Throws<InvalidOperationException>(() => late.Decide(true, Guid.NewGuid(), "Murat", null, now.AddDays(2)));
    }

    [Fact]
    public void A_result_field_cannot_be_used_before_the_step_that_fills_it()
    {
        // Used first: always empty, so the editor asks for the producing step to come before.
        var early = DefinitionValidator.Validate(Lead(Task("Devam: {{createdTaskTitle}}"), Task("Ana görev")));
        Assert.Contains(early, e => e.Path == "actions[0].title" && e.Message.Contains("createdTaskTitle", StringComparison.Ordinal));

        // The step's own result is not there yet either.
        Assert.Contains(DefinitionValidator.Validate(Lead(Task("{{createdTaskTitle}}"))), e => e.Path == "actions[0].title");

        // After the producer (even across a wait, and inside a branch path) it is fine.
        Assert.Empty(DefinitionValidator.Validate(Lead(Task("Ana görev"), Wait("1", "Hours"), Task("Devam: {{createdTaskTitle}} · son tarih {{createdTaskDue}}"))));
        Assert.Empty(DefinitionValidator.Validate(Lead(Task("Ana görev"), Branch(Rule("source", "Website"), then: [Task("Yol: {{createdTaskTitle}}")], @else: []))));

        // Another step type does not fill it, and a branch condition counts as a use.
        Assert.Contains(DefinitionValidator.Validate(Lead(Wait("1", "Hours"), Task("{{emailRecipientCount}} alıcı"))), e => e.Path == "actions[1].title");
        Assert.Contains(DefinitionValidator.Validate(Lead(Branch(Rule("createdTaskTitle", "x"), then: [Task("a")], @else: []))), e => e.Path == "actions[0].conditions");
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    private static WorkflowDefinition Lead(params ActionDefinition[] actions) =>
        new(new TriggerDefinition(TriggerKind.Event, AutomationEventTypes.LeadCreated, null), null, actions);

    private static ConditionGroup Rule(string field, string value) =>
        new(ConditionMatch.All, [new ConditionRule(field, ConditionOperator.Equals, value)]);

    private static ActionDefinition Task(string title) =>
        new(AutomationCatalog.TaskAction, new Dictionary<string, string?> { ["title"] = title, ["priority"] = "Medium" });

    private static ActionDefinition Wait(string amount, string unit) =>
        new(AutomationCatalog.WaitAction, new Dictionary<string, string?> { ["amount"] = amount, ["unit"] = unit });

    private static ActionDefinition Hook(string url) =>
        new(AutomationCatalog.WebhookAction, new Dictionary<string, string?> { ["url"] = url });

    private static ActionDefinition Branch(ConditionGroup? conditions, ActionDefinition[] then, ActionDefinition[] @else) =>
        new(AutomationCatalog.BranchAction, new Dictionary<string, string?>(), conditions, then, @else);
}
