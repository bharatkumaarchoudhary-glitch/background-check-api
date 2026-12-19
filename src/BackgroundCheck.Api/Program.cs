using System.Text.Json.Serialization;
using BackgroundCheck.Api;
using BackgroundCheck.Api.Infrastructure;
using BackgroundCheck.Domain;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.Configure<ScreeningRulesOptions>(builder.Configuration.GetSection("ScreeningRules"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new BusinessCalendar(sp.GetRequiredService<IOptions<ScreeningRulesOptions>>().Value.Holidays));
builder.Services.AddSingleton<ApiKeyRegistry>();
builder.Services.AddSingleton<IOrderRepository, InMemoryOrderRepository>();
builder.Services.AddSingleton<IIdempotencyStore, InMemoryIdempotencyStore>();
builder.Services.AddSingleton<OrderEndpoints>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

// Business-rule and concurrency failures become clear 4xx answers instead of 500s.
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (DomainException ex)
    {
        await Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Action not allowed", detail: ex.Message)
            .ExecuteAsync(context);
    }
    catch (ConcurrencyException ex)
    {
        await Results.Problem(statusCode: StatusCodes.Status412PreconditionFailed, title: "Version conflict", detail: ex.Message)
            .ExecuteAsync(context);
    }
});

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

var orders = app.MapGroup("/api/orders");

orders.MapPost("/", async (
        CreateOrderRequest request,
        HttpContext http,
        IOrderRepository repository,
        IIdempotencyStore idempotency,
        TimeProvider clock,
        CancellationToken ct) =>
    {
        var key = http.Request.Headers["Idempotency-Key"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(key))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "Idempotency-Key header is required for creating orders.");
        }

        var actor = http.Actor();
        Guid orderId;
        bool created;
        try
        {
            (orderId, created) = await idempotency.GetOrCreateAsync(key, async () =>
            {
                var candidate = new Candidate(
                    request.Candidate.FullName,
                    request.Candidate.Email,
                    request.Candidate.DateOfBirth,
                    request.Candidate.NationalIdLast4);

                var order = ScreeningOrder.Create(request.EmployerReference, candidate, request.Checks, actor, clock.GetUtcNow());
                await repository.AddAsync(order, ct);
                return order.Id;
            });
        }
        catch (DomainException ex)
        {
            // Invalid input on create is a client error, not a state conflict.
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid order", detail: ex.Message);
        }

        var view = OrderView.From((await repository.GetAsync(orderId, ct))!);
        return created ? Results.Created($"/api/orders/{orderId}", view) : Results.Ok(view);
    })
    .RequireRole(Roles.Recruiter);

orders.MapGet("/{id:guid}", async (Guid id, IOrderRepository repository, CancellationToken ct) =>
        await repository.GetAsync(id, ct) is { } order ? Results.Ok(OrderView.From(order)) : Results.NotFound())
    .RequireRole(Roles.Recruiter, Roles.Vendor, Roles.Adjudicator);

orders.MapGet("/{id:guid}/audit", async (Guid id, IOrderRepository repository, CancellationToken ct) =>
        await repository.GetAsync(id, ct) is { } order ? Results.Ok(order.AuditTrail) : Results.NotFound())
    .RequireRole(Roles.Recruiter, Roles.Adjudicator);

orders.MapPost("/{id:guid}/checks/{checkId:guid}/start", (Guid id, Guid checkId, HttpContext http, OrderEndpoints e, CancellationToken ct) =>
        e.Change(id, http, (o, actor, now) => o.StartCheck(checkId, actor, now), ct))
    .RequireRole(Roles.Vendor);

orders.MapPost("/{id:guid}/checks/{checkId:guid}/result", (Guid id, Guid checkId, CheckResultRequest body, HttpContext http, OrderEndpoints e, CancellationToken ct) =>
        e.Change(id, http, (o, actor, now) => o.RecordResult(checkId, body.Result, body.Summary, actor, now), ct))
    .RequireRole(Roles.Vendor);

orders.MapPost("/{id:guid}/adjudication", (Guid id, AdjudicationRequest body, HttpContext http, OrderEndpoints e, BusinessCalendar calendar, IOptions<ScreeningRulesOptions> rules, CancellationToken ct) =>
        e.Change(id, http, (o, actor, now) =>
            o.Adjudicate(body.Decision, actor, now, calendar, rules.Value.ResponseWindowBusinessDays), ct))
    .RequireRole(Roles.Adjudicator);

orders.MapPost("/{id:guid}/disputes", (Guid id, DisputeRequest body, HttpContext http, OrderEndpoints e, CancellationToken ct) =>
        e.Change(id, http, (o, actor, now) => o.OpenDispute(body.Reason, actor, now), ct))
    .RequireRole(Roles.Recruiter, Roles.Adjudicator);

orders.MapPost("/{id:guid}/disputes/resolution", (Guid id, ResolveDisputeRequest body, HttpContext http, OrderEndpoints e, CancellationToken ct) =>
        e.Change(id, http, (o, actor, now) => o.ResolveDispute(body.Outcome, actor, now), ct))
    .RequireRole(Roles.Adjudicator);

orders.MapPost("/{id:guid}/adverse-action/final", (Guid id, HttpContext http, OrderEndpoints e, CancellationToken ct) =>
        e.Change(id, http, (o, actor, now) => o.FinalizeAdverseAction(actor, now), ct))
    .RequireRole(Roles.Adjudicator);

orders.MapPost("/{id:guid}/cancel", (Guid id, CancelRequest body, HttpContext http, OrderEndpoints e, CancellationToken ct) =>
        e.Change(id, http, (o, actor, now) => o.Cancel(body.Reason ?? string.Empty, actor, now), ct))
    .RequireRole(Roles.Recruiter);

app.Run();

/// <summary>Shared plumbing for every state-changing endpoint.</summary>
internal sealed class OrderEndpoints(IOrderRepository repository, TimeProvider clock)
{
    /// <summary>
    /// Loads the order, honours an optional If-Match version header (optimistic concurrency),
    /// applies the change atomically and returns the new state with an ETag.
    /// </summary>
    public async Task<IResult> Change(
        Guid id, HttpContext http, Action<ScreeningOrder, string, DateTimeOffset> change, CancellationToken ct)
    {
        int? expectedVersion = int.TryParse(http.Request.Headers.IfMatch.FirstOrDefault()?.Trim('"'), out var v) ? v : null;
        var actor = http.Actor();

        var order = await repository.UpdateAsync(id, expectedVersion, o => change(o, actor, clock.GetUtcNow()), ct);
        if (order is null)
        {
            return Results.NotFound();
        }

        http.Response.Headers.ETag = $"\"{order.Version}\"";
        return Results.Ok(OrderView.From(order));
    }
}

public partial class Program;
