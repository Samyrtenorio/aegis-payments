using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aegis.Api.Infrastructure.Outbox;
using Aegis.Api.Infrastructure.Persistence;
using Aegis.Api.Infrastructure.Realtime;
using Aegis.Contracts;
using Aegis.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Aegis.Api.Features.Payments;

/// <summary>
/// POST /api/payments — cria uma ordem de pagamento de forma IDEMPOTENTE.
///
/// O problema: o cliente envia uma transferência, o servidor processa, mas a
/// resposta se perde (timeout). O cliente tenta de novo. Sem proteção, o dinheiro
/// sai duas vezes.
///
/// A solução tem 4 garantias, todas aqui:
///  1. Mesma chave + mesmo payload  → devolve a resposta original (replay), sem novo efeito.
///  2. Mesma chave + payload diferente → 422 (uso indevido da chave).
///  3. Duas requisições simultâneas com a mesma chave → o índice UNIQUE do banco
///     deixa só uma vencer; a outra recebe o replay.
///  4. Atomicidade: registro da chave + ordem + evento do outbox são gravados em UM
///     único SaveChanges (uma transação). Ou tudo existe, ou nada existe.
/// </summary>
public static class SubmitPayment
{
    public const string IdempotencyHeader = "Idempotency-Key";
    public const string ClientHeader = "X-Client-Id";

    public static async Task<IResult> Handle(
        SubmitPaymentRequest request,
        HttpContext http,
        AegisDbContext db,
        PaymentEventsBroadcaster events,
        TimeProvider clock,
        CancellationToken ct)
    {
        var key = http.Request.Headers[IdempotencyHeader].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
            return Results.Problem($"Header {IdempotencyHeader} é obrigatório (até 128 caracteres).", statusCode: 400);

        var clientId = http.Request.Headers[ClientHeader].ToString() is { Length: > 0 } c ? c : "demo-client";
        var requestHash = Hash(request);

        // Caminho rápido: a chave já foi usada?
        var existing = await db.IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(r => r.ClientId == clientId && r.Key == key, ct);
        if (existing is not null)
            return Replay(existing, requestHash, http);

        PaymentOrder order;
        try
        {
            order = PaymentOrder.Submit(
                clientId, request.Amount, request.Currency, request.Channel,
                new Beneficiary(request.Beneficiary.Name, request.Beneficiary.Country.ToUpperInvariant(),
                                request.Beneficiary.AccountNumber, request.Beneficiary.BankCode),
                request.Purpose, clock.GetUtcNow());
        }
        catch (DomainException ex)
        {
            return Results.Problem(ex.Message, statusCode: 422);
        }

        var dto = PaymentDto.From(order);
        db.PaymentOrders.Add(order);
        db.OutboxMessages.Add(OutboxMessage.From(new PaymentOrderSubmitted(
            order.Id, order.ClientId, order.Amount, order.Currency, order.Channel.ToString(),
            order.Beneficiary.Name, order.Beneficiary.Country, order.Purpose, order.CreatedAt)));
        db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            ClientId = clientId,
            Key = key,
            RequestHash = requestHash,
            StatusCode = StatusCodes.Status201Created,
            ResponseBody = JsonSerializer.Serialize(dto, JsonOptions),
        });

        try
        {
            await db.SaveChangesAsync(ct); // ← uma transação: chave + ordem + outbox
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Corrida: outra requisição com a mesma chave gravou primeiro.
            // Nada do NOSSO lado foi salvo (a transação inteira falhou). Devolvemos o resultado dela.
            db.ChangeTracker.Clear();
            var winner = await db.IdempotencyRecords.AsNoTracking()
                .SingleAsync(r => r.ClientId == clientId && r.Key == key, ct);
            return Replay(winner, requestHash, http);
        }

        events.Publish(new PaymentEvent("payment.created", order.Id, dto));
        return Results.Created($"/api/payments/{order.Id}", dto);
    }

    private static IResult Replay(IdempotencyRecord record, string requestHash, HttpContext http)
    {
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(record.RequestHash), Encoding.UTF8.GetBytes(requestHash)))
        {
            return Results.Problem(
                "Esta Idempotency-Key já foi usada com um payload diferente.", statusCode: 422);
        }

        http.Response.Headers["Idempotent-Replayed"] = "true";
        return Results.Content(record.ResponseBody, "application/json", Encoding.UTF8, record.StatusCode);
    }

    /// <summary>SHA-256 do payload normalizado (JSON). Detecta reuso da chave com outro conteúdo.</summary>
    private static string Hash(SubmitPaymentRequest request) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions)));

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
