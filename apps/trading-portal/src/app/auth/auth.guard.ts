import { HttpClient } from '@angular/common/http';
import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, firstValueFrom, map, of, timeout } from 'rxjs';
import { LocalUatAuthService } from './local-uat-auth.service';
import { HOSTED_TRADING_AUTH, TradingSessionService } from './trading-session.service';

export const localUatAuthGuard: CanActivateFn = (_route, state) => {
  const router = inject(Router);
  const signIn = router.createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
  const authenticated = inject(HOSTED_TRADING_AUTH)
    ? inject(TradingSessionService).ensureSession()
    : inject(LocalUatAuthService).isAuthenticated();
  if (typeof authenticated !== 'boolean') return authenticated.then((ok) => ok || signIn);
  return authenticated ? true : signIn;
};

export const demoOnlyGuard: CanActivateFn = () =>
  !inject(HOSTED_TRADING_AUTH) || inject(Router).createUrlTree(['/login']);

export const hostedOnlyGuard: CanActivateFn = () =>
  inject(HOSTED_TRADING_AUTH) || inject(Router).createUrlTree(['/login']);

export const usersRolesGuard: CanActivateFn = async (_route, state) => {
  const router = inject(Router);
  const http = inject(HttpClient);
  const denied = router.createUrlTree(['/app']);
  if (!inject(HOSTED_TRADING_AUTH)) return denied;
  const session = inject(TradingSessionService);
  if (!(await session.ensureSession())) {
    return router.createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
  }
  if (!session.adminElevated) {
    return session.adminMfaAvailable
      ? router.createUrlTree(['/admin-mfa'], { queryParams: { returnUrl: state.url } })
      : denied;
  }
  return firstValueFrom(
    http
      .get('/api/v1/administration/users/permission', { observe: 'response', responseType: 'text' })
      .pipe(
        timeout(5000),
        map((response) => (response.status === 204 ? true : denied)),
        catchError(() => of(denied)),
      ),
  );
};
