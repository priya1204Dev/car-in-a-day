import { Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, Dashboard, SEVERITIES, STATUS_LABEL, CarStatus, problemMessage } from '../api';

/** Counts of open CARs by status, severity and overdue (UI-02). Each number links to the filtered list. */
@Component({
  selector: 'app-dashboard',
  imports: [RouterLink],
  template: `
    <h1>Dashboard</h1>
    @if (error()) { <p class="error" role="alert">{{ error() }}</p> }
    @if (data(); as d) {
      <div class="tiles">
        <a class="tile" routerLink="/cars"><span class="num">{{ d.open }}</span> open CARs</a>
        <a class="tile warn" routerLink="/cars" [queryParams]="{ overdue: 'true' }"><span class="num">{{ d.overdue }}</span> ⚠ overdue</a>
      </div>

      <div class="two-col">
        <section class="card">
          <h2>By status</h2>
          <table>
            <caption class="sr-only">Open CARs by status</caption>
            <thead><tr><th scope="col">Status</th><th scope="col">CARs</th><th scope="col"><span class="sr-only">Share</span></th></tr></thead>
            <tbody>
              @for (s of statuses(d); track s) {
                <tr>
                  <th scope="row"><a routerLink="/cars" [queryParams]="{ status: s }">{{ label(s) }}</a></th>
                  <td>{{ d.byStatus[s] }}</td>
                  <td><span class="bar" [style.width.%]="pct(d.byStatus[s], d.open)" aria-hidden="true"></span></td>
                </tr>
              }
            </tbody>
          </table>
        </section>
        <section class="card">
          <h2>By severity</h2>
          <table>
            <caption class="sr-only">Open CARs by severity</caption>
            <thead><tr><th scope="col">Severity</th><th scope="col">CARs</th><th scope="col"><span class="sr-only">Share</span></th></tr></thead>
            <tbody>
              @for (s of severities; track s) {
                <tr>
                  <th scope="row"><a routerLink="/cars" [queryParams]="{ severity: s }">{{ s }}</a></th>
                  <td>{{ d.bySeverity[s] }}</td>
                  <td><span class="bar" [style.width.%]="pct(d.bySeverity[s], d.open)" aria-hidden="true"></span></td>
                </tr>
              }
            </tbody>
          </table>
        </section>
      </div>
    }
  `,
})
export class DashboardPage {
  data = signal<Dashboard | null>(null);
  error = signal('');
  severities = SEVERITIES;

  constructor() {
    inject(Api).dashboard().subscribe({ next: (d) => this.data.set(d), error: (e) => this.error.set(problemMessage(e)) });
  }

  statuses = (d: Dashboard) => Object.keys(d.byStatus) as CarStatus[];
  label = (s: CarStatus) => STATUS_LABEL[s];
  pct = (n: number, total: number) => (total ? (100 * n) / total : 0);
}
