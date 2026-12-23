import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { HOSTED_TRADING_AUTH } from '../auth/trading-session.service';
import { UsersRolesPage } from './users-roles-page';

describe('UsersRolesPage', () => {
  it('lists account status and roles without offering an action before a user request', async () => {
    TestBed.configureTestingModule({
      imports: [UsersRolesPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: HOSTED_TRADING_AUTH, useValue: true },
      ],
    });
    const fixture = TestBed.createComponent(UsersRolesPage);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/v1/administration/users?offset=0').flush([
      {
        id: 'example',
        email: 'tester@example.test',
        displayName: 'Paper Tester',
        emailConfirmed: true,
        requestCreated: true,
        disabledAt: null,
        roles: ['Paper.Trader'],
        pending: null,
      },
    ]);
    await fixture.whenStable();
    fixture.detectChanges();
    const table = (fixture.nativeElement as HTMLElement).querySelector('table')!;
    expect(table.querySelectorAll('th[scope="col"]')).toHaveLength(5);
    expect(table.textContent).toContain('Paper Tester');
    expect(table.textContent).toContain('Verified');
    expect(table.textContent).toContain('Paper.Trader');
    expect(table.textContent).toContain('User request required');
    expect(table.querySelector('button')).toBeNull();
    http.verify();
  });
});
