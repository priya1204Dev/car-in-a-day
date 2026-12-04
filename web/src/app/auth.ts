import { HttpClient, HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, tap, throwError } from 'rxjs';
import { LoginResponse } from './api';

/**
 * The access token lives in memory only (a signal), never in localStorage.
 * Reloading the page therefore signs the user out; that is deliberate.
 */
@Injectable({ providedIn: 'root' })
export class Auth {
  private http = inject(HttpClient);
  private router = inject(Router);
  private session = signal<LoginResponse | null>(null);

  readonly user = this.session.asReadonly();
  readonly signedIn = computed(() => this.session() !== null);
  readonly isApprover = computed(() => this.session()?.roles.includes('Car.Approver') ?? false);

  get token() { return this.session()?.accessToken ?? null; }

  login(userName: string, password: string) {
    return this.http.post<LoginResponse>('/auth/login', { userName, password }).pipe(tap((r) => this.session.set(r)));
  }

  logout() {
    this.session.set(null);
    this.router.navigate(['/login']);
  }
}

export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(Auth);
  const token = auth.token;
  if (token && req.url.startsWith('/api/')) {
    req = req.clone({ setHeaders: { Authorization: `Bearer ${token}` } });
  }
  return next(req).pipe(
    catchError((err: HttpErrorResponse) => {
      if (err.status === 401 && req.url.startsWith('/api/')) auth.logout();
      return throwError(() => err);
    }),
  );
};

export const authGuard: CanActivateFn = () => {
  const auth = inject(Auth);
  return auth.signedIn() ? true : inject(Router).createUrlTree(['/login']);
};
