import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideHttpClient, withFetch, withInterceptors } from '@angular/common/http';
import { tradingReadInterceptor } from './auth/trading-session.service';
import { provideRouter } from '@angular/router';

import { routes } from './app.routes';
import {
  ScannerApiSnapshotService,
  ScannerRecoverySource,
} from './scanner/scanner-api-snapshot.service';
import { ScannerSignalRTransport, ScannerTransport } from './scanner/scanner-signalr.transport';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideHttpClient(withFetch(), withInterceptors([tradingReadInterceptor])),
    provideRouter(routes),
    { provide: ScannerRecoverySource, useExisting: ScannerApiSnapshotService },
    { provide: ScannerTransport, useExisting: ScannerSignalRTransport },
  ],
};
