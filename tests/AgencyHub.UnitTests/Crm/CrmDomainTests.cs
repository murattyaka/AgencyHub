using AgencyHub.Modules.Crm.Application;
using AgencyHub.Modules.Crm.Domain;

namespace AgencyHub.UnitTests.Crm;

public sealed class CrmDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 25)]
    [InlineData(3, 50)]
    [InlineData(4, 75)]
    [InlineData(5, 100)]
    [InlineData(6, 0)]
    public void Moving_an_opportunity_applies_the_stage_probability(int stageValue, int expected)
    {
        var stage = (OpportunityStage)stageValue;
        var opportunity = new Opportunity(Guid.NewGuid(), "Site", 1_000m, "try", null, null, null, null);

        opportunity.MoveTo(stage, "neden", Now);

        Assert.Equal(expected, opportunity.Probability);
        Assert.Equal("TRY", opportunity.Currency);
        Assert.Equal(Math.Round(1_000m * expected / 100m, 2), opportunity.WeightedAmount);
    }

    [Fact]
    public void Closing_and_reopening_an_opportunity_sets_and_clears_the_close_date()
    {
        var opportunity = new Opportunity(Guid.NewGuid(), "Site", 500m, "TRY", null, null, null, null);

        Assert.Throws<InvalidOperationException>(() => opportunity.MoveTo(OpportunityStage.Lost, " ", Now));
        Assert.True(opportunity.MoveTo(OpportunityStage.Lost, "Bütçe", Now));
        Assert.Equal((Now, "Bütçe"), (opportunity.ClosedAtUtc, opportunity.LostReason));
        Assert.False(opportunity.MoveTo(OpportunityStage.Lost, "Bütçe", Now)); // no change

        opportunity.Update("Site", 500m, "TRY", null, null, null, 90); // probability is frozen while closed
        Assert.Equal(0, opportunity.Probability);

        Assert.True(opportunity.MoveTo(OpportunityStage.Negotiation, null, Now));
        Assert.Equal((null, null, false), (opportunity.ClosedAtUtc, opportunity.LostReason, opportunity.IsClosed));
        opportunity.Update("Site", 500m, "TRY", null, null, null, 90);
        Assert.Equal(90, opportunity.Probability);
    }

    [Fact]
    public void A_closed_lead_cannot_be_edited_or_closed_again()
    {
        var lead = new Lead(new LeadValues("  Ali  ", " ", null, null, LeadSource.Referral, LeadStatus.Qualified, null, 10m, null));
        Assert.Equal(("Ali", null, "Ali", LeadStatus.Qualified), (lead.Name, lead.Company, lead.ClientName, lead.Status));

        lead.MarkConverted(Guid.NewGuid(), null, Now);

        Assert.Throws<InvalidOperationException>(() => lead.Update(new LeadValues("x", null, null, null, LeadSource.Other, LeadStatus.New, null, null, null)));
        Assert.Throws<InvalidOperationException>(() => lead.MarkLost("x", Now));
        Assert.Throws<InvalidOperationException>(lead.Reopen); // only lost leads reopen
    }

    [Fact]
    public void Activities_are_overdue_only_while_open_and_attach_without_overwriting_links()
    {
        var clientId = Guid.NewGuid();
        var otherClient = Guid.NewGuid();
        var activity = new Activity(ActivityType.Call, "Ara", null, Now.AddHours(-1), false, null, Guid.NewGuid(), null, clientId, null, Now);

        Assert.True(activity.IsOverdue(Now));
        activity.AttachToClient(otherClient, Guid.NewGuid());
        Assert.Equal(clientId, activity.ClientId);
        Assert.NotNull(activity.OpportunityId);

        activity.Complete(Now);
        activity.Complete(Now.AddDays(1)); // first completion wins
        Assert.Equal(Now, activity.CompletedAtUtc);
        Assert.False(activity.IsOverdue(Now.AddDays(5)));
    }

    [Fact]
    public void Totals_are_grouped_per_currency()
    {
        var items = new[]
        {
            new Opportunity(Guid.NewGuid(), "a", 100m, "USD", null, null, null, null),
            new Opportunity(Guid.NewGuid(), "b", 250m, "TRY", null, null, null, null),
            new Opportunity(Guid.NewGuid(), "c", 50m, "TRY", null, null, null, null),
        };

        Assert.Equal([new MoneyTotal("TRY", 300m), new MoneyTotal("USD", 100m)], CrmService.Totals(items, o => o.Amount));
    }

    [Fact]
    public void Validators_reject_closing_statuses_bad_phones_and_unlinked_activities()
    {
        var lead = new LeadRequestValidator();
        var activity = new ActivityRequestValidator();
        var opportunity = new OpportunityRequestValidator();

        Assert.False(lead.Validate(new LeadRequest("x", null, null, null, LeadSource.Website, LeadStatus.Lost, null, null, null)).IsValid);
        Assert.False(lead.Validate(new LeadRequest("x", null, null, "javascript:1", LeadSource.Website, LeadStatus.New, null, null, null)).IsValid);
        Assert.True(lead.Validate(new LeadRequest("x", null, "a@b.com", "+90 (212) 555-00-00", LeadSource.Website, LeadStatus.New, null, null, null)).IsValid);
        Assert.False(activity.Validate(new ActivityRequest(ActivityType.Note, "x", null, null, false, null, null, null, null, null)).IsValid);
        Assert.False(opportunity.Validate(new OpportunityRequest(Guid.NewGuid(), "x", -1m, null, null, null, null, null)).IsValid);
        Assert.False(opportunity.Validate(new OpportunityRequest(Guid.NewGuid(), "x", 1m, "TL1", null, null, null, 101)).IsValid);
    }
}
