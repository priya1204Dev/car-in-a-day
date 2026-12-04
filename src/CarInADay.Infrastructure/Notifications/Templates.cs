using System.Net;
using System.Text.Json;
using CarInADay.Domain;

namespace CarInADay.Infrastructure.Notifications;

/// <summary>
/// Everything a notification may contain (NOT-03). There is deliberately no slot for the
/// description, root cause, comments or attachments, so they can never leak into an email or card.
/// </summary>
public sealed record NotificationPayload(
    string Number,
    string Title,
    string Severity,
    string Status,
    string? DueDate,
    string WhatChanged,
    string Link,
    IReadOnlyList<NotificationPayload>? Items = null)
{
    public static NotificationPayload From(Car car, string whatChanged, string baseUrl) => new(
        car.Number,
        car.Title,
        car.Severity.ToString(),
        car.Status.ToString(),
        car.DueDate?.ToString("yyyy-MM-dd"),
        whatChanged,
        $"{baseUrl.TrimEnd('/')}/cars/{car.Id}");
}

public static class Templates
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize(NotificationPayload p) => JsonSerializer.Serialize(p, Json);

    public static NotificationPayload Deserialize(string json) =>
        JsonSerializer.Deserialize<NotificationPayload>(json, Json)!;

    /// <summary>Email subject and HTML body. Every value is HTML-encoded.</summary>
    public static EmailMessage Email(string to, NotificationPayload p)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

        if (p.Items is { } items)
        {
            var rows = string.Concat(items.Select(i =>
                $"<li><a href=\"{E(i.Link)}\">{E(i.Number)}</a> {E(i.Title)} ({E(i.Severity)}, due {E(i.DueDate)})</li>"));
            return new EmailMessage(to, p.WhatChanged, $"<p>{E(p.WhatChanged)}</p><ul>{rows}</ul>");
        }

        var subject = $"{p.Number} {p.WhatChanged}: {p.Title}";
        var body = $"""
            <p><strong>{E(p.WhatChanged)}</strong></p>
            <table>
              <tr><td>CAR</td><td>{E(p.Number)}</td></tr>
              <tr><td>Title</td><td>{E(p.Title)}</td></tr>
              <tr><td>Severity</td><td>{E(p.Severity)}</td></tr>
              <tr><td>Status</td><td>{E(p.Status)}</td></tr>
              <tr><td>Due date</td><td>{E(p.DueDate)}</td></tr>
            </table>
            <p><a href="{E(p.Link)}">Open the CAR</a></p>
            """;
        return new EmailMessage(to, subject, body);
    }

    /// <summary>Adaptive Card for a Teams Workflows webhook. JSON serialisation escapes every value.</summary>
    public static string TeamsCard(NotificationPayload p)
    {
        object[] body = p.Items is { } items
            ?
            [
                new { type = "TextBlock", text = p.WhatChanged, weight = "Bolder", size = "Medium", wrap = true },
                .. items.Select(i => new { type = "TextBlock", text = $"{i.Number} · {i.Title} · {i.Severity} · due {i.DueDate}", wrap = true }),
            ]
            :
            [
                new { type = "TextBlock", text = $"{p.Number}: {p.WhatChanged}", weight = "Bolder", size = "Medium", wrap = true },
                new
                {
                    type = "FactSet",
                    facts = new[]
                    {
                        new { title = "Title", value = p.Title },
                        new { title = "Severity", value = p.Severity },
                        new { title = "Status", value = p.Status },
                        new { title = "Due date", value = p.DueDate ?? "" },
                    },
                },
            ];

        var card = new Dictionary<string, object>
        {
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["type"] = "AdaptiveCard",
            ["version"] = "1.4",
            ["body"] = body,
            ["actions"] = p.Items is null
                ? new object[] { new { type = "Action.OpenUrl", title = "Open the CAR", url = p.Link } }
                : [],
        };

        return JsonSerializer.Serialize(new
        {
            type = "message",
            attachments = new[] { new { contentType = "application/vnd.microsoft.card.adaptive", content = card } },
        });
    }
}
