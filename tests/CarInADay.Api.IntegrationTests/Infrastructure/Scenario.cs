using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CarInADay.Api.Contracts;
using CarInADay.Domain;

namespace CarInADay.Api.IntegrationTests.Infrastructure;

/// <summary>Three synthetic users and helpers to walk a CAR through the workflow over HTTP.</summary>
public sealed class Scenario
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public required CarApiFactory Factory { get; init; }
    public required string InitiatorId { get; init; }
    public required string OwnerId { get; init; }
    public required string ApproverId { get; init; }
    public required HttpClient Initiator { get; init; }
    public required HttpClient Owner { get; init; }
    public required HttpClient Approver { get; init; }

    public static async Task<Scenario> CreateAsync(CarApiFactory f, string? suffix = null)
    {
        suffix ??= Guid.NewGuid().ToString("N")[..6];
        var i = await f.CreateUserAsync($"initiator-{suffix}", CarRoles.Initiator);
        var o = await f.CreateUserAsync($"owner-{suffix}", CarRoles.Owner);
        var a = await f.CreateUserAsync($"approver-{suffix}", CarRoles.Approver);
        return new Scenario
        {
            Factory = f,
            InitiatorId = i,
            OwnerId = o,
            ApproverId = a,
            Initiator = f.ClientFor(i, CarRoles.Initiator),
            Owner = f.ClientFor(o, CarRoles.Owner),
            Approver = f.ClientFor(a, CarRoles.Approver),
        };
    }

    public DateOnly Today => DateOnly.FromDateTime(Factory.Clock.GetUtcNow().UtcDateTime);

    public CreateCarRequest NewCar(string title = "Weld porosity on frame batch AR-1042", Severity severity = Severity.High, DateOnly? due = null, string? description = null) =>
        new(title, description ?? "Porosity found on welds of Acme Rockets frame batch.", "Internal audit", severity,
            "Acme Rockets Plant 1", "Line 3", "AR-1042", due ?? Today.AddDays(10), OwnerId, ApproverId);

    public async Task<CarDetail> CreateDraftAsync(CreateCarRequest? request = null)
    {
        var response = await Initiator.PostAsJsonAsync("/api/cars", request ?? NewCar(), Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CarDetail>(Json))!;
    }

    public static TransitionRequest Step(TransitionCode code, int version, string? text = null, string? comment = null) => code switch
    {
        TransitionCode.T3 => new(code, version, text ?? "Quarantined batch AR-1042", null, null, null, comment),
        TransitionCode.T4 => new(code, version, null, text ?? "Wire feed speed drift", null, null, comment),
        TransitionCode.T5 => new(code, version, null, null, text ?? "Recalibrate feeders weekly", null, comment),
        TransitionCode.T6 => new(code, version, null, null, null, text ?? "Ten batches checked, no porosity", comment),
        _ => new(code, version, null, null, null, null, comment ?? text),
    };

    public async Task<HttpResponseMessage> MoveAsync(HttpClient who, int id, TransitionRequest request) =>
        await who.PostAsJsonAsync($"/api/cars/{id}/transitions", request, Json);

    public async Task<CarDetail> MoveOkAsync(HttpClient who, CarDetail car, TransitionCode code, string? text = null, string? comment = null)
    {
        var response = await MoveAsync(who, car.Id, Step(code, car.Version, text, comment));
        Assert.True(response.IsSuccessStatusCode, $"{code} failed: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CarDetail>(Json))!;
    }

    /// <summary>Create a CAR and move it to the given status by the right people.</summary>
    public async Task<CarDetail> CarAtAsync(CarStatus status, CreateCarRequest? request = null)
    {
        var car = await CreateDraftAsync(request);
        (CarStatus Reached, HttpClient Who, TransitionCode Code)[] path =
        [
            (CarStatus.Open, Initiator, TransitionCode.T1),
            (CarStatus.Containment, Owner, TransitionCode.T2),
            (CarStatus.RootCauseAnalysis, Owner, TransitionCode.T3),
            (CarStatus.CorrectiveAction, Owner, TransitionCode.T4),
            (CarStatus.Verification, Owner, TransitionCode.T5),
            (CarStatus.Closed, Approver, TransitionCode.T6),
        ];
        if (status == CarStatus.Cancelled) return await MoveOkAsync(Approver, car, TransitionCode.T8, comment: "Duplicate");
        foreach (var step in path)
        {
            if (car.Status == status) break;
            car = await MoveOkAsync(step.Who, car, step.Code);
        }
        Assert.Equal(status, car.Status);
        return car;
    }

    public async Task<CarDetail> GetAsync(HttpClient who, int id) =>
        (await who.GetFromJsonAsync<CarDetail>($"/api/cars/{id}", Json))!;

    public async Task<HistoryEntry[]> HistoryAsync(int id) =>
        (await Approver.GetFromJsonAsync<HistoryEntry[]>($"/api/cars/{id}/history", Json))!;

    public static async Task<string?> ProblemTitle(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.TryGetProperty("title", out var t) ? t.GetString() : null;

    public static async Task<string?> ProblemField(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.TryGetProperty("field", out var t) ? t.GetString() : null;
}
