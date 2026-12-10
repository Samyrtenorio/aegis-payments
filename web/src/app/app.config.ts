import { ApplicationConfig, provideZonelessChangeDetection } from '@angular/core';
import { provideHttpClient, withFetch } from '@angular/common/http';

/**
 * Zoneless: sem zone.js. O Angular só re-renderiza quando um Signal muda,
 * em vez de verificar a árvore inteira a cada evento assíncrono.
 * Resultado: menos trabalho por evento, bundle menor e fluxo de dados explícito.
 */
export const appConfig: ApplicationConfig = {
  providers: [
    provideZonelessChangeDetection(),
    provideHttpClient(withFetch()),
  ],
};
