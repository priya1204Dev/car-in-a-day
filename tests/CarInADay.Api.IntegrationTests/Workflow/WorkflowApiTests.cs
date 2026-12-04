using System.Net;
using System.Net.Http.Json;
using CarInADay.Api.Contracts;
using CarInADay.Api.IntegrationTests.Infrastructure;
using CarInADay.Domain;
using CarInADay.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CarInADay.Api.IntegrationTests.Workflow;

public sealed class WorkflowApiTests(CarApiFactory factory) : IClassFixture<CarApiFactory>
{
    private Task<Scenario> Users() => Scenario.CreateAsync(factory);

    [Fact, Trait("Req", "WF-01")]
    public async Task Initiator_creates_a_draft_with_a_number()
    {
        var s = await Users();
        var car = await s.CreateDraftAsync();

        Assert.Equal(CarStatus.Draft, car.Status);
        Assert.Matches(@"^CAR-\d{4}-\d{4}$", car.Number);
        Assert.Equal(s.InitiatorId, car.InitiatorId);
        Assert.Equal("AR-1042", car.PartNumber);
    }

    [Fact, Trait("Req", "WF-11")]
    public async Task New_numbers_never_collide_with_0020_or_below()
    {
        var s = await Users();
        var car = await s.CreateDraftAsync();
        Assert.True(int.Parse(car.Number[^4..]) >= 21, car.Number);
    }

    [Fact, Trait("Req", "WF-02"), Trait("Req", "WF-03"), Trait("Req", "WF-04")]
    public async Task Happy_path_from_draft_to_closed()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Closed);

        Assert.Equal("Quarantined batch AR-1042", car.ContainmentAction);
        Assert.Equal("Wire feed speed drift", car.RootCause);
        Assert.Equal("Recalibrate feeders weekly", car.CorrectiveActionPlan);
        Assert.Equal("Ten batches checked, no porosity", car.VerificationNotes);
        Assert.Empty(car.AvailableTransitions);
    }

    [Fact, Trait("Req", "WF-05")]
    public async Task Approver_rejects_with_comment_and_the_plan_is_kept()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Verification);

        var noComment = await s.MoveAsync(s.Approver, car.Id, Scenario.Step(TransitionCode.T7, car.Version, comment: "  "));
        Assert.Equal(HttpStatusCode.BadRequest, noComment.StatusCode);
        Assert.Equal("Comment", await Scenario.ProblemField(noComment));

        car = await s.MoveOkAsync(s.Approver, car, TransitionCode.T7, comment: "Need evidence from line 3");
        Assert.Equal(CarStatus.CorrectiveAction, car.Status);
        Assert.Equal("Recalibrate feeders weekly", car.CorrectiveActionPlan);

        car = await s.MoveOkAsync(s.Owner, car, TransitionCode.T5, "Recalibrate feeders daily");
        Assert.Equal(CarStatus.Verification, car.Status);
    }

    [Fact, Trait("Req", "WF-06")]
    public async Task Approver_cancels_from_an_open_status_with_comment()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Containment);

        var noComment = await s.MoveAsync(s.Approver, car.Id, Scenario.Step(TransitionCode.T8, car.Version));
        Assert.Equal(HttpStatusCode.BadRequest, noComment.StatusCode);

        car = await s.MoveOkAsync(s.Approver, car, TransitionCode.T8, comment: "Raised twice");
        Assert.Equal(CarStatus.Cancelled, car.Status);
    }

    [Theory, Trait("Req", "WF-07")]
    [InlineData(TransitionCode.T6)]
    [InlineData(TransitionCode.T3)]
    public async Task Transition_not_in_the_table_is_409(TransitionCode code)
    {
        var s = await Users();
        var car = await s.CreateDraftAsync();
        var response = await s.MoveAsync(s.Approver, car.Id, Scenario.Step(code, car.Version));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact, Trait("Req", "WF-07")]
    public async Task Closed_car_rejects_cancel()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Closed);
        var response = await s.MoveAsync(s.Approver, car.Id, Scenario.Step(TransitionCode.T8, car.Version, comment: "late"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact, Trait("Req", "SEC-04"), Trait("Req", "WF-03")]
    public async Task Initiator_cannot_do_owner_steps()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Containment);
        var response = await s.MoveAsync(s.Initiator, car.Id, Scenario.Step(TransitionCode.T3, car.Version));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact, Trait("Req", "SEC-04"), Trait("Req", "WF-03")]
    public async Task Owner_who_is_not_assigned_cannot_do_owner_steps()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Containment);
        var otherOwner = await factory.CreateUserAsync($"owner-other-{Guid.NewGuid():N}"[..20], CarRoles.Owner);
        using var other = factory.ClientFor(otherOwner, CarRoles.Owner);

        var response = await s.MoveAsync(other, car.Id, Scenario.Step(TransitionCode.T3, car.Version));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact, Trait("Req", "SEC-04"), Trait("Req", "WF-03")]
    public async Task Approver_who_is_not_the_owner_cannot_do_owner_steps()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Open);
        var response = await s.MoveAsync(s.Approver, car.Id, Scenario.Step(TransitionCode.T2, car.Version));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory, Trait("Req", "SEC-03"), Trait("Req", "WF-04"), Trait("Req", "WF-05"), Trait("Req", "WF-06")]
    [InlineData(TransitionCode.T6)]
    [InlineData(TransitionCode.T7)]
    [InlineData(TransitionCode.T8)]
    public async Task Owner_cannot_do_approver_steps(TransitionCode code)
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Verification);
        var response = await s.MoveAsync(s.Owner, car.Id, Scenario.Step(code, car.Version, comment: "trying"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact, Trait("Req", "WF-02")]
    public async Task Approver_who_did_not_raise_it_cannot_open_it()
    {
        var s = await Users();
        var car = await s.CreateDraftAsync();
        var response = await s.MoveAsync(s.Approver, car.Id, Scenario.Step(TransitionCode.T1, car.Version));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact, Trait("Req", "WF-02")]
    public async Task Open_needs_every_required_field()
    {
        var s = await Users();
        var car = await s.CreateDraftAsync(s.NewCar() with { Description = "   " });
        var response = await s.MoveAsync(s.Initiator, car.Id, Scenario.Step(TransitionCode.T1, car.Version));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Description", await Scenario.ProblemField(response));
    }

    [Fact, Trait("Req", "WF-02")]
    public async Task Open_rejects_an_owner_without_the_owner_role()
    {
        var s = await Users();
        var car = await s.CreateDraftAsync(s.NewCar() with { OwnerId = s.InitiatorId });
        var response = await s.MoveAsync(s.Initiator, car.Id, Scenario.Step(TransitionCode.T1, car.Version));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("OwnerId", await Scenario.ProblemField(response));
    }

    [Fact, Trait("Req", "WF-02")]
    public async Task Open_rejects_a_due_date_in_the_past()
    {
        var s = await Users();
        var car = await s.CreateDraftAsync(s.NewCar(due: s.Today.AddDays(-1)));
        var response = await s.MoveAsync(s.Initiator, car.Id, Scenario.Step(TransitionCode.T1, car.Version));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("DueDate", await Scenario.ProblemField(response));
    }

    [Fact, Trait("Req", "WF-08")]
    public async Task Second_save_with_the_same_version_gets_409_reload()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Containment);

        var first = await s.MoveAsync(s.Owner, car.Id, Scenario.Step(TransitionCode.T3, car.Version));
        var second = await s.MoveAsync(s.Approver, car.Id, Scenario.Step(TransitionCode.T8, car.Version, comment: "stale"));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("Reload", await Scenario.ProblemTitle(second));
        Assert.Equal(CarStatus.RootCauseAnalysis, (await s.GetAsync(s.Approver, car.Id)).Status);
    }

    [Fact, Trait("Req", "WF-09")]
    public async Task Approver_reassigns_the_owner()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Containment);

        var byOwner = await s.Owner.PostAsJsonAsync($"/api/cars/{car.Id}/reassign", new ReassignRequest(car.Version, s.ApproverId, null), Scenario.Json);
        Assert.Equal(HttpStatusCode.Forbidden, byOwner.StatusCode);

        var toInitiator = await s.Approver.PostAsJsonAsync($"/api/cars/{car.Id}/reassign", new ReassignRequest(car.Version, s.InitiatorId, null), Scenario.Json);
        Assert.Equal(HttpStatusCode.BadRequest, toInitiator.StatusCode);

        var ok = await s.Approver.PostAsJsonAsync($"/api/cars/{car.Id}/reassign", new ReassignRequest(car.Version, s.ApproverId, "Taking it over"), Scenario.Json);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        car = (await ok.Content.ReadFromJsonAsync<CarDetail>(Scenario.Json))!;
        Assert.Equal(s.ApproverId, car.OwnerId);

        // Now the Approver is the assigned owner and can do owner steps.
        await s.MoveOkAsync(s.Approver, car, TransitionCode.T3);
    }

    [Fact, Trait("Req", "WF-10"), Trait("Req", "SEC-04")]
    public async Task Only_the_initiator_edits_and_only_in_draft()
    {
        var s = await Users();
        var car = await s.CreateDraftAsync();
        var other = await factory.CreateUserAsync($"initiator-x-{Guid.NewGuid():N}"[..20], CarRoles.Initiator);
        using var otherClient = factory.ClientFor(other, CarRoles.Initiator);

        UpdateCarRequest Edit(CarDetail c, string title) => new(c.Version, title, c.Description, c.Source, c.Severity, c.Plant, c.Line, c.PartNumber, c.DueDate, c.OwnerId, c.ApproverId);

        var byOther = await otherClient.PutAsJsonAsync($"/api/cars/{car.Id}", Edit(car, "Hijacked"), Scenario.Json);
        Assert.Equal(HttpStatusCode.Forbidden, byOther.StatusCode);

        var mine = await s.Initiator.PutAsJsonAsync($"/api/cars/{car.Id}", Edit(car, "Weld porosity, batch AR-1042"), Scenario.Json);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        car = (await mine.Content.ReadFromJsonAsync<CarDetail>(Scenario.Json))!;

        car = await s.MoveOkAsync(s.Initiator, car, TransitionCode.T1);
        var afterOpen = await s.Initiator.PutAsJsonAsync($"/api/cars/{car.Id}", Edit(car, "Changed later"), Scenario.Json);
        Assert.Equal(HttpStatusCode.Conflict, afterOpen.StatusCode);
    }

    [Fact, Trait("Req", "AUD-01")]
    public async Task Every_change_is_in_history_with_who_and_from_to()
    {
        var s = await Users();
        var car = await s.CarAtAsync(CarStatus.Containment);
        var history = await s.HistoryAsync(car.Id);

        Assert.Equal("Created", history[0].Action);
        var transitions = history.Where(h => h.Action == "Transition").ToList();
        Assert.Equal(2, transitions.Count);
        Assert.Equal((CarStatus.Draft, CarStatus.Open), (transitions[0].FromStatus!.Value, transitions[0].ToStatus!.Value));
        Assert.Equal("initiator", transitions[0].ActorEmail.Split('-')[0]);
        Assert.Equal((CarStatus.Open, CarStatus.Containment), (transitions[1].FromStatus!.Value, transitions[1].ToStatus!.Value));
        Assert.StartsWith("owner-", transitions[1].ActorEmail);
    }

    [Fact, Trait("Req", "AUD-01")]
    public async Task Field_edits_record_old_and_new_values()
    {
        var s = await Users();
        var car = await s.CreateDraftAsync();
        await s.Initiator.PutAsJsonAsync($"/api/cars/{car.Id}",
            new UpdateCarRequest(car.Version, "New title", car.Description, car.Source, Severity.Critical, car.Plant, car.Line, car.PartNumber, car.DueDate, car.OwnerId, car.ApproverId),
            Scenario.Json);

        var history = await s.HistoryAsync(car.Id);
        Assert.Contains(history, h => h is { Action: "FieldChanged", Field: "Title", NewValue: "New title" } && h.OldValue == car.Title);
        Assert.Contains(history, h => h is { Action: "FieldChanged", Field: "Severity", OldValue: "High", NewValue: "Critical" });
    }

    [Fact, Trait("Req", "AUD-01")]
    public async Task A_failed_action_writes_no_history()
    {
        var s = await Users();
        var car = await s.CreateDraftAsync();
        var before = (await s.HistoryAsync(car.Id)).Length;

        await s.MoveAsync(s.Owner, car.Id, Scenario.Step(TransitionCode.T1, car.Version));
        Assert.Equal(before, (await s.HistoryAsync(car.Id)).Length);
    }

    [Fact, Trait("Req", "AUD-02")]
    public async Task History_cannot_be_changed_or_deleted()
    {
        var s = await Users();
        var car = await s.CreateDraftAsync();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CarDbContext>();
        var row = await db.History.FirstAsync(h => h.CarId == car.Id);

        row.Comment = "rewritten";
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        db.ChangeTracker.Clear();

        db.History.Remove(await db.History.FirstAsync(h => h.CarId == car.Id));
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        db.ChangeTracker.Clear();

        // The database triggers block raw SQL too.
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE CarHistory SET Comment = 'x'"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM CarHistory"));
    }

    [Fact, Trait("Req", "UI-01")]
    public async Task List_filters_by_status_and_severity()
    {
        var s = await Users();
        var critical = await s.CreateDraftAsync(s.NewCar(severity: Severity.Critical));
        var open = await s.CarAtAsync(CarStatus.Open, s.NewCar(severity: Severity.Low));

        var drafts = await s.Approver.GetFromJsonAsync<CarListItem[]>("/api/cars?status=Draft&severity=Critical", Scenario.Json);
        Assert.Contains(drafts!, c => c.Id == critical.Id);
        Assert.DoesNotContain(drafts!, c => c.Id == open.Id);
        Assert.All(drafts!, c => Assert.Equal(CarStatus.Draft, c.Status));
    }

    [Fact, Trait("Req", "UI-02")]
    public async Task Dashboard_counts_open_cars()
    {
        var s = await Users();
        await s.CarAtAsync(CarStatus.Open);
        var dashboard = await s.Approver.GetFromJsonAsync<DashboardResponse>("/api/dashboard", Scenario.Json);

        Assert.True(dashboard!.Open >= 1);
        Assert.True(dashboard.ByStatus["Open"] >= 1);
        Assert.False(dashboard.ByStatus.ContainsKey("Closed"));
    }
}
