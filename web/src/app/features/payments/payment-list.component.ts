import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { CurrencyPipe, DatePipe } from '@angular/common';
import { PaymentsStore } from '../../core/payments.store';

@Component({
  selector: 'app-payment-list',
  imports: [CurrencyPipe, DatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="panel">
      <header class="panel-head">
        <h2>Ordens</h2>
        <span class="mono muted">{{ store.stats().total }} no total</span>
      </header>

      <div class="kpis">
        <div><b>{{ store.stats().approved }}</b><span>aprovadas</span></div>
        <div><b>{{ store.stats().review }}</b><span>revisão</span></div>
        <div><b>{{ store.stats().rejected }}</b><span>rejeitadas</span></div>
        <div><b>{{ store.stats().pending }}</b><span>em análise</span></div>
      </div>

      <ul class="orders">
        @for (p of store.payments(); track p.id) {
          <li [class.active]="store.selected()?.id === p.id" (click)="store.select(p.id)">
            <div>
              <strong>{{ p.beneficiary.name }}</strong>
              <span class="mono muted">{{ p.channel }} · {{ p.beneficiary.country }} · {{ p.createdAt | date: 'HH:mm:ss' }}</span>
            </div>
            <div class="right">
              <span class="amount">{{ p.amount | currency: p.currency : 'symbol' : '1.0-0' }}</span>
              <span class="badge" [attr.data-status]="p.status">{{ label(p.status) }}</span>
            </div>
          </li>
        } @empty {
          <li class="empty">Nenhuma ordem ainda. Use um cenário ao lado. ←</li>
        }
      </ul>
    </section>
  `,
})
export class PaymentListComponent {
  protected readonly store = inject(PaymentsStore);

  protected label(status: string): string {
    return ({ PendingCompliance: 'em análise', Approved: 'aprovada', Rejected: 'rejeitada', ManualReview: 'revisão' } as Record<string, string>)[status] ?? status;
  }
}
