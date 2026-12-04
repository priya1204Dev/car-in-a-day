import { Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { Auth } from './auth';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <a class="skip" href="#main">Skip to content</a>
    <header class="topbar">
      <span class="brand">CAR · Acme Rockets</span>
      @if (auth.signedIn()) {
        <nav aria-label="Main">
          <a routerLink="/" routerLinkActive="active" [routerLinkActiveOptions]="{ exact: true }">Dashboard</a>
          <a routerLink="/cars" routerLinkActive="active" [routerLinkActiveOptions]="{ exact: true }">CARs</a>
          <a routerLink="/cars/new" routerLinkActive="active">New CAR</a>
          @if (auth.isApprover()) {
            <a routerLink="/notifications" routerLinkActive="active">Notifications</a>
          }
        </nav>
        <span class="who">{{ auth.user()?.email }} ({{ roles() }})</span>
        <button type="button" class="secondary" (click)="auth.logout()">Sign out</button>
      }
    </header>
    <main id="main" tabindex="-1"><router-outlet /></main>
  `,
})
export class App {
  auth = inject(Auth);
  roles = () => (this.auth.user()?.roles ?? []).map((r) => r.replace('Car.', '')).join(', ') || 'no CAR role';
}
