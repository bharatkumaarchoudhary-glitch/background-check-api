# Background Check Order API

An ASP.NET Core (.NET 8) API for running employment background screening orders end to end:
ordering checks, receiving results from researchers and data vendors, reviewing "consider"
results, and the pre-adverse / adverse action process with a candidate response window and
disputes. Every step is validated by a domain model and written to an append-only audit trail.

It is built around the problems that matter in this industry: duplicate orders from client
retries, two systems updating the same order at once, personal data leaking into logs, and
decisions made before the candidate has had the chance to respond.

> The workflow follows the general shape of the US FCRA adverse action process
> (pre-adverse notice, a response window, then a final notice). It is an engineering
> example, not legal advice: response windows and notice content are configurable and
> should come from your compliance team.

## Order lifecycle

```mermaid
stateDiagram-v2
    [*] --> Submitted
    Submitted --> InProgress: vendor starts or reports a check
    InProgress --> Completed: all checks clear
    InProgress --> ReviewRequired: any check is "consider"
    ReviewRequired --> Completed: reviewer proceeds
    ReviewRequired --> PreAdverseAction: reviewer starts adverse action
    PreAdverseAction --> Disputed: candidate disputes
    Disputed --> Completed: record corrected
    Disputed --> PreAdverseAction: record confirmed
    PreAdverseAction --> AdverseActionFinal: response window has passed
    Submitted --> Cancelled
    InProgress --> Cancelled
    ReviewRequired --> Cancelled
```

Final adverse action is refused while the response window is open (default 5 business days,
skipping weekends and configured holidays) and while a dispute is unresolved.

## What it demonstrates

| Problem | How it is handled |
|---|---|
| A client times out and retries `POST /orders` | `Idempotency-Key` header is required; a retry returns the original order, and concurrent duplicates create exactly one |
| Vendor and reviewer update the same order at once | Per-order serialisation plus optimistic concurrency: send `If-Match` with the last `ETag`, a stale version gets `412` |
| Actions in the wrong order (e.g. final notice too early) | Rich domain model rejects invalid transitions with a clear `409` and reason |
| Personal data in logs and responses | Only the last 4 digits of the national ID are stored; `Candidate.ToString()` prints initials and a masked ID; responses omit DOB and email |
| "Who did what, when?" from an auditor | Append-only audit trail of every change with actor and timestamp |
| Different callers, different permissions | API key per client mapped to a role (Recruiter, Vendor, Adjudicator), checked per endpoint |
| Time-dependent rules that are hard to test | All rules take the current time as input; the API uses `TimeProvider` |

## Run it

Requirements: .NET 8 SDK.

```bash
dotnet test                                   # 26 tests
dotnet run --project src/BackgroundCheck.Api  # http://localhost:5199
```

Development API keys are in `appsettings.Development.json`:
`dev-recruiter-key`, `dev-vendor-key`, `dev-adjudicator-key`.
`src/BackgroundCheck.Api/requests.http` walks through a full order, including a dispute.

```bash
curl -X POST http://localhost:5199/api/orders \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: dev-recruiter-key" \
  -H "Idempotency-Key: req-2041-attempt" \
  -d '{"employerReference":"REQ-2041",
       "candidate":{"fullName":"Jordan Ellis","email":"jordan@example.com","dateOfBirth":"1990-06-15","nationalIdLast4":"4821"},
       "checks":["CriminalCounty","EmploymentVerification"]}'
```

## Endpoints

| Method | Path | Role |
|---|---|---|
| POST | `/api/orders` | Recruiter |
| GET | `/api/orders/{id}` | any |
| GET | `/api/orders/{id}/audit` | Recruiter, Adjudicator |
| POST | `/api/orders/{id}/checks/{checkId}/start` | Vendor |
| POST | `/api/orders/{id}/checks/{checkId}/result` | Vendor |
| POST | `/api/orders/{id}/adjudication` | Adjudicator |
| POST | `/api/orders/{id}/disputes` | Recruiter, Adjudicator |
| POST | `/api/orders/{id}/disputes/resolution` | Adjudicator |
| POST | `/api/orders/{id}/adverse-action/final` | Adjudicator |
| POST | `/api/orders/{id}/cancel` | Recruiter |

Errors use RFC 7807 problem details: `400` invalid input, `401`/`403` auth, `404` unknown
order, `409` action not allowed in the current status, `412` version conflict.

## Project layout

```
src/BackgroundCheck.Domain   order aggregate, business calendar, candidate (no dependencies)
src/BackgroundCheck.Api      minimal API, API-key roles, repository, idempotency store
tests/BackgroundCheck.Tests  xUnit tests for the workflow, calendar, PII masking and concurrency
```

Storage sits behind `IOrderRepository` with an in-memory implementation. The interface's
`UpdateAsync(id, expectedVersion, change)` maps directly to a database
`UPDATE ... WHERE id = @id AND version = @version`.

## Roadmap

- PostgreSQL repository with EF Core and a `version` concurrency token
- Transactional outbox publishing order events to the employer's ATS
- Signed vendor webhooks instead of vendor API calls
- OAuth 2.0 client credentials in place of API keys

## Author

Bharat Kumar Choudhary · [Zerolock Systems](https://zerolocksystems.help) · hello@zerolocksystems.help

## License

MIT
