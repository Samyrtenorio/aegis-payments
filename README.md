<div align="center">

# ◆ Aegis — Cross-border Payments com Agente de Compliance por IA

**Pagamentos internacionais (SWIFT · Clearing · Account) analisados por um agente de IA com RAG,
sobre microsserviços .NET orientados a eventos.**

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![Angular 20](https://img.shields.io/badge/Angular-20%20zoneless-DD0031?logo=angular)
![RabbitMQ](https://img.shields.io/badge/RabbitMQ-MassTransit-FF6600?logo=rabbitmq)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-17-4169E1?logo=postgresql)
![Redis](https://img.shields.io/badge/Redis-Vector%20Search-DC382D?logo=redis)
![LLM](https://img.shields.io/badge/LLM-OpenAI%20%7C%20Ollama%20%7C%20Fake-111)

![Aegis UI](docs/images/aegis-1.png)


### 🔴 [Demo ao vivo](https://aegis-payments-lime.vercel.app)

<sub>Frontend em modo demo na Vercel: o agente de compliance roda no navegador; use os cenários "Aprovado", "Sanção" e "Acima do limite". A arquitetura completa (.NET, mensageria, banco vetorial) roda com <code>docker compose up</code>.</sub>

</div>

> 🇺🇸 **TL;DR for recruiters:** An event-driven .NET 10 platform for international payments. Every order is
> persisted with an **atomic Idempotency-Key** and a **Transactional Outbox**, published to **RabbitMQ**, and
> reviewed by an **AI compliance agent** that uses **RAG over Redis vector search** and **LLM tool calling**
> (sanctions screening, channel limits). Deterministic **guardrails override the LLM**, and any failure is
> **fail-safe** (manual review, never auto-approve). An **Angular 20 zoneless/Signals** UI shows the agent's
> reasoning live via **Server-Sent Events**.

---

## Sumário

1. [O problema](#1-o-problema)
2. [Arquitetura](#2-arquitetura)
3. [Como rodar](#3-como-rodar)
4. [O fluxo de uma ordem, passo a passo](#4-o-fluxo-de-uma-ordem-passo-a-passo)
5. [Decisões técnicas (ADRs)](#5-decisões-técnicas-adrs)
6. [Garantias de entrega e consistência](#6-garantias-de-entrega-e-consistência)
7. [O agente de IA por dentro](#7-o-agente-de-ia-por-dentro)
8. [Frontend Angular](#8-frontend-angular)
9. [Estrutura de pastas](#9-estrutura-de-pastas)
10. [API](#10-api)
11. [Testes](#11-testes)
12. [Limitações conhecidas e próximos passos](#12-limitações-conhecidas-e-próximos-passos)
13. [Perguntas de entrevista (com respostas)](#13-perguntas-de-entrevista-com-respostas)
14. [Glossário](#14-glossário)

---

## 1. O problema

Um banco processa ordens de pagamento para o exterior. Antes de liquidar, cada ordem precisa passar por
**compliance**: o beneficiário está em lista de sanções? O país é de alto risco? O valor passa do limite
automático do canal? A finalidade é sensível?

Fazer isso **manualmente** não escala. Fazer **só com regras fixas** fica rígido e não explica bem a decisão.
Fazer **só com LLM** é perigoso: modelos alucinam, e um "aprovado" errado num caso de sanção é um problema
regulatório sério.

O Aegis combina os três mundos:

| Camada | Papel | Por quê |
|---|---|---|
| **Regras determinísticas** (tools) | Sanções, limites | Não podem errar e não podem ser "convencidas" |
| **RAG** (Redis vetorial) | Traz o trecho certo da política | O LLM responde com base no documento, não "de cabeça" |
| **LLM** (agente) | Orquestra, raciocina, explica | Justificativa legível + citação das fontes |
| **Humano** (ManualReview) | Casos duvidosos | O sistema sabe quando não sabe |

E faz isso sobre uma base de engenharia que aguenta produção: **idempotência, outbox, mensageria
at-least-once, consumers idempotentes, concorrência otimista e tempo real**.

---

## 2. Arquitetura

### Visão de componentes

```mermaid
flowchart LR
    subgraph Browser
        UI["Angular 20<br/>Signals · zoneless"]
    end

    subgraph API["Aegis.Api (ASP.NET Core)"]
        EP["POST /api/payments<br/>Idempotency-Key"]
        OB[["OutboxPublisher<br/>BackgroundService"]]
        CC["Consumers<br/>Decision · Step"]
        SSE["SSE /stream<br/>Broadcaster"]
    end

    subgraph Worker["Aegis.Compliance.Worker (x2 réplicas)"]
        AG["ComplianceAgent"]
        T1["tool: sanctions_screening"]
        T2["tool: transaction_limits"]
        RAG["RegulationStore"]
    end

    PG[("PostgreSQL<br/>orders · outbox · idempotency")]
    MQ{{"RabbitMQ"}}
    RD[("Redis 8<br/>HNSW vector index")]
    LLM(["LLM<br/>OpenAI · Ollama · Fake"])

    UI -- HTTP --> EP
    EP -- "1 transação" --> PG
    OB -- "SKIP LOCKED" --> PG
    OB -- PaymentOrderSubmitted --> MQ
    MQ --> AG
    AG --> RAG --> RD
    AG <--> LLM
    AG --> T1 & T2
    AG -- "Step / DecisionMade" --> MQ
    MQ --> CC --> PG
    CC --> SSE -- "text/event-stream" --> UI
```

### Sequência completa de uma ordem

```mermaid
sequenceDiagram
    autonumber
    participant UI as Angular
    participant API as Aegis.Api
    participant DB as PostgreSQL
    participant OB as OutboxPublisher
    participant MQ as RabbitMQ
    participant W as Compliance Worker
    participant R as Redis (vetores)
    participant L as LLM

    UI->>API: POST /api/payments (Idempotency-Key: k1)
    API->>DB: INSERT idempotency(k1) + order + outbox  (UMA transação)
    API-->>UI: 201 Created (PendingCompliance)
    API-->>UI: SSE payment.created
    OB->>DB: SELECT … FOR UPDATE SKIP LOCKED
    OB->>MQ: publish PaymentOrderSubmitted
    OB->>DB: UPDATE outbox SET processed_at
    MQ->>W: PaymentOrderSubmitted
    W->>R: KNN(embedding da ordem) → 4 trechos
    W->>MQ: ComplianceStepCompleted(retrieval)
    W->>L: system + políticas + ordem + tools
    L-->>W: tool_calls: sanctions_screening, transaction_limits
    W->>W: executa tools (código nosso)
    W->>L: resultados das tools
    L-->>W: {"verdict": …, "citations": […]}
    W->>W: guardrails + validação
    W->>MQ: ComplianceDecisionMade
    MQ->>API: consumer aplica decisão (idempotente)
    API->>DB: UPDATE order (concorrência otimista via xmin)
    API-->>UI: SSE payment.updated
```

### Por que dois serviços e não um só?

* **Escala independente.** A análise de IA é lenta (centenas de ms a segundos) e cara. A API precisa responder
  rápido. Separando, a API aceita a ordem em milissegundos e o Worker escala horizontalmente
  (`replicas: 2` no compose) consumindo da mesma fila — o padrão *competing consumers*.
* **Isolamento de falha.** Se o provedor de LLM cair, a API continua aceitando ordens. Elas ficam na fila
  e são analisadas quando o LLM voltar.
* **Backpressure.** O `ConcurrentMessageLimit = 4` protege o rate limit/custo do LLM; o excesso espera na fila.

---

## 3. Como rodar

Pré-requisito: **Docker**. Nada mais.

```bash
git clone https://github.com/Samyrtenorio/aegis-payments.git
cd aegis-payments
docker compose up --build
```

| O quê | Onde |
|---|---|
| UI (Angular) | http://localhost:4200 |
| API + documentação interativa (Scalar) | http://localhost:8080/scalar/v1 |
| RabbitMQ Management | http://localhost:15672 (guest / guest) |

Por padrão roda com o **`FakeLlmClient`**: sem chave de API, sem custo, 100% determinístico.
Use os botões de cenário na UI (**Aprovado**, **Acima do limite**, **Sanção**, **Finalidade sensível**)
para ver cada caminho do agente.

### Usando um LLM de verdade

```bash
cp .env.example .env
# edite .env:
#   LLM__PROVIDER=OpenAI
#   LLM__APIKEY=sk-...
#   LLM__CHATMODEL=gpt-4o-mini
#   LLM__EMBEDDINGMODEL=text-embedding-3-small
docker compose up --build
```

### Usando um LLM local (Ollama)

```bash
docker compose --profile ollama up -d ollama
docker compose exec ollama ollama pull llama3.1
docker compose exec ollama ollama pull nomic-embed-text
# .env: LLM__PROVIDER=OpenAI  LLM__BASEURL=http://ollama:11434/v1  LLM__APIKEY=ollama
#       LLM__CHATMODEL=llama3.1  LLM__EMBEDDINGMODEL=nomic-embed-text  LLM__EMBEDDINGDIMENSIONS=768
docker compose up --build
```

### Rodando fora do Docker (desenvolvimento)

```bash
docker compose up -d postgres rabbitmq redis
dotnet run --project src/Aegis.Api
dotnet run --project src/Aegis.Compliance.Worker
cd web && npm install && npm start     # http://localhost:4200 (proxy /api → :8080)
```

### Provando a idempotência na linha de comando

```bash
KEY=$(uuidgen)
BODY='{"amount":1000,"currency":"USD","channel":"Swift","purpose":"Fornecedor",
       "beneficiary":{"name":"Lisboa Software Lda","country":"PT","accountNumber":"PT50..."}}'

# 1ª chamada → 201 Created
curl -i -X POST localhost:8080/api/payments -H "Idempotency-Key: $KEY" -H "Content-Type: application/json" -d "$BODY"

# 2ª chamada, mesma chave e mesmo body → 201 com o MESMO id e header "Idempotent-Replayed: true"
curl -i -X POST localhost:8080/api/payments -H "Idempotency-Key: $KEY" -H "Content-Type: application/json" -d "$BODY"

# Mesma chave, body diferente → 422 Unprocessable Entity
curl -i -X POST localhost:8080/api/payments -H "Idempotency-Key: $KEY" -H "Content-Type: application/json" \
     -d "${BODY/1000/9999}"
```

---

## 4. O fluxo de uma ordem, passo a passo

1. **A UI gera uma `Idempotency-Key`** (`crypto.randomUUID()`) e envia o `POST`. Se der erro de rede ou 5xx,
   tenta de novo **com a mesma chave**, com backoff exponencial (`payments.store.ts`).
2. **A API valida no domínio.** `PaymentOrder.Submit(...)` aplica as invariantes (valor > 0, moeda ISO, etc.).
   Violação vira `422` com `ProblemDetails`.
3. **Uma única transação** grava: o registro de idempotência, a ordem e a mensagem de outbox
   (`SubmitPayment.cs`). Se qualquer parte falhar, nada é gravado.
4. **A API responde `201`** imediatamente com status `PendingCompliance`, e avisa a UI via SSE.
5. **O `OutboxPublisher`** (background) lê mensagens pendentes com `FOR UPDATE SKIP LOCKED`, publica
   `PaymentOrderSubmitted` no RabbitMQ e marca como processadas.
6. **O Worker consome** e roda o **agente** (seção 7). Cada passo vira um evento `ComplianceStepCompleted`.
7. **A decisão** (`ComplianceDecisionMade`) volta pela fila; o consumer na API aplica com
   `PaymentOrder.ApplyDecision` (idempotente) e salva com concorrência otimista.
8. **A UI atualiza sozinha** via SSE: gauge de risco, justificativa, citações e o trace completo.
9. Se o veredito for **ManualReview**, um analista aprova/rejeita pela UI (`POST /{id}/review`).

---

## 5. Decisões técnicas (ADRs)

> Formato: **Contexto → Decisão → Alternativas → Consequências**. É assim que eu explicaria cada escolha.

### ADR-01 · Mensageria assíncrona com RabbitMQ + MassTransit

* **Contexto:** a análise de compliance é lenta e depende de um serviço externo instável (LLM).
* **Decisão:** a API publica um evento; o Worker consome. Comunicação assíncrona via **RabbitMQ**, usando
  **MassTransit** como abstração.
* **Alternativas:** chamada HTTP síncrona (acopla disponibilidade e latência ao LLM); Kafka (ótimo para
  streaming/log e replay, mas aqui o padrão é *work queue* com roteamento e retries por mensagem — o
  ponto forte do RabbitMQ).
* **Por que MassTransit:** topologia automática (exchange por tipo de mensagem, fila por consumer),
  retry, fila de erro (`*_error`), serialização e *consumer definitions* prontas. Escrevi o Outbox à mão
  (ADR-02) para mostrar o padrão, mas uso o MassTransit para o resto.
* **Consequências:** consistência **eventual** — a ordem fica `PendingCompliance` por alguns instantes.
  A UI deixa isso explícito ("agente analisando…").

### ADR-02 · Transactional Outbox

* **Contexto:** o *dual write problem*. Gravar no banco **e** publicar no broker são duas operações. Se o
  processo cair entre elas, ou a ordem existe sem evento (nunca é analisada), ou o evento existe sem ordem.
* **Decisão:** gravar o evento numa tabela `OutboxMessages` **na mesma transação** da ordem. Um
  `BackgroundService` publica depois.
* **Detalhes que importam:**
  * `FOR UPDATE SKIP LOCKED` permite **várias réplicas** da API publicando em paralelo sem pegar a mesma linha
    e sem lock distribuído.
  * Índice **parcial** `WHERE "ProcessedAt" IS NULL`: o publisher só varre o que falta enviar.
  * `Attempts` + `LastError`: depois de 10 falhas a mensagem para de ser tentada e fica para investigação.
* **Alternativas:** outbox embutido do MassTransit (o que eu usaria em produção para ter menos código
  próprio); CDC com Debezium lendo o WAL do Postgres (sem polling, mas mais infraestrutura).
* **Consequências:** a garantia é **at-least-once**: se o processo cair *depois* de publicar e *antes* do
  commit, o evento sai de novo. Por isso todo consumer é idempotente (ADR-04).

### ADR-03 · Idempotency-Key atômica

* **Contexto:** "a API executou, mas o cliente acha que falhou" (timeout). Sem proteção, o retry duplica a
  transferência.
* **Decisão:** header `Idempotency-Key` obrigatório no `POST`. Tabela `IdempotencyRecords` com **índice
  UNIQUE `(ClientId, Key)`**, hash SHA-256 do payload e a resposta original guardada.
* **As 4 garantias** (todas em `SubmitPayment.cs`):
  1. **Replay:** mesma chave + mesmo payload → devolve a resposta original (`Idempotent-Replayed: true`).
  2. **Integridade:** mesma chave + payload diferente → `422`. A chave não pode ser reaproveitada para outra operação.
  3. **Concorrência:** duas requisições simultâneas → o `UNIQUE` deixa só uma vencer; a perdedora recebe
     `UniqueViolation (23505)`, limpa o contexto e devolve o resultado da vencedora.
  4. **Atomicidade:** chave + ordem + outbox em **um** `SaveChanges`. Não existe estado "chave registrada
     mas ordem não criada".
* **Por que no banco e não no Redis?** Porque a chave precisa ser atômica **com a ordem**. Com Redis seriam
  dois sistemas, de volta ao *dual write*. Redis seria uma boa camada de cache na frente, nunca a fonte da verdade.
* **Comparação de hash em tempo constante** (`CryptographicOperations.FixedTimeEquals`): detalhe de
  segurança para não vazar informação por timing.

### ADR-04 · Consumers idempotentes pela máquina de estados

* **Contexto:** at-least-once significa que a mesma decisão pode chegar duas vezes.
* **Decisão:** `ApplyDecision` só funciona se a ordem estiver em `PendingCompliance`. A segunda entrega
  retorna `false` e é ignorada. **A idempotência sai do modelo de domínio**, sem tabela de inbox.
* **Alternativa:** tabela *inbox* com `MessageId` processados (necessária quando a operação não tem estado
  natural para checar).
* **Bônus:** passos do agente que chegam **depois** da decisão também são ignorados (`RecordComplianceStep`).

### ADR-05 · Concorrência otimista com `xmin`

* **Contexto:** o consumer de passos e o de decisão podem atualizar a mesma ordem ao mesmo tempo.
* **Decisão:** `Version` mapeada para a coluna de sistema `xmin` do PostgreSQL (`IsRowVersion()`). O EF gera
  `UPDATE … WHERE "xmin" = @original`. Se outra transação mudou a linha, lança
  `DbUpdateConcurrencyException`; o **retry do MassTransit** recarrega e tenta de novo.
* **Por que não lock pessimista:** conflitos são raros; travar a linha a cada leitura custaria throughput.

### ADR-06 · RAG com Redis como banco vetorial

* **Contexto:** o LLM precisa decidir com base **na política do banco**, não no conhecimento genérico dele.
* **Decisão:** chunking das políticas (Markdown) por seção, embeddings, índice **HNSW** com distância
  **cosseno** no **Redis 8** (Query Engine). Busca top-4 por similaridade com a descrição da ordem.
* **Chunking:** quebra por `##` (unidade de sentido) e janelas de 700 caracteres com 120 de sobreposição para
  seções longas. Trecho pequeno = contexto preciso e prompt barato.
* **Alternativas:** pgvector (já temos Postgres; usei no projeto [Atlas](https://github.com/Samyrtenorio/atlas-mcp)
  justamente para comparar), Qdrant/Pinecone (serviço dedicado). Escolhi Redis aqui porque é a stack que uso
  no trabalho e tem latência muito baixa.
* **Nome do índice inclui a dimensão** (`idx:regulations:1536`): trocar de modelo de embedding não mistura
  vetores incompatíveis.
* **Citações validadas:** o agente só aceita citações que **estavam no contexto recuperado**. Fonte inventada
  pelo LLM é descartada.

### ADR-07 · Agente com tool calling + "o LLM recomenda, as regras decidem"

* **Contexto:** LLMs são ótimos para raciocinar e explicar, mas não são confiáveis para garantias.
* **Decisão:** o LLM recebe tools via **function calling** e decide quais chamar. Mas:
  * **Tools obrigatórias** rodam mesmo se o LLM não chamar (`Mandatory = true`).
  * **Guardrails:** uma tool pode retornar `ForceVerdict`. Sanção → `Rejected`, sempre. Limite → no mínimo `ManualReview`.
  * **Loop limitado** a 4 rodadas (evita loop infinito e custo infinito).
  * **Fail-safe:** erro, timeout, JSON inválido ou veredito desconhecido → `ManualReview`. **Nunca aprova por falha.**
* **Consequência:** dá para trocar o modelo (GPT → Llama) sem risco de compliance, porque o piso de segurança
  é código.

### ADR-08 · Abstração própria de LLM (OpenAI-compatible + Fake)

* **Decisão:** interface `ILlmClient` com dois adaptadores: `OpenAiCompatibleClient` (HttpClient puro,
  funciona com OpenAI, Azure, Ollama, LM Studio) e `FakeLlmClient` (determinístico).
* **Por quê:** o projeto roda **sem chave** (demo, CI, entrevista ao vivo); o agente é testável; trocar de
  provedor é configuração. Escrever o cliente HTTP à mão mostra o formato real do *function calling* no fio.
* **Alternativa:** `Microsoft.Extensions.AI` (`IChatClient`). Em produção eu migraria para ela — o desenho já
  é o mesmo (porta e adaptador).

### ADR-09 · Server-Sent Events para tempo real

* **Decisão:** `GET /api/payments/stream` com `text/event-stream`; no Angular, `EventSource`.
* **Por que SSE e não WebSocket/SignalR:** o fluxo é **só servidor → cliente**; SSE é HTTP puro, passa por
  proxies, tem **reconexão automática** no navegador e zero dependência.
* **Detalhes:** `Channel` *bounded* com `DropOldest` por cliente (cliente lento não estoura memória);
  `X-Accel-Buffering: no` e `proxy_buffering off` no nginx (senão os eventos ficam presos no buffer).
* **Limitação:** o broadcaster é em memória — ver seção 12.

### ADR-10 · Vertical Slices + domínio rico

* **Decisão:** a API é organizada por **feature** (`Features/Payments`, `Features/Compliance`), não por camada
  técnica. O domínio fica num projeto separado **sem nenhuma dependência**.
* **Por quê:** para entender "criar pagamento" você lê um arquivo. O domínio (máquina de estados) é testado
  sem banco, sem HTTP, sem mocks.
* **Setters privados:** ninguém faz `order.Status = X`. Toda transição passa por um método com regra.

### ADR-11 · Angular zoneless + Signals

Ver [seção 8](#8-frontend-angular).

### ADR-12 · `EnsureCreated` em vez de migrations

* **Decisão consciente para demo:** o schema é criado na subida para que `docker compose up` funcione de primeira.
* **Em produção:** migrations versionadas (`dotnet ef migrations add`), aplicadas no pipeline de deploy, nunca
  pela aplicação em runtime.

---

## 6. Garantias de entrega e consistência

| Cenário de falha | O que acontece | Onde está tratado |
|---|---|---|
| Cliente não recebe a resposta e reenvia | Recebe a resposta original; nada duplica | `SubmitPayment` + índice UNIQUE |
| Dois cliques simultâneos no "Enviar" | Um vence, o outro recebe replay | `UniqueViolation` → replay |
| API cai depois do commit, antes de publicar | Outbox publica quando ela voltar | `OutboxPublisher` |
| API cai depois de publicar, antes de marcar | Evento sai 2x; worker analisa 2x; API ignora a 2ª decisão | `ApplyDecision` idempotente |
| RabbitMQ fora do ar | Ordens continuam sendo aceitas; outbox acumula | Outbox + retry |
| Worker cai no meio da análise | Sem ack → RabbitMQ reentrega para outra réplica | Semântica do broker |
| LLM fora do ar / timeout | `ManualReview`, nunca aprovação | Fail-safe do agente |
| LLM responde lixo | `ManualReview` | Validação do JSON |
| LLM ignora uma sanção | Regra força `Rejected` | Guardrail |
| Dois consumers atualizam a mesma ordem | Um falha na concorrência otimista e é reprocessado | `xmin` + retry |
| Mensagem envenenada (sempre falha) | Após os retries vai para `*_error` | MassTransit |

---

## 7. O agente de IA por dentro

Arquivo principal: `src/Aegis.Compliance.Worker/Agent/ComplianceAgent.cs`

```
RETRIEVE ─► REASON ─► ACT (loop ≤ 4) ─► ENFORCE ─► VALIDATE ─► GUARDRAIL ─► decisão
   │           │          │                 │           │            │
 Redis KNN   LLM +     executa tools    roda tools   JSON e      regras duras
 top-4      tools      pedidas         obrigatórias  citações    vencem o LLM
```

**O prompt de sistema** define o papel, proíbe aprovar com sanção, manda usar `ManualReview` em dúvida, exige
citar as fontes `[fonte: …]` e responder **somente JSON** com um schema fixo. `temperature = 0` para respostas
o mais determinísticas possível.

**Function calling na prática** (o que vai no fio — ver `OpenAiCompatibleClient.cs`):

```json
// 1) Nós enviamos as tools disponíveis
{"tools":[{"type":"function","function":{"name":"sanctions_screening","parameters":{...}}}]}

// 2) O LLM NÃO executa nada. Ele responde pedindo:
{"tool_calls":[{"id":"call_1","function":{"name":"sanctions_screening","arguments":"{\"name\":\"ACME...\"}"}}]}

// 3) Nosso código executa e devolve com role=tool
{"role":"tool","tool_call_id":"call_1","content":"{\"match\":true,\"similarity\":0.895}"}

// 4) O LLM produz a resposta final
{"verdict":"Rejected","riskScore":97,"rationale":"…","citations":["politica-pld-ft#triagem-de-sancoes-obrigatoria"]}
```

**Triagem de sanções com match aproximado:** similaridade de **Levenshtein normalizada**, limiar 85%, depois de
remover acentos e pontuação. `"ACME Shel Holding"` × `"ACME Shell Holdings"` = 89,5% → **match**.
(A lista é fictícia; em produção viria de OFAC/ONU/UE/COAF.)

**Base de conhecimento** (`corpus/`): políticas **fictícias e didáticas** de PLD/FT, limites por canal,
jurisdições e finalidades. Indexadas na subida do Worker, de forma idempotente (chave determinística).

**O `FakeLlmClient`** implementa o mesmo protocolo: na 1ª rodada pede as duas tools; na 2ª decide com base nos
resultados e cita as fontes do contexto. Os embeddings usam *feature hashing* (bag of words → 384 dimensões,
normalizado) — não entende sinônimos, mas aproxima textos com palavras em comum.

---

## 8. Frontend Angular

![Aegis — ordem aprovada](docs/images/aegis-2.png)

* **Angular 20, Standalone Components** — sem `NgModule`.
* **Zoneless** (`provideZonelessChangeDetection`) — sem `zone.js`. A detecção de mudanças é guiada por
  **Signals**: só re-renderiza o que depende do signal que mudou.
* **`ChangeDetectionStrategy.OnPush`** em todos os componentes.
* **Novo control flow** (`@if`, `@for` com `track`, `@empty`).
* **`PaymentsStore`** (`core/payments.store.ts`): estado com `signal`, derivados com `computed`
  (`selected`, `stats`), atualizações **imutáveis**. Para este tamanho, substitui NgRx com uma fração do código.
* **Retry com a mesma Idempotency-Key** e backoff exponencial — a outra metade da idempotência fica no cliente.
* **SSE com `EventSource`**: reconexão automática; o indicador "stream conectado" reflete `onopen`/`onerror`.
* **Reactive Forms tipados** (`NonNullableFormBuilder`) + cenários prontos para demonstração.
* **nginx** serve o build e faz proxy de `/api` (com buffering desligado para o SSE).

> As imagens deste README foram geradas a partir dos templates e do `styles.css` do projeto com dados de
> demonstração. Rodando `docker compose up` você vê exatamente esta tela com dados reais.

---

## 9. Estrutura de pastas

```
aegis-payments/
├── src/
│   ├── Aegis.Domain/                 # Regras de negócio puras (zero dependências)
│   │   └── PaymentOrder.cs           # Aggregate + máquina de estados + value objects
│   ├── Aegis.Contracts/              # Mensagens trocadas pelo RabbitMQ (records)
│   ├── Aegis.Api/
│   │   ├── Features/
│   │   │   ├── Payments/             # Vertical slice: endpoints, DTOs, SubmitPayment (idempotência)
│   │   │   └── Compliance/           # Consumers das decisões e passos do agente
│   │   ├── Infrastructure/
│   │   │   ├── Persistence/          # DbContext (EF Core + Npgsql), IdempotencyRecord
│   │   │   ├── Outbox/               # OutboxMessage + OutboxPublisher (SKIP LOCKED)
│   │   │   └── Realtime/             # Broadcaster para SSE
│   │   └── Program.cs                # Composição: DI, MassTransit, OpenAPI, CORS
│   └── Aegis.Compliance.Worker/
│       ├── Agent/                    # ComplianceAgent + Tools (sanções, limites)
│       ├── Rag/                      # RegulationStore (Redis vetorial) + CorpusIngestor (chunking)
│       ├── Llm/                      # ILlmClient, OpenAiCompatibleClient, FakeLlmClient
│       ├── corpus/                   # Políticas em Markdown (base do RAG)
│       └── PaymentSubmittedConsumer.cs
├── tests/Aegis.Domain.Tests/         # xUnit: máquina de estados e idempotência do domínio
├── web/                              # Angular 20 (zoneless, Signals) + nginx
├── docker-compose.yml                # Postgres, RabbitMQ, Redis, API, Worker x2, Web, Ollama (opcional)
└── .github/workflows/ci.yml          # Build + testes .NET e build Angular
```

---

## 10. API

| Método | Rota | Descrição |
|---|---|---|
| `POST` | `/api/payments` | Cria ordem. **Header `Idempotency-Key` obrigatório.** `X-Client-Id` opcional. |
| `GET` | `/api/payments` | 50 ordens mais recentes |
| `GET` | `/api/payments/{id}` | Detalhe com decisão e timeline |
| `POST` | `/api/payments/{id}/review` | Analista resolve uma ordem em `ManualReview` |
| `GET` | `/api/payments/stream` | Server-Sent Events: `payment.created`, `payment.step`, `payment.updated` |
| `GET` | `/health` | Health check |
| `GET` | `/scalar/v1` | Documentação interativa (OpenAPI) |

Respostas de erro seguem **RFC 9457 (ProblemDetails)**.

| Status | Quando |
|---|---|
| `201` | Criada (ou replay — veja o header `Idempotent-Replayed`) |
| `400` | Sem `Idempotency-Key` |
| `409` | Conflito de estado ou concorrência |
| `422` | Regra de domínio violada, ou chave reaproveitada com outro payload |

---

## 11. Testes

```bash
dotnet test
```

`tests/Aegis.Domain.Tests` cobre as regras que mais importam:

* criação normaliza a moeda e começa em `PendingCompliance`;
* valores não positivos são rejeitados;
* **`ApplyDecision` é idempotente** (a segunda entrega é ignorada, a timeline não duplica);
* passos atrasados depois da decisão são ignorados;
* revisão manual só a partir de `ManualReview`.

O CI (GitHub Actions) compila a solução, roda os testes e faz o build de produção do Angular a cada push.

---

## 12. Limitações conhecidas e próximos passos

Saber o que **não** está pronto é parte de uma boa arquitetura:

- [ ] **SSE com várias réplicas da API:** o broadcaster é em memória. Próximo passo: Redis Pub/Sub ou backplane
      do SignalR entre réplicas.
- [ ] **Autenticação/autorização:** `X-Client-Id` é um header de demonstração. Em produção: OAuth2/OIDC (JWT) e
      o `ClientId` vem do token.
- [ ] **Migrations** versionadas no lugar de `EnsureCreated`.
- [ ] **Observabilidade:** OpenTelemetry (traces do HTTP → outbox → RabbitMQ → agente → LLM), métricas de
      latência/custo por chamada ao LLM.
- [ ] **Testes de integração** com Testcontainers (Postgres, RabbitMQ, Redis reais) e `WebApplicationFactory`.
- [ ] **Avaliação do agente (evals):** conjunto de casos rotulados para medir acurácia a cada troca de modelo ou prompt.
- [ ] **Expiração das chaves de idempotência** (ex.: job que apaga registros com mais de 24h).
- [ ] **Detecção de fracionamento** (várias ordens perto do limite) — a política já descreve, falta a tool.
- [ ] Cotações de câmbio reais via serviço externo, com cache.

---

## 13. Perguntas de entrevista (com respostas)

<details>
<summary><b>Por que não publicar direto no RabbitMQ depois do SaveChanges?</b></summary>

Porque são duas operações em dois sistemas sem transação distribuída. Se o processo cair entre elas, a ordem
existe sem evento e nunca é analisada. Com o outbox, o evento é gravado **na mesma transação** e publicado
depois por um processo que tenta até conseguir.
</details>

<details>
<summary><b>Outbox garante exactly-once?</b></summary>

Não. Garante **at-least-once**. Exactly-once de ponta a ponta não existe na prática em sistemas distribuídos; o
que se faz é **at-least-once + consumers idempotentes**, que tem o mesmo efeito de negócio. Aqui a idempotência
do consumer vem da máquina de estados da ordem.
</details>

<details>
<summary><b>O que acontece se duas requisições com a mesma Idempotency-Key chegarem no mesmo milissegundo?</b></summary>

As duas passam pela checagem inicial (nenhuma encontra o registro), as duas tentam inserir. O índice UNIQUE
`(ClientId, Key)` faz o banco aceitar só uma; a outra recebe erro `23505`. Como chave, ordem e outbox estão na
mesma transação, a perdedora não deixou **nada** gravado. Ela relê o registro da vencedora e devolve a mesma resposta.
</details>

<details>
<summary><b>Por que guardar o hash do payload?</b></summary>

Para impedir que a mesma chave seja usada para uma operação diferente (bug de cliente ou abuso). Mesma chave +
payload diferente = `422`. Sem isso, um cliente poderia receber a resposta de uma transferência de R$ 500 ao
pedir uma de R$ 50.000.
</details>

<details>
<summary><b>Como você evita que o LLM aprove algo que não deveria?</b></summary>

Quatro camadas: (1) tools obrigatórias rodam mesmo que o LLM não chame; (2) guardrails — o resultado de uma
tool pode forçar o veredito, e o LLM não consegue contrariar; (3) validação estrita do JSON e do veredito;
(4) fail-safe — qualquer erro vira `ManualReview`. O LLM recomenda e explica; as regras decidem.
</details>

<details>
<summary><b>O que é RAG e por que usar aqui?</b></summary>

Retrieval-Augmented Generation: antes de chamar o LLM, buscamos os trechos de documento mais relevantes (por
similaridade de embeddings) e colocamos no prompt. O modelo responde com base **na política do banco**, cita a
fonte e não depende do que "lembra" do treinamento. Atualizar a política é reindexar documentos, não
re-treinar modelo.
</details>

<details>
<summary><b>Por que HNSW e distância cosseno?</b></summary>

HNSW é um índice de vizinhos aproximados em grafo: busca em tempo sub-linear com recall alto, o padrão da
indústria para vetores. Cosseno mede o ângulo entre vetores (direção do significado), ignorando a magnitude, e
é a métrica recomendada para os modelos de embedding mais comuns.
</details>

<details>
<summary><b>Como você escalaria isso?</b></summary>

Worker: mais réplicas (competing consumers) limitadas pelo rate limit do LLM. API: stateless, várias réplicas
atrás de um load balancer; o outbox já suporta isso (SKIP LOCKED); o SSE precisaria de Redis Pub/Sub. Banco:
réplicas de leitura para as consultas; particionamento por data se o volume crescer muito.
</details>

<details>
<summary><b>Por que SSE e não SignalR?</b></summary>

O fluxo é unidirecional (servidor → navegador). SSE é HTTP simples, reconecta sozinho e não exige biblioteca no
cliente. SignalR faria sentido se o cliente também enviasse mensagens em tempo real ou se eu precisasse de
fallbacks e grupos prontos.
</details>

<details>
<summary><b>Por que Angular zoneless?</b></summary>

Sem zone.js, o Angular não verifica a árvore inteira a cada evento assíncrono; ele re-renderiza quando um signal
lido no template muda. Menos trabalho por evento (importante com SSE chegando o tempo todo), bundle menor e um
fluxo de dados explícito.
</details>

---

## 14. Glossário

| Termo | Significado |
|---|---|
| **At-least-once** | A mensagem é entregue uma ou mais vezes; nunca zero. |
| **Competing consumers** | Várias instâncias consumindo a mesma fila; cada mensagem vai para uma só. |
| **DLQ / `_error`** | Fila para onde vão mensagens que falharam após todos os retries. |
| **Dual write** | Gravar em dois sistemas sem transação comum; fonte clássica de inconsistência. |
| **EDD** | *Enhanced Due Diligence*: diligência reforçada para clientes/operações de alto risco. |
| **Embedding** | Vetor numérico que representa o significado de um texto. |
| **Function/tool calling** | O LLM devolve um pedido estruturado para chamar uma função; o código executa. |
| **Guardrail** | Regra que limita ou corrige a saída de um modelo. |
| **HNSW** | *Hierarchical Navigable Small World*: índice em grafo para busca vetorial aproximada. |
| **Idempotência** | Repetir a operação produz o mesmo efeito de executá-la uma vez. |
| **PLD/FT** | Prevenção à Lavagem de Dinheiro e ao Financiamento do Terrorismo. |
| **RAG** | Recuperar contexto relevante e injetar no prompt antes de gerar a resposta. |
| **SKIP LOCKED** | Cláusula do Postgres que pula linhas travadas por outra transação. |
| **SSE** | *Server-Sent Events*: stream HTTP unidirecional do servidor para o navegador. |
| **xmin** | Coluna de sistema do Postgres com o id da transação que gravou a versão da linha. |

---

<div align="center">

Feito por **Samyr Akin Cavalcanti** ·
[LinkedIn](https://www.linkedin.com/in/samyrakin-dotnet/) ·
[GitHub](https://github.com/Samyrtenorio) ·
[Portfólio](https://samyr-portfolio.vercel.app)

</div>
