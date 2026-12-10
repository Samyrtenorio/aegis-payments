// Espelho TypeScript dos DTOs da API (Aegis.Api/Features/Payments/PaymentDto.cs).
// Em um time maior, eu geraria estes tipos a partir do OpenAPI (openapi-typescript)
// para o contrato front/back nunca divergir em silêncio.

export type PaymentChannel = 'Swift' | 'Clearing' | 'Account';
export type PaymentStatus = 'PendingCompliance' | 'Approved' | 'Rejected' | 'ManualReview';

export interface Beneficiary {
  name: string;
  country: string;
  accountNumber: string;
  bankCode?: string | null;
}

export interface Decision {
  verdict: 'Approved' | 'Rejected' | 'ManualReview';
  riskScore: number;
  rationale: string;
  citations: string[];
  decidedBy: string;
}

export interface TimelineEntry {
  step: string;
  detail: string;
  at: string;
}

export interface Payment {
  id: string;
  clientId: string;
  amount: number;
  currency: string;
  channel: PaymentChannel;
  beneficiary: Beneficiary;
  purpose: string;
  status: PaymentStatus;
  decision: Decision | null;
  timeline: TimelineEntry[];
  createdAt: string;
  updatedAt: string;
}

export interface SubmitPaymentRequest {
  amount: number;
  currency: string;
  channel: PaymentChannel;
  beneficiary: Beneficiary;
  purpose: string;
}

/** Eventos que chegam pelo Server-Sent Events (/api/payments/stream). */
export type PaymentEvent =
  | { type: 'payment.created' | 'payment.updated'; paymentId: string; data: Payment }
  | { type: 'payment.step'; paymentId: string; data: TimelineEntry };
