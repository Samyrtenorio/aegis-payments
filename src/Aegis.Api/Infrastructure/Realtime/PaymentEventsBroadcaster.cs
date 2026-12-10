using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Aegis.Api.Infrastructure.Realtime;

/// <summary>Evento enviado ao navegador via Server-Sent Events.</summary>
public sealed record PaymentEvent(string Type, Guid PaymentId, object Data);

/// <summary>
/// Fan-out em memória: cada conexão SSE ganha um Channel próprio.
///
/// Limitação consciente: funciona para UMA instância da API. Com várias réplicas,
/// o evento consumido na réplica A não chega aos clientes conectados na réplica B.
/// Solução em produção: Redis Pub/Sub (ou backplane do SignalR) entre as réplicas.
/// Está documentado no README como próximo passo.
/// </summary>
public sealed class PaymentEventsBroadcaster
{
    private readonly ConcurrentDictionary<Guid, Channel<PaymentEvent>> _subscribers = new();

    public void Publish(PaymentEvent evt)
    {
        foreach (var channel in _subscribers.Values)
            channel.Writer.TryWrite(evt); // nunca bloqueia quem publica
    }

    public async IAsyncEnumerable<PaymentEvent> Subscribe(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        // Bounded + DropOldest: um cliente lento não consome memória infinita.
        var channel = Channel.CreateBounded<PaymentEvent>(new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        var id = Guid.NewGuid();
        _subscribers[id] = channel;
        try
        {
            await foreach (var evt in channel.Reader.ReadAllAsync(ct))
                yield return evt;
        }
        finally
        {
            _subscribers.TryRemove(id, out _);
        }
    }
}
