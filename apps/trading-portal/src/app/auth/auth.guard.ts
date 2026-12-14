import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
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
