# CAR in a Day

Corrective Action Request (CAR) tracking for Acme Rockets: create a CAR, take it through containment, root cause,
corrective action and verification, attach evidence, and notify the right people. All data is synthetic
(`Acme Rockets`, `@acme.test`).

**Stack:** .NET 10 minimal API · EF Core with SQLite · ASP.NET Core Identity and JWT bearer tokens · Angular 20 · Aspire.

## Run it locally

### Once per machine

Requires the .NET 10 SDK, Node.js 20.19 or later, and a trusted dev certificate.

```bash
dotnet dev-certs https --trust

# JWT signing key (256-bit, random). Stored in user-secrets, never in the repo.
dotnet user-secrets set "Jwt:SigningKey" "$(openssl rand -base64 32)" --project src/CarInADay.Api
#   PowerShell: dotnet user-secrets set "Jwt:SigningKey" ([Convert]::ToBase64String((1..32 | % { [byte](Get-Random -Max 256) }))) --project src/CarInADay.Api

# Demo users initiator-1, owner-1, approver-1 @acme.test (prompts for one password)
dotnet run --project src/CarInADay.Tools -- users provision

# Web app: packages and an HTTPS certificate for the dev server
cd web && npm install && npm run cert && cd ..
```

### Every time

```bash
dotnet run --project src/CarInADay.AppHost
```

This starts the API (https://localhost:7127), the web app (**https://localhost:4200**) and the Aspire dashboard
(the link is printed in the console). Sign in at https://localhost:4200 as one of the demo users.

Without Aspire, run them yourself: `dotnet run --project src/CarInADay.Api` and, in `web/`, `npm start`.

### Run the tests

```bash
dotnet test                       # everything
dotnet test --filter Req=WF-07    # tests for one requirement ID
```

No test sends anything real: the tests use fake email and Teams senders, a fake clock, a temporary SQLite file and a
temporary attachment folder.

## Configuration

All secrets go in user-secrets (`--project src/CarInADay.Api`) or environment variables. `appsettings.json` holds
placeholders only.

| Key | Purpose | Default |
|---|---|---|
| `Jwt:SigningKey` | Base64 key, 256 bits or more. **The app will not start without it.** | none |
| `Notifications:TestMailbox` | Outside Production every email goes here. **The app will not start without it.** | `car-test-mailbox@acme.test` in Development |
| `Notifications:AcsConnectionString` | Azure Communication Services Email. Used first if set. | empty |
| `Notifications:Smtp:Host`, `Port`, `EnableSsl`, `UserName`, `Password` | SMTP server, used when ACS is not set. If neither is set, emails are written to the log. | empty |
| `Notifications:SenderAddress` | From address for ACS or SMTP | `car-noreply@acme.test` |
| `Notifications:TeamsWebhookUrl` | The **test** channel's Workflows webhook. If empty, cards are written to the log. | empty |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | Sends telemetry to Application Insights | empty |
| `Plant:TimeZone` | Plant time zone for due dates and the 07:00 reminder | `UTC` |
| `ConnectionStrings:Cars` | SQLite database | `%LOCALAPPDATA%/CarInADay/car-in-a-day.db` |
| `Attachments:Path` | Private attachment folder | `%LOCALAPPDATA%/CarInADay/attachments` |

The database and attachments live outside the repo and the web root, on the machine's encrypted disk.
To start from a clean database, delete `%LOCALAPPDATA%/CarInADay`.

## Users and roles (car-admin)

No endpoint grants roles. An administrator uses the CLI:

```bash
dotnet run --project src/CarInADay.Tools -- users add qa-1@acme.test owner
dotnet run --project src/CarInADay.Tools -- users grant qa-1@acme.test approver
dotnet run --project src/CarInADay.Tools -- users revoke qa-1@acme.test approver
dotnet run --project src/CarInADay.Tools -- users list
```

Roles nest: `Car.Initiator`, then `Car.Owner`, then `Car.Approver`. A signed-in user with none of these roles gets 403
on every `/api/*` route.

## Workflow

| | From | To | Who | Needs |
|---|---|---|---|---|
| T1 | Draft | Open | the CAR's initiator | title, description, source, severity, plant, owner, approver, due date (today or later) |
| T2 | Open | Containment | assigned owner | none |
| T3 | Containment | Root cause analysis | assigned owner | containment action |
| T4 | Root cause analysis | Corrective action | assigned owner | root cause |
| T5 | Corrective action | Verification | assigned owner | corrective action plan |
| T6 | Verification | Closed | any Approver | verification notes |
| T7 | Verification | Corrective action | any Approver | comment |
| T8 | any non-final status | Cancelled | any Approver | comment |

Errors: a transition not in this table returns 409, the wrong person returns 403, a missing field returns 400 naming
the field, and a stale `version` returns 409 with "Reload".

## API

* Swagger UI: **https://localhost:7127/swagger** (Development). Call `POST /auth/login`, copy `accessToken`,
  click **Authorize** and paste it.
* OpenAPI: `https://localhost:7127/openapi/v1.json` (Development), including the bearer scheme.
* `POST /auth/login` returns an access token. Every `/api/*` call sends `Authorization: Bearer <token>`.
* `/health` and `/alive` answer without sign-in.

### Development-only helpers (Approver role)

These run the same code as the background jobs and change no behaviour.

* `POST /api/dev/reminders/run?at=2026-12-20T07:00` runs the reminder job now, as if it were that plant-local time,
  then sends the outbox. Use it to demo overdue reminders and the Teams digest.
* `GET /api/dev/outbox` shows the latest outbox rows and whether they were sent.

## Logs, errors and rate limits

* **Log files:** everything the API logs goes to `logs/car-in-a-day-yyyy-MM-dd.log` in the repo folder (git-ignored),
  one file per day. That includes every HTTP request (in Development), sign-ins, every audited CAR change, every
  notification sent or failed, rejected requests and unexpected errors. Passwords and tokens are never logged.
  Change the folder with `Logging:File:Path`.
* **Global exception handling:** the exception-handling middleware turns rule failures into 400/403/409/413
  ProblemDetails, and any other error into a 500 ProblemDetails with a `traceId`. The full exception is in the log
  file; the response never contains a stack trace outside Development.
* **Rate limiting:** per signed-in user, 300 `/api` calls a minute and 30 uploads a minute; per client address,
  20 sign-in attempts a minute. Over the limit returns 429 with `Retry-After`. Change them under `RateLimits`.
  `/health`, `/alive` and Swagger are not limited.

## Notifications

A workflow action only writes outbox rows, in its own transaction. A background dispatcher sends them every 5 seconds
and retries failures (30 s, 2 min, 10 min, 1 h; marked Failed after 5 attempts), so email being down never blocks a
user. Delivery is at least once.

| Event | Email to | Teams card |
|---|---|---|
| Opened (T1) | owner, named approver | yes |
| Sent to verification (T5) | named approver | no |
| Rejected (T7) | owner | no |
| Closed (T6) | initiator, owner | yes |
| Cancelled (T8) | initiator, owner | yes |
| Owner reassigned | new owner | no |
| Due soon (3 days before) | owner | no |
| Overdue (daily from 07:00 plant time) | owner, plus approver if High or Critical | one daily digest |

Messages carry only the number, title, severity, status, due date, what changed and a link. Outside Production every
email goes to `Notifications:TestMailbox`, with the intended recipient in the subject, for example
`[to owner-1@acme.test]`.

### See the emails locally (Mailpit over SMTP)

[Mailpit](https://mailpit.axllent.org) catches every email in a local web inbox. Nothing leaves the machine.

```powershell
winget install axllent.mailpit        # once
mailpit                               # leave running: SMTP on localhost:1025, inbox at http://localhost:8025

dotnet user-secrets set "Notifications:Smtp:Host" "localhost" --project src/CarInADay.Api
dotnet user-secrets set "Notifications:Smtp:Port" "1025" --project src/CarInADay.Api
```

Restart the API, then open a CAR: the emails appear at http://localhost:8025, addressed to the test mailbox with the
intended recipient in the subject.

To use a real SMTP server instead (for example the organisers' relay), set `Smtp:Host`, `Port` (usually 587),
`EnableSsl` (`true`), `UserName` and `Password` in user-secrets, and set `Notifications:TestMailbox` to the test
inbox. Outside Production the redirect still sends everything to that inbox only.

## Attachments

Up to 20 active files per CAR, 25 MB each (26,214,400 bytes). Allowed types: jpg, jpeg, png, heic, pdf, docx, xlsx,
pptx, txt, csv. The server checks the extension and the file's content signature, so a renamed `.exe` is rejected.
Files are stored under GUID names in a private folder and downloaded only through the API. Removing a file is a
soft delete; it stays in the history.

## Project layout

```
src/CarInADay.Domain/          Car aggregate, the 8-rule workflow table, ownership checks (no EF, no I/O)
src/CarInADay.Infrastructure/  DbContext + automatic audit, attachment store and rules, outbox, senders, reminders
src/CarInADay.Api/             Endpoints, JWT auth and policies, error mapping
src/CarInADay.Tools/           car-admin CLI (users and roles)
src/CarInADay.AppHost/         Aspire: starts the API and the web app
web/                           Angular 20 app
tests/                         Domain unit tests and API integration tests, tagged with requirement IDs
docs/decisions/                One-line decision notes
```

## Cuts, known issues and Day-2 backlog

* **Seed import of the 20 supplied CARs is out of scope.** New CAR numbers still start at `CAR-2026-0021` (WF-11).
* No refresh token: the access token lasts 60 minutes and lives in memory only, so reloading the page signs you out.
* The Playwright end-to-end test is not written; the demo flow is covered by API integration tests.
* Day 2: approver separation of duties, notification preferences, attachment previews and malware scanning, hosted
  deployment and CI, full 8D tooling.
