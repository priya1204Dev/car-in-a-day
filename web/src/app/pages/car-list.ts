import { Component, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Api, CarListItem, SEVERITIES, STATUSES, STATUS_LABEL, problemMessage } from '../api';
import { OverdueBadge, SeverityBadge, StatusBadge } from './badges';

/** List with filters for status, severity and overdue (UI-01). Filters live in the URL. */
@Component({
  selector: 'app-car-list',
  imports: [FormsModule, RouterLink, StatusBadge, SeverityBadge, OverdueBadge],
  template: `
    <h1>CARs</h1>
    <form class="filters" (ngSubmit)="apply()" aria-label="Filter CARs">
      <div>
        <label for="f-status">Status</label>
        <select id="f-status" name="status" [(ngModel)]="f.status" (change)="apply()">
          <option value="">Any</option>
          @for (s of statuses; track s) { <option [value]="s">{{ labels[s] }}</option> }
        </select>
      </div>
      <div>
        <label for="f-sev">Severity</label>
        <select id="f-sev" name="severity" [(ngModel)]="f.severity" (change)="apply()">
          <option value="">Any</option>
          @for (s of severities; track s) { <option [value]="s">{{ s }}</option> }
        </select>
      </div>
      <div>
        <label for="f-overdue">Overdue</label>
        <select id="f-overdue" name="overdue" [(ngModel)]="f.overdue" (change)="apply()">
          <option value="">Any</option>
          <option value="true">Overdue only</option>
          <option value="false">Not overdue</option>
        </select>
      </div>
    </form>

    @if (error()) { <p class="error" role="alert">{{ error() }}</p> }
    <p aria-live="polite" class="hint">{{ cars().length }} CAR(s)</p>

    <table class="list">
      <thead>
        <tr>
          <th scope="col">Number</th><th scope="col">Title</th><th scope="col">Status</th>
          <th scope="col">Severity</th><th scope="col">Owner</th><th scope="col">Due</th>
        </tr>
      </thead>
      <tbody>
        @for (c of cars(); track c.id) {
          <tr>
            <td><a [routerLink]="['/cars', c.id]">{{ c.number }}</a></td>
            <td>{{ c.title }}</td>
            <td><app-status [status]="c.status" /></td>
            <td><app-severity [severity]="c.severity" /></td>
            <td>{{ c.ownerEmail ?? '—' }}</td>
            <td>{{ c.dueDate ?? '—' }} <app-overdue [overdue]="c.isOverdue" /></td>
          </tr>
        } @empty {
          <tr><td colspan="6">No CARs match these filters.</td></tr>
        }
      </tbody>
    </table>
  `,
})
export class CarListPage {
  private api = inject(Api);
  private router = inject(Router);

  // Bound from the query string.
  status = input<string>();
  severity = input<string>();
  overdue = input<string>();

  statuses = STATUSES;
  severities = SEVERITIES;
  labels = STATUS_LABEL;
  f = { status: '', severity: '', overdue: '' };
  cars = signal<CarListItem[]>([]);
  error = signal('');

  constructor() {
    effect(() => {
      this.f = { status: this.status() ?? '', severity: this.severity() ?? '', overdue: this.overdue() ?? '' };
      this.api.cars(this.f).subscribe({ next: (c) => this.cars.set(c), error: (e) => this.error.set(problemMessage(e)) });
    });
  }

  apply() {
    const q = Object.fromEntries(Object.entries(this.f).filter(([, v]) => v));
    this.router.navigate(['/cars'], { queryParams: q });
  }
}
