import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { CurrencyPipe, DatePipe } from '@angular/common';
import { PaymentsStore } from '../../core/payments.store';

@Component({
  selector: 'app-payment-detail',
  imports: [CurrencyPipe, DatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (payment(); as p) {
      <section class="panel detail">
        <header class="panel-head">
          <h2>Análise do agente</h2>
          <span class="badge" [attr.data-status]="p.status">{{ p.status }}</span>
        </header>

        <div class="summary">
          <div>
            <span class="muted">Beneficiário</span>
            <strong>{{ p.beneficiary.name }}</strong>
            <span class="mono muted">{{ p.beneficiary.country }} · {{ p.beneficiary.accountNumber }}</span>
          </div>
          <div class="right">
            <span class="muted">{{ p.channel }}</span>
            <strong class="big">{{ p.amount | currency: p.currency : 'symbol' : '1.2-2' }}</strong>
          </div>
        </div>

        @if (p.decision; as d) {
          <div class="decision" [attr.data-verdict]="d.verdict">
            <div class="gauge" [style.--risk]="d.riskScore">
              <span>{{ d.riskScore }}</span><small>risco</small>
            </div>
            <div>
              <p class="rationale">{{ d.rationale }}</p>
              <div class="citations">
                @for (c of d.citations; track c) { <span class="cite mono">📄 {{ c }}</span> }
              </div>
              <span class="mono muted">decidido por {{ d.decidedBy }}</span>
            </div>
          </div>
          @if (p.status === 'ManualReview') {
            <div class="actions">
              <button class="primary" (click)="store.review(p.id, true)">Aprovar</button>
              <button class="ghost" (click)="store.review(p.id, false)">Rejeitar</button>
            </div>
          }
        } @else {
          <div class="thinking mono"><i></i> agente analisando…</div>
        }

        <h3>Trace em tempo real</h3>
        <ol class="timeline">
          @for (t of timeline(); track $index) {
            <li [attr.data-kind]="kind(t.step)">
              <span class="step mono">{{ t.step }}</span>
              <p>{{ t.detail }}</p>
              <time class="mono muted">{{ t.at | date: 'HH:mm:ss.SSS' }}</time>
            </li>
          }
        </ol>
      </section>
    }
  `,
})
export class PaymentDetailComponent {
  protected readonly store = inject(PaymentsStore);
  protected readonly payment = this.store.selected;
  protected readonly timeline = computed(() => [...(this.payment()?.timeline ?? [])].sort((a, b) => a.at.localeCompare(b.at)));

  protected kind(step: string): string {
    if (step.startsWith('tool:')) return 'tool';
    if (step === 'guardrail') return 'guard';
    if (step === 'decision' || step === 'manual_review') return 'done';
    if (step === 'retrieval') return 'rag';
    return 'info';
  }
}
