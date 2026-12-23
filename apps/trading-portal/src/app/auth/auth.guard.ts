import { HttpClient } from '@angular/common/http';
import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of, timeout } from 'rxjs';
import { LocalUatAuthService } from './local-uat-auth.service';
import { HOSTED_TRADING_AUTH, TradingSessionService } from './trading-session.service';

export const localUatAuthGuard: CanActivateFn = (_route, state) => {
  const router = inject(Router);
  const authenticated = inject(HOSTED_TRADING_AUTH)
    ? !!inject(TradingSessionService).token
    : inject(LocalUatAuthService).isAuthenticated();
  return authenticated
    ? true
    : router.createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
};

export const demoOnlyGuard: CanActivateFn = () =>
  !inject(HOSTED_TRADING_AUTH) || inject(Router).createUrlTree(['/login']);

export const hostedOnlyGuard: CanActivateFn = () =>
  inject(HOSTED_TRADING_AUTH) || inject(Router).createUrlTree(['/login']);

export const usersRolesGuard: CanActivateFn = () => {
  const router = inject(Router);
  const denied = router.createUrlTree(['/app']);
  if (!inject(HOSTED_TRADING_AUTH) || !inject(TradingSessionService).adminElevated) return denied;
  return inject(HttpClient)
    .get('/api/v1/administration/users/permission', { observe: 'response', responseType: 'text' })
    .pipe(
      timeout(5000),
      map((response) => (response.status === 204 ? true : denied)),
      catchError(() => of(denied)),
    );
};
