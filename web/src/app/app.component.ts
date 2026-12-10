import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { PaymentFormComponent } from './features/payments/payment-form.component';
import { PaymentListComponent } from './features/payments/payment-list.component';
import { PaymentDetailComponent } from './features/payments/payment-detail.component';
import { PaymentsStore } from './core/payments.store';

@Component({
  selector: 'app-root',
  imports: [PaymentFormComponent, PaymentListComponent, PaymentDetailComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header class="topbar">
      <div class="brand"><span class="logo">◆</span> Aegis <small>cross-border payments</small></div>
      <div class="status mono">
        <i [class.on]="store.connected()"></i>
        {{ store.isDemo ? 'demo · backend simulado no navegador' : (store.connected() ? 'stream conectado' : 'reconectando…') }}
      </div>
    </header>
    <main class="grid">
      <app-payment-form />
      <app-payment-list />
      <app-payment-detail />
    </main>
  `,
})
export class AppComponent {
  protected readonly store = inject(PaymentsStore);
}
