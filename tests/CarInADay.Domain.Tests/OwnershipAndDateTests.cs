using static CarInADay.Domain.Tests.CarTestData;

namespace CarInADay.Domain.Tests;

public sealed class OwnershipAndDateTests
{
    [Fact, Trait("Req", "WF-10"), Trait("Req", "SEC-04")]
    public void Only_the_initiator_edits_and_only_in_draft()
    {
        var car = At(CarStatus.Draft);
        Assert.Equal(DomainError.Forbidden, Assert.Throws<DomainException>(() => car.UpdateDraft(Fields(), Approver)).Kind);

        car.UpdateDraft(Fields() with { Title = "Updated title" }, Initiator);
        Assert.Equal("Updated title", car.Title);

        car = At(CarStatus.Open);
        Assert.Equal(DomainError.NotAllowed, Assert.Throws<DomainException>(() => car.UpdateDraft(Fields(), Initiator)).Kind);
    }

    [Fact, Trait("Req", "WF-09")]
    public void Only_an_approver_reassigns_and_not_on_a_final_car()
    {
        var car = At(CarStatus.Containment);
        Assert.Equal(DomainError.Forbidden, Assert.Throws<DomainException>(() => car.ReassignOwner(OtherOwner.UserId, Owner, null)).Kind);

        car.ReassignOwner(OtherOwner.UserId, Approver, "Shift change");
        Assert.Equal(OtherOwner.UserId, car.OwnerId);
        Assert.Contains(car.Events, e => e.Action == "Reassigned");

        // The old owner can no longer move it; the new one can.
        Assert.Throws<DomainException>(() => car.Apply(TransitionCode.T3, Owner, Full, Today));
        car.Apply(TransitionCode.T3, OtherOwner, Full, Today);

        var closed = At(CarStatus.Closed);
        Assert.Equal(DomainError.NotAllowed, Assert.Throws<DomainException>(() => closed.ReassignOwner(OtherOwner.UserId, Approver, null)).Kind);
    }

    [Fact, Trait("Req", "WF-02")]
    public void Due_yesterday_is_rejected_at_open()
    {
        var car = At(CarStatus.Draft, Fields(due: Today.AddDays(-1)));
        var ex = Assert.Throws<DomainException>(() => car.Apply(TransitionCode.T1, Initiator, Full, Today));
        Assert.Equal("DueDate", ex.Field);
    }

    [Fact, Trait("Req", "WF-02"), Trait("Req", "NOT-08")]
    public void Due_today_is_accepted_and_not_overdue_until_the_next_plant_day()
    {
        var car = At(CarStatus.Draft, Fields(due: Today));
        car.Apply(TransitionCode.T1, Initiator, Full, Today);

        Assert.False(car.IsOverdue(Today));
        Assert.True(car.IsOverdue(Today.AddDays(1)));
    }

    [Theory, Trait("Req", "NOT-08")]
    [InlineData(CarStatus.Draft)]
    [InlineData(CarStatus.Closed)]
    [InlineData(CarStatus.Cancelled)]
    public void Drafts_and_final_cars_are_never_overdue(CarStatus status)
    {
        var car = At(status);
        Assert.False(car.IsOverdue(Today.AddYears(1)));
    }

    [Fact, Trait("Req", "ATT-06")]
    public void Attachment_rights_follow_the_car()
    {
        var car = At(CarStatus.Open);
        Assert.True(car.CanAddAttachment(Initiator));
        Assert.True(car.CanAddAttachment(Owner));
        Assert.True(car.CanAddAttachment(OtherApprover));
        Assert.False(car.CanAddAttachment(OtherOwner));
    }

    [Fact, Trait("Req", "SEC-03")]
    public void Roles_nest()
    {
        Assert.True(Approver.HasOwnerRole);
        Assert.True(Owner.HasOwnerRole);
        Assert.False(Initiator.HasOwnerRole);
        Assert.False(Owner.IsApprover);
    }
}
