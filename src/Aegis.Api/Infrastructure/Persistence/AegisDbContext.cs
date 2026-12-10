using Aegis.Api.Infrastructure.Outbox;
using Aegis.Domain;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Api.Infrastructure.Persistence;

public sealed class AegisDbContext(DbContextOptions<AegisDbContext> options) : DbContext(options)
{
    public DbSet<PaymentOrder> PaymentOrders => Set<PaymentOrder>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<PaymentOrder>(e =>
        {
            e.HasKey(p => p.Id);
            e.Property(p => p.Amount).HasPrecision(18, 2);
            e.Property(p => p.Currency).HasMaxLength(3);
            e.Property(p => p.ClientId).HasMaxLength(64);
            e.Property(p => p.Channel).HasConversion<string>().HasMaxLength(16);
            e.Property(p => p.Status).HasConversion<string>().HasMaxLength(24);
            e.Property(p => p.Version).IsRowVersion(); // xmin
            e.HasIndex(p => new { p.ClientId, p.CreatedAt });

            // Value object em colunas da própria tabela.
            e.OwnsOne(p => p.Beneficiary);

            // Decisão e timeline como JSONB: são lidos sempre junto com a ordem
            // e nunca filtrados isoladamente, então não precisam de tabela própria.
            e.OwnsOne(p => p.Decision, d =>
            {
                d.ToJson();
                d.Property(x => x.Verdict).HasConversion<string>();
            });
            e.OwnsMany(p => p.Timeline, t => t.ToJson());
            e.Navigation(p => p.Timeline).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        b.Entity<OutboxMessage>(e =>
        {
            e.HasKey(o => o.Id);
            e.Property(o => o.Type).HasMaxLength(256);
            e.Property(o => o.Payload).HasColumnType("jsonb");
            // Índice parcial: o publisher só procura mensagens ainda não enviadas.
            e.HasIndex(o => o.OccurredAt).HasFilter("\"ProcessedAt\" IS NULL");
        });

        b.Entity<IdempotencyRecord>(e =>
        {
            e.HasKey(r => r.Id);
            e.Property(r => r.Key).HasMaxLength(128);
            e.Property(r => r.ClientId).HasMaxLength(64);
            e.Property(r => r.RequestHash).HasMaxLength(64);
            e.Property(r => r.ResponseBody).HasColumnType("jsonb");
            // O coração da idempotência: o banco garante que a mesma chave,
            // para o mesmo cliente, só existe uma vez, mesmo com requisições simultâneas.
            e.HasIndex(r => new { r.ClientId, r.Key }).IsUnique();
        });
    }
}

/// <summary>Resultado guardado de uma operação, para ser devolvido em retries.</summary>
public sealed class IdempotencyRecord
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string ClientId { get; init; }
    public required string Key { get; init; }
    public required string RequestHash { get; init; }
    public int StatusCode { get; set; }
    public string ResponseBody { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}
