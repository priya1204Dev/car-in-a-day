using static CarInADay.Domain.Tests.CarTestData;

namespace CarInADay.Domain.Tests;

public sealed class WorkflowTests
{
    private static DomainException Fails(Action action) => Assert.Throws<DomainException>(action);

    [Fact, Trait("Req", "WF-01")]
    public void New_car_is_a_draft_owned_by_its_initiator()
    {
        var car = Car.Create("CAR-2026-0021", Fields(), Initiator);
        Assert.Equal(CarStatus.Draft, car.Status);
        Assert.Equal(Initiator.UserId, car.InitiatorId);
        Assert.Equal("Created", Assert.Single(car.Events).Action);
    }

    [Fact, Trait("Req", "WF-01")]
    public void Draft_needs_a_title()
    {
        var ex = Fails(() => Car.Create("CAR-2026-0021", Fields() with { Title = "   " }, Initiator));
        Assert.Equal("Title", ex.Field);
    }

    [Theory, Trait("Req", "WF-02"), Trait("Req", "WF-03"), Trait("Req", "WF-04")]
    [InlineData(CarStatus.Open)]
    [InlineData(CarStatus.Containment)]
    [InlineData(CarStatus.RootCauseAnalysis)]
    [InlineData(CarStatus.CorrectiveAction)]
    [InlineData(CarStatus.Verification)]
    [InlineData(CarStatus.Closed)]
    [InlineData(CarStatus.Cancelled)]
    public void Every_status_is_reachable_by_the_right_people(CarStatus status) => At(status);

    public static TheoryData<CarStatus, TransitionCode> IllegalPairs()
    {
        var data = new TheoryData<CarStatus, TransitionCode>();
        foreach (var status in Enum.GetValues<CarStatus>())
        foreach (var code in Enum.GetValues<TransitionCode>())
        {
            if (Workflow.Find(code, status) is null) data.Add(status, code);
        }
        return data;
    }

    [Theory, Trait("Req", "WF-07")]
    [MemberData(nameof(IllegalPairs))]
    public void Any_transition_not_in_the_table_is_rejected(CarStatus status, TransitionCode code)
    {
        var car = At(status);
        // Approver plus initiator plus owner rights would not help: the rule itself is missing.
        var ex = Fails(() => car.Apply(code, Approver, Full, Today));
        Assert.Equal(DomainError.NotAllowed, ex.Kind);
        Assert.Equal(status, car.Status);
    }

    [Fact, Trait("Req", "WF-07")]
    public void Closed_and_cancelled_are_final()
    {
        Assert.All(Enum.GetValues<TransitionCode>(), c => Assert.Null(Workflow.Find(c, CarStatus.Closed)));
        Assert.All(Enum.GetValues<TransitionCode>(), c => Assert.Null(Workflow.Find(c, CarStatus.Cancelled)));
    }

    [Fact, Trait("Req", "WF-07")]
    public void The_table_has_exactly_eight_transitions()
    {
        Assert.Equal(8, Workflow.Rules.Length);
        Assert.Equal(6, Enum.GetValues<CarStatus>().Count(s => Workflow.Find(TransitionCode.T8, s) is not null));
    }

    // Actor checks (SEC-04)

    [Theory, Trait("Req", "WF-02"), Trait("Req", "SEC-04")]
    [InlineData("owner")]
    [InlineData("approver")]
    public void Only_the_initiator_opens(string who)
    {
        var car = At(CarStatus.Draft);
        var ex = Fails(() => car.Apply(TransitionCode.T1, who == "owner" ? Owner : Approver, Full, Today));
        Assert.Equal(DomainError.Forbidden, ex.Kind);
    }

    public static TheoryData<CarStatus, TransitionCode> OwnerSteps() => new()
    {
        { CarStatus.Open, TransitionCode.T2 },
        { CarStatus.Containment, TransitionCode.T3 },
        { CarStatus.RootCauseAnalysis, TransitionCode.T4 },
        { CarStatus.CorrectiveAction, TransitionCode.T5 },
    };

    [Theory, Trait("Req", "WF-03"), Trait("Req", "SEC-04")]
    [MemberData(nameof(OwnerSteps))]
    public void Owner_steps_need_the_assigned_owner_even_for_an_approver(CarStatus status, TransitionCode code)
    {
        foreach (var who in new[] { Initiator, OtherOwner, Approver })
        {
            var car = At(status);
            Assert.Equal(DomainError.Forbidden, Fails(() => car.Apply(code, who, Full, Today)).Kind);
        }
    }

    [Fact, Trait("Req", "WF-03"), Trait("Req", "SEC-03")]
    public void Assigned_owner_who_lost_the_owner_role_cannot_move_it()
    {
        var car = At(CarStatus.Open);
        var demoted = new CarActor(Owner.UserId, [CarRoles.Initiator]);
        Assert.Equal(DomainError.Forbidden, Fails(() => car.Apply(TransitionCode.T2, demoted, Full, Today)).Kind);
    }

    [Theory, Trait("Req", "WF-04"), Trait("Req", "WF-05"), Trait("Req", "WF-06")]
    [InlineData(TransitionCode.T6)]
    [InlineData(TransitionCode.T7)]
    [InlineData(TransitionCode.T8)]
    public void Approver_steps_refuse_owner_and_initiator_but_accept_any_approver(TransitionCode code)
    {
        Assert.Equal(DomainError.Forbidden, Fails(() => At(CarStatus.Verification).Apply(code, Owner, Full, Today)).Kind);
        Assert.Equal(DomainError.Forbidden, Fails(() => At(CarStatus.Verification).Apply(code, Initiator, Full, Today)).Kind);

        var car = At(CarStatus.Verification);
        car.Apply(code, OtherApprover, Full, Today); // not the named approver
    }

    // Required fields (WF-02 to WF-06): missing or whitespace-only counts as missing.

    public static TheoryData<string, string?> OpenFieldCases()
    {
        var data = new TheoryData<string, string?>();
        foreach (var field in new[] { "Description", "Source", "Plant", "OwnerId", "ApproverId" })
        {
            data.Add(field, null);
            data.Add(field, "   ");
        }
        return data;
    }

    [Theory, Trait("Req", "WF-02")]
    [MemberData(nameof(OpenFieldCases))]
    public void Open_needs_each_required_field(string field, string? value)
    {
        var f = Fields();
        f = field switch
        {
            "Description" => f with { Description = value },
            "Source" => f with { Source = value },
            "Plant" => f with { Plant = value },
            "OwnerId" => f with { OwnerId = value },
            _ => f with { ApproverId = value },
        };
        var car = At(CarStatus.Draft, f);

        var ex = Fails(() => car.Apply(TransitionCode.T1, Initiator, Full, Today));
        Assert.Equal(DomainError.Validation, ex.Kind);
        Assert.Equal(field, ex.Field);
        Assert.Equal(CarStatus.Draft, car.Status);
    }

    [Fact, Trait("Req", "WF-02")]
    public void Open_needs_a_due_date()
    {
        var car = At(CarStatus.Draft, Fields() with { DueDate = null });
        Assert.Equal("DueDate", Fails(() => car.Apply(TransitionCode.T1, Initiator, Full, Today)).Field);
    }

    public static TheoryData<CarStatus, TransitionCode, string> StepFieldCases() => new()
    {
        { CarStatus.Containment, TransitionCode.T3, "ContainmentAction" },
        { CarStatus.RootCauseAnalysis, TransitionCode.T4, "RootCause" },
        { CarStatus.CorrectiveAction, TransitionCode.T5, "CorrectiveActionPlan" },
        { CarStatus.Verification, TransitionCode.T6, "VerificationNotes" },
        { CarStatus.Verification, TransitionCode.T7, "Comment" },
        { CarStatus.Open, TransitionCode.T8, "Comment" },
    };

    [Theory, Trait("Req", "WF-03"), Trait("Req", "WF-04"), Trait("Req", "WF-05"), Trait("Req", "WF-06")]
    [MemberData(nameof(StepFieldCases))]
    public void Each_step_needs_its_field(CarStatus status, TransitionCode code, string field)
    {
        var who = code is TransitionCode.T6 or TransitionCode.T7 or TransitionCode.T8 ? Approver : Owner;
        foreach (var blank in new[] { null, "", "  \t " })
        {
            var car = At(status);
            var ex = Fails(() => car.Apply(code, who, new TransitionInput(blank, blank, blank, blank, blank), Today));
            Assert.Equal(field, ex.Field);
            Assert.Equal(status, car.Status);
        }
    }

    [Fact, Trait("Req", "WF-05")]
    public void Reject_keeps_the_plan_so_the_owner_can_revise_it()
    {
        var car = At(CarStatus.Verification);
        car.Apply(TransitionCode.T7, Approver, new TransitionInput(Comment: "Evidence missing"), Today);
        Assert.Equal("Recalibrate weekly", car.CorrectiveActionPlan);

        car.Apply(TransitionCode.T5, Owner, new TransitionInput(), Today); // keeps the saved plan
        car.Apply(TransitionCode.T7, Approver, new TransitionInput(Comment: "Still missing"), Today);
        car.Apply(TransitionCode.T5, Owner, new TransitionInput(CorrectiveActionPlan: "Recalibrate daily"), Today);
        Assert.Equal("Recalibrate daily", car.CorrectiveActionPlan);
    }

    [Fact, Trait("Req", "WF-02")]
    public void Text_limits_are_enforced()
    {
        Assert.Equal("Title", Fails(() => Car.Create("CAR-2026-0021", Fields() with { Title = new string('t', 201) }, Initiator)).Field);
        Car.Create("CAR-2026-0021", Fields() with { Title = new string('t', 200), Description = new string('d', 4000) }, Initiator);
        Assert.Equal("Description", Fails(() => Car.Create("CAR-2026-0021", Fields(description: new string('d', 4001)), Initiator)).Field);
    }

    [Fact, Trait("Req", "AUD-01")]
    public void Transitions_record_from_to_and_comment()
    {
        var car = At(CarStatus.Verification);
        car.ClearEvents();
        car.Apply(TransitionCode.T7, Approver, new TransitionInput(Comment: "Evidence missing"), Today);

        var ev = Assert.Single(car.Events);
        Assert.Equal((CarStatus.Verification, CarStatus.CorrectiveAction, "Evidence missing"), (ev.FromStatus!.Value, ev.ToStatus!.Value, ev.Comment));
    }
}
