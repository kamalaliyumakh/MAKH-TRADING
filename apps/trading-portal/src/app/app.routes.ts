import { Routes } from '@angular/router';
import { DashboardPage } from './dashboard/dashboard-page';
import { ScannerPage } from './scanner/scanner-page';
import { SymbolWorkspacePage } from './symbol-workspace/symbol-workspace-page';
import { TradingPage } from './trading/trading-page';
import { RiskConsolePage } from './risk-console/risk-console-page';
import { JournalPage } from './journal/journal-page';
import {
  demoOnlyGuard,
  hostedOnlyGuard,
  localUatAuthGuard,
  usersRolesGuard,
} from './auth/auth.guard';
import { LoginPage } from './auth/login-page';
import { RegisterPage } from './auth/register-page';
import { VerifyEmailPage } from './auth/verify-email-page';
import { ForgotPasswordPage } from './auth/forgot-password-page';
import { ResetPasswordPage } from './auth/reset-password-page';
import { TwoFactorPage } from './auth/two-factor-page';

export const routes: Routes = [
  { path: 'login', component: LoginPage, title: 'Sign In — MAKH Trading' },
  {
    path: 'admin-mfa',
    canActivate: [hostedOnlyGuard, localUatAuthGuard],
    loadComponent: () => import('./auth/admin-mfa-page').then((page) => page.AdminMfaPage),
    title: 'Administrator Verification — MAKH Trading',
  },
  {
    path: 'app/request-profile-change',
    canActivate: [hostedOnlyGuard, localUatAuthGuard],
    loadComponent: () =>
      import('./auth/request-profile-change-page').then((page) => page.RequestProfileChangePage),
    title: 'Request Paper Profile Change — MAKH Trading',
  },
  {
    path: 'app/admin/users',
    canActivate: [localUatAuthGuard, usersRolesGuard],
    loadComponent: () =>
      import('./administration/users-roles-page').then((page) => page.UsersRolesPage),
    title: 'Users & Roles — MAKH Trading',
  },
  {
    path: 'app/simulated-orders',
    canActivate: [hostedOnlyGuard, localUatAuthGuard],
    loadComponent: () =>
      import('./trading/paper-workspace-page').then((page) => page.PaperWorkspacePage),
    title: 'Simulated Orders — MAKH Trading',
  },
  {
    path: 'app/paper-risk-rules',
    canActivate: [hostedOnlyGuard, localUatAuthGuard],
    data: { paperRisk: true },
    loadComponent: () =>
      import('./trading/paper-workspace-page').then((page) => page.PaperWorkspacePage),
    title: 'Paper Risk Rules — MAKH Trading',
  },
  {
    path: 'access-confirm',
    canActivate: [hostedOnlyGuard],
    loadComponent: () =>
      import('./auth/access-confirm-page').then((page) => page.AccessConfirmPage),
    title: 'Verify Access Request — MAKH Trading',
  },
  {
    path: 'recover-password',
    canActivate: [hostedOnlyGuard],
    loadComponent: () =>
      import('./auth/password-recovery-page').then((page) => page.PasswordRecoveryPage),
    title: 'Reset Password — MAKH Trading',
  },
  {
    path: 'enroll',
    canActivate: [hostedOnlyGuard],
    loadComponent: () =>
      import('./auth/tester-enrollment-page').then((page) => page.TesterEnrollmentPage),
    title: 'Account Setup — MAKH Trading',
  },
  {
    path: 'register',
    component: RegisterPage,
    canActivate: [demoOnlyGuard],
    title: 'Register — MAKH Trading',
  },
  {
    path: 'verify-email',
    component: VerifyEmailPage,
    canActivate: [demoOnlyGuard],
    title: 'Verify Email — MAKH Trading',
  },
  {
    path: 'forgot-password',
    component: ForgotPasswordPage,
    canActivate: [demoOnlyGuard],
    title: 'Forgot Password — MAKH Trading',
  },
  {
    path: 'reset-password',
    component: ResetPasswordPage,
    canActivate: [demoOnlyGuard],
    title: 'Reset Password — MAKH Trading',
  },
  {
    path: 'two-factor',
    component: TwoFactorPage,
    title: 'Two-Factor Authentication — MAKH Trading',
  },
  {
    path: 'app',
    component: DashboardPage,
    canActivate: [localUatAuthGuard],
    title: 'Trading Dashboard — MAKH Trading',
  },
  {
    path: 'app/scanner',
    component: ScannerPage,
    canActivate: [localUatAuthGuard],
    title: 'Candidate Scanner — MAKH Trading',
  },
  {
    path: 'app/watchlist',
    canActivate: [hostedOnlyGuard, localUatAuthGuard],
    loadComponent: () =>
      import('./scanner/personal-watchlist-page').then((page) => page.PersonalWatchlistPage),
    title: 'My Watchlist — MAKH Trading',
  },
  {
    path: 'app/trading',
    component: TradingPage,
    canActivate: [localUatAuthGuard],
    title: 'Paper Trading — MAKH Trading',
  },
  {
    path: 'app/risk',
    component: RiskConsolePage,
    canActivate: [localUatAuthGuard],
    title: 'Risk Console — MAKH Trading',
  },
  {
    path: 'app/journal',
    component: JournalPage,
    canActivate: [localUatAuthGuard],
    title: 'Trading Journal — MAKH Trading',
  },
  {
    path: 'app/reports',
    loadComponent: () => import('./reports/reports-page').then((page) => page.ReportsPage),
    canActivate: [localUatAuthGuard],
    title: 'Reports — MAKH Trading',
  },
  { path: 'app/admin', pathMatch: 'full', redirectTo: 'app' },
  {
    path: 'app/admin/access-requests',
    loadChildren: () =>
      import('./administration/access-request-review-page').then((review) => [
        {
          path: '',
          pathMatch: 'full',
          component: review.AccessRequestReviewPage,
          canActivate: [review.accessRequestReviewGuard],
          title: 'Access requests — MAKH Trading',
        },
      ]),
  },
  {
    path: 'app/settings',
    loadComponent: () =>
      import('./auth/account-settings-page').then((page) => page.AccountSettingsPage),
    canActivate: [localUatAuthGuard],
    title: 'Account settings — MAKH Trading',
  },
  {
    path: 'app/symbols/:symbol',
    component: SymbolWorkspacePage,
    canActivate: [localUatAuthGuard],
    title: 'Symbol Workspace — MAKH Trading',
  },
  { path: '', pathMatch: 'full', redirectTo: 'app' },
  { path: '**', redirectTo: 'login' },
];
