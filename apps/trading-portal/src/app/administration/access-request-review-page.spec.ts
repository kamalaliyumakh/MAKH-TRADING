import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AccessRequestReviewPage, accessRequestReviewGuard } from './access-request-review-page';
import { Observable, firstValueFrom } from 'rxjs';

describe('AccessRequestReviewPage', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({
      imports: [AccessRequestReviewPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    }),
  );

  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('does not treat a landing page response as permission', async () => {
    const result = TestBed.runInInjectionContext(() =>
      accessRequestReviewGuard(
        {} as Parameters<typeof accessRequestReviewGuard>[0],
        {} as Parameters<typeof accessRequestReviewGuard>[1],
      ),
    );
    const resolved = firstValueFrom(result as Observable<unknown>);
    TestBed.inject(HttpTestingController)
      .expectOne('/api/v1/administration/access-requests/permission')
      .flush('<html>Landing page</html>');
    expect(String(await resolved)).toBe('/app');
  });

  it('shows an empty pending queue from the API', async () => {
    const fixture = TestBed.createComponent(AccessRequestReviewPage);
    fixture.detectChanges();
    TestBed.inject(HttpTestingController)
      .expectOne('/api/v1/administration/access-requests/?status=Pending&offset=0')
      .flush([]);
    await fixture.whenStable();
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('No pending requests');
  });
});
