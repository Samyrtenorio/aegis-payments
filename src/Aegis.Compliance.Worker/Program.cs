using Aegis.Compliance.Worker;
using Aegis.Compliance.Worker.Agent;
using Aegis.Compliance.Worker.Agent.Tools;
using Aegis.Compliance.Worker.Llm;
using Aegis.Compliance.Worker.Rag;
using MassTransit;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);

// ---------- LLM: troca de provedor é configuração ----------
builder.Services.Configure<LlmOptions>(builder.Configuration.GetSection("Llm"));
var provider = builder.Configuration["Llm:Provider"] ?? "Fake";
if (provider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHttpClient<ILlmClient, OpenAiCompatibleClient>();
else
    builder.Services.AddSingleton<ILlmClient, FakeLlmClient>();

// ---------- RAG ----------
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379,abortConnect=false"));
builder.Services.AddSingleton<RegulationStore>();
builder.Services.AddHostedService<CorpusIngestor>();

// ---------- Agente ----------
builder.Services.AddSingleton<IComplianceTool, SanctionsScreeningTool>();
builder.Services.AddSingleton<IComplianceTool, TransactionLimitTool>();
builder.Services.AddScoped<ComplianceAgent>();

// ---------- Mensageria ----------
builder.Services.AddMassTransit(x =>
{
    x.SetKebabCaseEndpointNameFormatter();
    x.AddConsumer<PaymentSubmittedConsumer, PaymentSubmittedConsumerDefinition>();
    x.UsingRabbitMq((ctx, cfg) =>
    {
        var rabbit = builder.Configuration.GetSection("RabbitMq");
        cfg.Host(rabbit["Host"] ?? "localhost", "/", h =>
        {
            h.Username(rabbit["Username"] ?? "guest");
            h.Password(rabbit["Password"] ?? "guest");
        });
        cfg.UseMessageRetry(r => r.Exponential(3, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(2)));
        cfg.ConfigureEndpoints(ctx);
    });
});

builder.Build().Run();
