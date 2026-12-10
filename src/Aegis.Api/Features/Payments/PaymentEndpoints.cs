using System.Text.Json;
using Aegis.Api.Infrastructure.Persistence;
using Aegis.Api.Infrastructure.Realtime;
using Aegis.Domain;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Api.Features.Payments;

/// <summary>
/// Vertical slice "Payments": todos os endpoints da feature num lugar só.
/// Para entender a feature, você lê esta pasta, não 5 camadas espalhadas.
/// </summary>
public static class PaymentEndpoints
{
    public static IEndpointRouteBuilder MapPayments(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/payments").WithTags("Payments");

        group.MapPost("/", SubmitPayment.Handle)
            .WithName("SubmitPayment")
            .WithSummary("Cria uma ordem de pagamento (exige header Idempotency-Key)");

        group.MapGet("/", async (AegisDbContext db, CancellationToken ct) =>
        {
            var orders = await db.PaymentOrders.AsNoTracking()
                .OrderByDescending(p => p.CreatedAt).Take(50).ToListAsync(ct);
            return orders.Select(PaymentDto.From);
        }).WithSummary("Lista as 50 ordens mais recentes");

        group.MapGet("/{id:guid}", async (Guid id, AegisDbContext db, CancellationToken ct) =>
            await db.PaymentOrders.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct) is { } p
                ? Results.Ok(PaymentDto.From(p))
                : Results.NotFound());

        group.MapPost("/{id:guid}/review", async (
            Guid id, ManualReviewRequest body, AegisDbContext db,
            PaymentEventsBroadcaster events, TimeProvider clock, CancellationToken ct) =>
        {
            var order = await db.PaymentOrders.SingleOrDefaultAsync(p => p.Id == id, ct);
            if (order is null) return Results.NotFound();
            try
            {
                order.ResolveManualReview(body.Approve, body.Analyst, body.Note, clock.GetUtcNow());
                await db.SaveChangesAsync(ct);
            }
            catch (DomainException ex) { return Results.Problem(ex.Message, statusCode: 409); }
            catch (DbUpdateConcurrencyException) { return Results.Problem("A ordem foi alterada por outro processo. Recarregue.", statusCode: 409); }

            var dto = PaymentDto.From(order);
            events.Publish(new PaymentEvent("payment.updated", order.Id, dto));
            return Results.Ok(dto);
        }).WithSummary("Analista humano aprova ou rejeita uma ordem em ManualReview");

        // Server-Sent Events: conexão HTTP longa, servidor → navegador.
        group.MapGet("/stream", async (HttpContext http, PaymentEventsBroadcaster events, CancellationToken ct) =>
        {
            http.Response.Headers.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers["X-Accel-Buffering"] = "no"; // desliga buffer do nginx

            await http.Response.WriteAsync(": connected\n\n", ct);
            await http.Response.Body.FlushAsync(ct);

            await foreach (var evt in events.Subscribe(ct))
            {
                var json = JsonSerializer.Serialize(evt, JsonSerializerOptions.Web);
                await http.Response.WriteAsync($"event: {evt.Type}\ndata: {json}\n\n", ct);
                await http.Response.Body.FlushAsync(ct);
            }
        }).ExcludeFromDescription();

        return app;
    }
}
