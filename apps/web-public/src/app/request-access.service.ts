import { Injectable } from '@angular/core';

export interface AccessRequest {
  name: string;
  email: string;
  country: string;
  experience: string;
  intendedUse: string;
  contactPreference: string;
  consent: boolean;
  website: string;
}

export type AccessRequestResult =
  { state: 'accepted' } | { state: 'unavailable'; retryAfterSeconds: number };

@Injectable({ providedIn: 'root' })
export class RequestAccessService {
  async submit(request: AccessRequest): Promise<AccessRequestResult> {
    try {
      const response = await fetch('/api/v1/access-requests', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(request),
        credentials: 'omit',
        redirect: 'error',
        signal: AbortSignal.timeout(10_000),
      });
      if (response.status === 202) return { state: 'accepted' };
    } catch {
      // Never report a network or routing failure as a successful submission.
    }
    return { state: 'unavailable', retryAfterSeconds: 60 };
  }
}
