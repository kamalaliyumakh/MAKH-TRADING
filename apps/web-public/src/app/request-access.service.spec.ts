import { afterEach, describe, expect, it, vi } from 'vitest';
import { AccessRequest, RequestAccessService } from './request-access.service';

const request: AccessRequest = {
  name: 'Test Applicant',
  email: 'tester@example.invalid',
  country: 'NG',
  experience: '',
  intendedUse: 'research',
  contactPreference: '',
  consent: true,
  website: '',
};

describe('RequestAccessService', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('posts the request and acknowledges only a backend 202', async () => {
    const fetch = vi.fn().mockResolvedValue({ status: 202 });
    vi.stubGlobal('fetch', fetch);
    await expect(new RequestAccessService().submit(request)).resolves.toEqual({
      state: 'accepted',
    });
    expect(fetch).toHaveBeenCalledWith(
      '/api/v1/access-requests',
      expect.objectContaining({
        method: 'POST',
        redirect: 'error',
        body: JSON.stringify(request),
      }),
    );
  });

  it('does not report acceptance from an HTML fallback', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ status: 200 }));
    await expect(new RequestAccessService().submit(request)).resolves.toEqual({
      state: 'unavailable',
      retryAfterSeconds: 60,
    });
  });
});
