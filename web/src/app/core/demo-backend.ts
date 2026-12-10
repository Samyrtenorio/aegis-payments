import { Injectable } from '@angular/core';
import { Payment, PaymentEvent, SubmitPaymentRequest, TimelineEntry } from './payments.models';

/**
 * Backend simulado no navegador (modo demo, usado no deploy da Vercel).
 *
 * Reproduz o MESMO fluxo do Compliance Worker com as mesmas regras do FakeLlmClient
 * e das tools (sanções com Levenshtein, limites por canal, jurisdição, finalidade),
 * emitindo os mesmos eventos que o SSE real. O PaymentsStore não sabe a diferença.
 * Para a arquitetura real (.NET, RabbitMQ, Outbox, Redis): docker compose up.
 */
@Injectable({ providedIn: 'root' })
export class DemoBackend {
  private payments: Payment[] = [];
  private readonly listeners = new Set<(e: PaymentEvent) => void>();
  private readonly idempotency = new Map<string, Payment>();

  private static readonly SANCTIONED = ['ACME Shell Holdings', 'Northwind Black Trading', 'Golden Lotus Exchange'];
  private static readonly HIGH_RISK = new Set(['KP', 'IR', 'MM']);
  private static readonly USD: Record<string, number> = { USD: 1, EUR: 1.08, GBP: 1.27, BRL: 0.18, JPY: 0.0067, CHF: 1.12 };
  private static readonly LIMIT: Record<string, number> = { Swift: 250_000, Clearing: 50_000, Account: 10_000 };

  constructor() {
    const seeds: SubmitPaymentRequest[] = [
      { amount: 18500, currency: 'USD', channel: 'Swift', purpose: 'Pagamento de licenças de software', beneficiary: { name: 'Lisboa Software Lda', country: 'PT', accountNumber: 'PT50000201231234567890154' } },
      { amount: 82000, currency: 'EUR', channel: 'Clearing', purpose: 'Importação de equipamentos', beneficiary: { name: 'Hamburg Logistics GmbH', country: 'DE', accountNumber: 'DE89370400440532013000' } },
      { amount: 9000, currency: 'USD', channel: 'Account', purpose: 'Consultoria', beneficiary: { name: 'ACME Shel Holding', country: 'AE', accountNumber: 'AE070331234567890123456' } },
    ];
    let t = Date.now() - 180_000;
    for (const s of seeds) {
      const p = this.create(s, new Date((t += 40_000)));
      this.runAgent(p, false);
    }
  }

  list(): Payment[] {
    return [...this.payments].sort((a, b) => b.createdAt.localeCompare(a.createdAt));
  }

  subscribe(fn: (e: PaymentEvent) => void): () => void {
    this.listeners.add(fn);
    return () => this.listeners.delete(fn);
  }

  /** Mesma semântica da API: mesma chave → mesma resposta, sem novo pagamento. */
  submit(req: SubmitPaymentRequest, idempotencyKey: string): Payment {
    const existing = this.idempotency.get(idempotencyKey);
    if (existing) return existing;
    if (req.amount <= 0) throw new Error('O valor precisa ser maior que zero.');

    const p = this.create(req, new Date());
    this.idempotency.set(idempotencyKey, p);
    this.emit({ type: 'payment.created', paymentId: p.id, data: p });
    this.runAgent(p, true);
    return p;
  }

  review(id: string, approve: boolean): Payment {
    const p = this.payments.find(x => x.id === id)!;
    p.status = approve ? 'Approved' : 'Rejected';
    p.timeline = [...p.timeline, this.entry('manual_review', `analista.demo: ${approve ? 'aprovou' : 'rejeitou'}.`)];
    return { ...p };
  }

  private create(req: SubmitPaymentRequest, at: Date): Payment {
    const iso = at.toISOString();
    const p: Payment = {
      id: crypto.randomUUID(), clientId: 'demo-client', amount: req.amount, currency: req.currency.toUpperCase(),
      channel: req.channel, beneficiary: { ...req.beneficiary, country: req.beneficiary.country.toUpperCase() },
      purpose: req.purpose, status: 'PendingCompliance', decision: null,
      timeline: [{ step: 'submitted', detail: 'Ordem recebida e enviada para análise de compliance.', at: iso }],
      createdAt: iso, updatedAt: iso,
    };
    this.payments.push(p);
    return p;
  }

  /** O "agente": retrieval → LLM → tools → LLM → decisão, com atrasos realistas quando animado. */
  private runAgent(p: Payment, animate: boolean): void {
    const usd = Math.round(p.amount * (DemoBackend.USD[p.currency] ?? 1));
    const limit = DemoBackend.LIMIT[p.channel];
    const best = DemoBackend.SANCTIONED
      .map(e => ({ e, s: similarity(norm(p.beneficiary.name), norm(e)) }))
      .sort((a, b) => b.s - a.s)[0];
    const hit = best.s >= 0.85;
    const highRisk = DemoBackend.HIGH_RISK.has(p.beneficiary.country);
    const over = usd > limit;
    const sensitive = /cripto|crypto|bitcoin|aposta|jogo|casino/i.test(p.purpose);

    const sources = [
      hit || highRisk ? 'politica-pld-ft#triagem-de-sancoes-obrigatoria' : `limites-por-canal#canal-${p.channel.toLowerCase()}`,
      sensitive ? 'finalidades-de-pagamento#finalidades-sensiveis' : 'finalidades-de-pagamento#finalidades-comuns',
      highRisk ? 'jurisdicoes-de-risco#jurisdicoes-de-alto-risco' : 'jurisdicoes-de-risco#jurisdicoes-regulares',
    ];

    const [verdict, risk, why] =
      hit ? ['Rejected', 97, 'Beneficiário com correspondência na lista de sanções. A política proíbe o processamento.'] as const
      : highRisk ? ['ManualReview', 82, 'Jurisdição classificada como alto risco: exige diligência reforçada (EDD) por um analista.'] as const
      : over ? ['ManualReview', 68, 'Valor acima do limite automático do canal: exige aprovação humana.'] as const
      : sensitive ? ['ManualReview', 55, 'Finalidade sensível (ex.: cripto, jogos) exige documentação adicional.'] as const
      : ['Approved', 12, 'Sem correspondência em sanções, jurisdição regular, valor dentro do limite e finalidade comum.'] as const;

    const fmt = (n: number) => n.toLocaleString('en-US');
    const steps: [string, string, number][] = [
      ['retrieval', `RAG: 4 trechos de política recuperados (${sources.join(', ')})`, 450],
      ['llm', 'Consultando o modelo fake-deterministic (rodada 1)', 350],
      ['tool:sanctions_screening', hit ? `⚠ Correspondência com lista de sanções: "${best.e}" (${Math.round(best.s * 100)}%)`
        : highRisk ? `Jurisdição de alto risco: ${p.beneficiary.country}` : `Sem correspondência em sanções (maior similaridade ${Math.round(best.s * 100)}%)`, 500],
      ['tool:transaction_limits', over ? `US$ ${fmt(usd)} acima do limite automático do canal ${p.channel} (US$ ${fmt(limit)})`
        : `US$ ${fmt(usd)} dentro do limite do canal ${p.channel} (US$ ${fmt(limit)})`, 300],
      ['llm', 'Consultando o modelo fake-deterministic (rodada 2)', 600],
    ];

    const base = new Date(p.createdAt).getTime();
    let elapsed = 0;
    const finish = () => {
      p.status = verdict;
      p.decision = { verdict, riskScore: risk, rationale: why, citations: sources, decidedBy: 'agent:fake-deterministic' };
      p.timeline = [...p.timeline, this.entry('decision', `Decisão: ${verdict} (risco ${risk}/100).`, animate ? undefined : base + elapsed + 80)];
      p.updatedAt = new Date().toISOString();
      this.emit({ type: 'payment.updated', paymentId: p.id, data: { ...p } });
    };

    if (!animate) {
      for (const [step, detail, ms] of steps) {
        elapsed += Math.round(ms / 10);
        p.timeline.push(this.entry(step, detail, base + elapsed));
      }
      finish();
      return;
    }

    steps.reduce((delay, [step, detail, ms]) => {
      setTimeout(() => {
        const e = this.entry(step, detail);
        p.timeline = [...p.timeline, e];
        this.emit({ type: 'payment.step', paymentId: p.id, data: e });
      }, delay + ms);
      return delay + ms;
    }, 0);
    setTimeout(finish, steps.reduce((s, x) => s + x[2], 0) + 400);
  }

  private entry(step: string, detail: string, at?: number): TimelineEntry {
    return { step, detail, at: new Date(at ?? Date.now()).toISOString() };
  }

  private emit(e: PaymentEvent): void {
    this.listeners.forEach(l => l(e));
  }
}

function norm(s: string): string {
  return s.normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/[^\w ]/g, '').toLowerCase().trim();
}

/** Similaridade de Levenshtein normalizada (mesma regra da SanctionsScreeningTool). */
function similarity(a: string, b: string): number {
  const d = Array.from({ length: a.length + 1 }, (_, i) => [i, ...Array(b.length).fill(0)]);
  for (let j = 1; j <= b.length; j++) d[0][j] = j;
  for (let i = 1; i <= a.length; i++)
    for (let j = 1; j <= b.length; j++)
      d[i][j] = Math.min(d[i - 1][j] + 1, d[i][j - 1] + 1, d[i - 1][j - 1] + (a[i - 1] === b[j - 1] ? 0 : 1));
  return 1 - d[a.length][b.length] / Math.max(a.length, b.length, 1);
}
