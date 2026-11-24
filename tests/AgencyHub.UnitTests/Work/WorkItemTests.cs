using AgencyHub.Modules.Work.Domain;

namespace AgencyHub.UnitTests.Work;

public sealed class WorkItemTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);

    private static WorkItemValues Values(WorkItem item) =>
        new(item.Title, item.Description, item.Type, item.Status, item.Priority, item.AssigneeUserId, item.DueDate, item.EstimatedHours, item.Cost);

    [Fact]
    public void Unchanged_values_produce_no_history()
    {
        var item = new WorkItem("Görev", WorkItemType.Task, WorkItemPriority.Medium);

        Assert.Empty(item.Apply(Values(item), Now));
    }

    [Fact]
    public void Each_changed_aspect_produces_one_history_entry_with_old_and_new_value()
    {
        var item = new WorkItem("Görev", WorkItemType.Task, WorkItemPriority.Medium);
        var assignee = Guid.NewGuid();

        var changes = item.Apply(Values(item) with
        {
            Title = "Yeni başlık",
            Status = WorkItemStatus.InProgress,
            Priority = WorkItemPriority.High,
            AssigneeUserId = assignee,
            DueDate = new DateOnly(2026, 11, 20),
        }, Now);

        Assert.Equal(
            [WorkItemEventKind.Edited, WorkItemEventKind.PriorityChanged, WorkItemEventKind.StatusChanged, WorkItemEventKind.Assigned, WorkItemEventKind.DueDateChanged],
            changes.Select(c => c.Kind));
        Assert.Equal(("Medium", "High"), (changes[1].OldValue, changes[1].NewValue));
        Assert.Equal((null, "2026-11-20"), (changes[4].OldValue, changes[4].NewValue));
    }

    [Fact]
    public void Completion_time_follows_the_done_status()
    {
        var item = new WorkItem("Görev", WorkItemType.Bug, WorkItemPriority.Low);

        item.Apply(Values(item) with { Status = WorkItemStatus.Done }, Now);
        Assert.Equal(Now, item.CompletedAtUtc);

        item.Apply(Values(item) with { Status = WorkItemStatus.InProgress }, Now.AddHours(1));
        Assert.Null(item.CompletedAtUtc);
    }

    [Fact]
    public void Overdue_only_for_open_items_past_their_due_date()
    {
        var today = new DateOnly(2026, 11, 13);
        var item = new WorkItem("Görev", WorkItemType.Task, WorkItemPriority.Medium);
        item.Apply(Values(item) with { DueDate = today.AddDays(-1) }, Now);

        Assert.True(item.IsOverdue(today));
        item.Apply(Values(item) with { Status = WorkItemStatus.Cancelled }, Now);
        Assert.False(item.IsOverdue(today));
    }
}
