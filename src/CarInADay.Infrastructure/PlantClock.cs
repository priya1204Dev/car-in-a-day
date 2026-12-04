using Microsoft.Extensions.Configuration;

namespace CarInADay.Infrastructure;

/// <summary>
/// Plant-local time from the injected TimeProvider, so tests can move the clock.
/// Plant:TimeZone is an IANA or Windows zone id; it defaults to UTC.
/// </summary>
public sealed class PlantClock(TimeProvider time, IConfiguration config)
{
    public TimeZoneInfo Zone { get; } =
        TimeZoneInfo.FindSystemTimeZoneById(config["Plant:TimeZone"] is { Length: > 0 } id ? id : "UTC");

    public DateTime UtcNow => time.GetUtcNow().UtcDateTime;

    public DateTime LocalNow => TimeZoneInfo.ConvertTimeFromUtc(UtcNow, Zone);

    public DateOnly Today => DateOnly.FromDateTime(LocalNow);

    public DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);
}
