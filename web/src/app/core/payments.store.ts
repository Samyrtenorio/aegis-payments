import { HttpClient, HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { DestroyRef, Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Payment, PaymentEvent, SubmitPaymentRequest, TimelineEntry } from './payments.models';
import { DemoBackend } from './demo-backend';
import { environment } from '../../environments/environment';

/**
 * Store de pagamentos baseado em Signals (sem NgRx).
 *
 * - Estado privado e gravável (`_payments`), exposto como somente leitura.
 * - `computed` deriva valores (selecionado, métricas) e só recalcula quando a origem muda.
 * - Tempo real via EventSource (SSE): o servidor empurra as mudanças, a UI só aplica.
 *
 * Para este tamanho de app, Signals + um service resolvem o que antes pedia NgRx,
 * com muito menos código. Se o estado crescer, o próximo passo seria @ngrx/signals.
 */
@Injectable({ providedIn: 'root' })
export class PaymentsStore {
  private readonly http = inject(HttpClient);
  private readonly api = '/api/payments';
  /** No build de demo (Vercel) o backend é simulado no navegador; o resto do store é idêntico. */
  private readonly demo = environment.demo ? inject(DemoBackend) : null;
  readonly isDemo = environment.demo;

  private readonly _payments = signal<Payment[]>([]);
  private readonly _selectedId = signal<string | null>(null);
  private readonly _connected = signal(false);
  private readonly _submitting = signal(false);
  private readonly _error = signal<string | null>(null);

  readonly payments = this._payments.asReadonly();
  readonly connected = this._connected.asReadonly();
  readonly submitting = this._submitting.asReadonly();
  readonly error = this._error.asReadonly();

  readonly selected = computed(() =>
    this._payments().find(p => p.id === this._selectedId()) ?? this._payments()[0] ?? null);

  readonly stats = computed(() => {
    const all = this._payments();
    const count = (s: Payment['status']) => all.filter(p => p.status === s).length;
    return {
      total: all.length,
      approved: count('Approved'),
      review: count('ManualReview'),
      rejected: count('Rejected'),
      pending: count('PendingCompliance'),
    };
  });

  constructor() {
    this.load();
    this.connect();
  }

  select(id: string): void {
    this._selectedId.set(id);
  }

  async load(): Promise<void> {
    if (this.demo) { this._payments.set(this.demo.list()); return; }
    const list = await firstValueFrom(this.http.get<Payment[]>(this.api));
    this._payments.set(list);
  }

  /**
   * Envia a ordem com Idempotency-Key.
   * A MESMA chave é reaproveitada nos retries: se a primeira tentativa chegou ao
   * servidor mas a resposta se perdeu, o retry recebe a resposta original
   * (header Idempotent-Replayed) e o pagamento NÃO é duplicado.
   */
  async submit(request: SubmitPaymentRequest): Promise<Payment | null> {
    const idempotencyKey = crypto.randomUUID();
    const headers = new HttpHeaders({ 'Idempotency-Key': idempotencyKey });

    this._submitting.set(true);
    this._error.set(null);
    if (this.demo) {
      try {
        await new Promise(r => setTimeout(r, 250)); // latência simulada
        const created = this.demo.submit(request, idempotencyKey);
        this.upsert(created);
        this._selectedId.set(created.id);
        return created;
      } catch (e) {
        this._error.set((e as Error).message);
        return null;
      } finally {
        this._submitting.set(false);
      }
    }
    try {
      for (let attempt = 1; ; attempt++) {
        try {
          const created = await firstValueFrom(this.http.post<Payment>(this.api, request, { headers }));
          this.upsert(created);
          this._selectedId.set(created.id);
          return created;
        } catch (e) {
          const err = e as HttpErrorResponse;
          const transient = err.status === 0 || err.status >= 500; // rede/servidor: vale tentar de novo
          if (!transient || attempt >= 3) throw err;
          await new Promise(r => setTimeout(r, 300 * 2 ** attempt)); // backoff exponencial
        }
      }
    } catch (e) {
      const err = e as HttpErrorResponse;
      this._error.set(err.error?.detail ?? 'Não foi possível enviar a ordem.');
      return null;
    } finally {
      this._submitting.set(false);
    }
  }

  async review(id: string, approve: boolean): Promise<void> {
    if (this.demo) { this.upsert(this.demo.review(id, approve)); return; }
    const updated = await firstValueFrom(this.http.post<Payment>(`${this.api}/${id}/review`,
      { approve, analyst: 'analista.demo', note: approve ? 'Documentação conferida.' : 'Risco não mitigado.' }));
    this.upsert(updated);
  }

  private connect(): void {
    if (this.demo) {
      this._connected.set(true);
      const off = this.demo.subscribe(evt => this.onEvent(evt));
      inject(DestroyRef).onDestroy(off);
      return;
    }
    const source = new EventSource(`${this.api}/stream`);
    source.onopen = () => this._connected.set(true);
    source.onerror = () => this._connected.set(false); // o EventSource reconecta sozinho

    const onPayment = (e: MessageEvent) => this.upsert((JSON.parse(e.data) as PaymentEvent).data as Payment);
    source.addEventListener('payment.created', onPayment);
    source.addEventListener('payment.updated', onPayment);
    source.addEventListener('payment.step', (e: MessageEvent) => {
      const evt = JSON.parse(e.data) as PaymentEvent;
      this.appendStep(evt.paymentId, evt.data as TimelineEntry);
    });

    inject(DestroyRef).onDestroy(() => source.close());
  }

  private onEvent(evt: PaymentEvent): void {
    if (evt.type === 'payment.step') this.appendStep(evt.paymentId, evt.data);
    else this.upsert(evt.data);
  }

  /** Atualização imutável: cria um novo array, o que dispara os computed dependentes. */
  private upsert(payment: Payment): void {
    this._payments.update(list => {
      const exists = list.some(p => p.id === payment.id);
      const next = exists ? list.map(p => (p.id === payment.id ? payment : p)) : [payment, ...list];
      return next.sort((a, b) => b.createdAt.localeCompare(a.createdAt));
    });
  }

  private appendStep(paymentId: string, step: TimelineEntry): void {
    this._payments.update(list => list.map(p =>
      p.id === paymentId && p.status === 'PendingCompliance'
        ? { ...p, timeline: [...p.timeline, step] }
        : p));
  }
}
