using System.Text.Json.Serialization;
using Aegis.Api.Features.Compliance;
using Aegis.Api.Features.Payments;
using Aegis.Api.Infrastructure.Outbox;
using Aegis.Api.Infrastructure.Persistence;
using Aegis.Api.Infrastructure.Realtime;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// ---------- Infraestrutura ----------
builder.Services.AddDbContext<AegisDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")));

builder.Services.AddSingleton(TimeProvider.System); // relógio injetável = testes determinísticos
builder.Services.AddSingleton<PaymentEventsBroadcaster>();
builder.Services.AddHostedService<OutboxPublisher>();

builder.Services.AddMassTransit(x =>
{
    x.SetKebabCaseEndpointNameFormatter(); // filas: compliance-decision-consumer, ...
    x.AddConsumer<ComplianceDecisionConsumer>();
    x.AddConsumer<ComplianceStepConsumer>();

    x.UsingRabbitMq((ctx, cfg) =>
    {
        var rabbit = builder.Configuration.GetSection("RabbitMq");
        cfg.Host(rabbit["Host"] ?? "localhost", "/", h =>
        {
            h.Username(rabbit["Username"] ?? "guest");
            h.Password(rabbit["Password"] ?? "guest");
        });

        // Retry com backoff exponencial. Esgotadas as tentativas, o MassTransit
        // move a mensagem para a fila <nome>_error (dead-letter) para análise.
        cfg.UseMessageRetry(r => r.Exponential(5, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500)));
        cfg.ConfigureEndpoints(ctx);
    });
});

// ---------- HTTP ----------
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter())); // "Swift" em vez de 0
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:4200"])
    .AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddHealthChecks();

var app = builder.Build();

// Para o projeto subir com um único "docker compose up".
// Em produção: migrations versionadas (dotnet ef migrations) aplicadas no pipeline de deploy.
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AegisDbContext>();
    for (var attempt = 1; ; attempt++)
    {
        try { await db.Database.EnsureCreatedAsync(); break; }
        catch (Exception) when (attempt < 10) { await Task.Delay(TimeSpan.FromSeconds(2)); } // espera o Postgres subir
    }
}

app.UseExceptionHandler();
app.UseCors();
app.MapOpenApi();
app.MapScalarApiReference(); // UI da API em /scalar/v1
app.MapHealthChecks("/health");
app.MapPayments();

app.Run();

public partial class Program; // permite WebApplicationFactory em testes de integração
