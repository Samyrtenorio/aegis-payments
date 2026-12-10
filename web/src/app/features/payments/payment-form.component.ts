import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { PaymentsStore } from '../../core/payments.store';
import { PaymentChannel } from '../../core/payments.models';

/** Cenários prontos para demonstrar cada caminho do agente em uma entrevista. */
const SCENARIOS = [
  { label: 'Aprovado', amount: 18500, currency: 'USD', channel: 'Swift', name: 'Lisboa Software Lda', country: 'PT', purpose: 'Pagamento de licenças de software' },
  { label: 'Acima do limite', amount: 82000, currency: 'EUR', channel: 'Clearing', name: 'Hamburg Logistics GmbH', country: 'DE', purpose: 'Importação de equipamentos' },
  { label: 'Sanção', amount: 9000, currency: 'USD', channel: 'Account', name: 'ACME Shel Holding', country: 'AE', purpose: 'Consultoria' },
  { label: 'Finalidade sensível', amount: 4200, currency: 'USD', channel: 'Swift', name: 'Blue Harbor Ltd', country: 'GB', purpose: 'Compra de criptoativos' },
] as const;

@Component({
  selector: 'app-payment-form',
  imports: [ReactiveFormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="panel">
      <header class="panel-head">
        <h2>Nova ordem</h2>
        <span class="mono muted">POST /api/payments</span>
      </header>

      <div class="scenarios">
        @for (s of scenarios; track s.label) {
          <button type="button" class="chip-btn" (click)="fill(s)">{{ s.label }}</button>
        }
      </div>

      <form [formGroup]="form" (ngSubmit)="submit()">
        <div class="row">
          <label>Valor<input type="number" formControlName="amount" min="0.01" step="0.01"></label>
          <label class="narrow">Moeda
            <select formControlName="currency">
              @for (c of currencies; track c) { <option [value]="c">{{ c }}</option> }
            </select>
          </label>
        </div>

        <label>Canal</label>
        <div class="segmented">
          @for (c of channels; track c) {
            <button type="button" [class.on]="form.controls.channel.value === c" (click)="form.controls.channel.setValue(c)">{{ c }}</button>
          }
        </div>

        <label>Beneficiário<input formControlName="name" placeholder="Razão social"></label>
        <div class="row">
          <label class="narrow">País<input formControlName="country" maxlength="2" placeholder="PT"></label>
          <label>Conta / IBAN<input formControlName="accountNumber"></label>
        </div>
        <label>Finalidade<input formControlName="purpose" placeholder="Ex.: pagamento de fornecedor"></label>

        @if (store.error(); as error) { <p class="error">{{ error }}</p> }

        <button class="primary" type="submit" [disabled]="form.invalid || store.submitting()">
          {{ store.submitting() ? 'Enviando…' : 'Enviar para compliance →' }}
        </button>
        <p class="hint mono">Idempotency-Key gerada a cada envio e reusada nos retries.</p>
      </form>
    </section>
  `,
})
export class PaymentFormComponent {
  protected readonly store = inject(PaymentsStore);
  protected readonly scenarios = SCENARIOS;
  protected readonly channels: PaymentChannel[] = ['Swift', 'Clearing', 'Account'];
  protected readonly currencies = ['USD', 'EUR', 'GBP', 'BRL', 'CHF', 'JPY'];

  protected readonly form = inject(NonNullableFormBuilder).group({
    amount: [18500, [Validators.required, Validators.min(0.01)]],
    currency: ['USD', Validators.required],
    channel: ['Swift' as PaymentChannel, Validators.required],
    name: ['Lisboa Software Lda', Validators.required],
    country: ['PT', [Validators.required, Validators.pattern(/^[A-Za-z]{2}$/)]],
    accountNumber: ['PT50000201231234567890154', Validators.required],
    purpose: ['Pagamento de licenças de software', Validators.required],
  });

  protected fill(s: (typeof SCENARIOS)[number]): void {
    this.form.patchValue({
      amount: s.amount, currency: s.currency, channel: s.channel as PaymentChannel,
      name: s.name, country: s.country, purpose: s.purpose,
    });
  }

  protected async submit(): Promise<void> {
    const v = this.form.getRawValue();
    await this.store.submit({
      amount: v.amount,
      currency: v.currency,
      channel: v.channel,
      purpose: v.purpose,
      beneficiary: { name: v.name, country: v.country.toUpperCase(), accountNumber: v.accountNumber },
    });
  }
}
