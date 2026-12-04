import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { problemMessage } from '../api';

interface OutboxEntry {
  id: number; channel: string; recipient: string; template: string; status: string;
  attempts: number; lastError?: string; createdUtc: string; sentUtc?: string;
}

/**
 * Development-only view of the notification outbox (Approver role), backed by /api/dev/*.
 * Recipient is who the message is meant for; outside Production every email is actually
 * delivered to the test mailbox, with this recipient shown in the subject.
 */
@Component({
  selector: 'app-notifications',
  imports: [DatePipe, FormsModule],
  template: `
    <h1>Notifications (development)</h1>
    <p class="hint">
      Every email and Teams card the app has queued. Outside Production all email goes to the test mailbox,
      with the intended recipient in the subject. The dispatcher sends pending rows every 5 seconds.
    </p>

    <section class="card">
      <h2>Run reminders</h2>
      <form class="filters" (ngSubmit)="runReminders()">
        <div>
          <label for="at">As if it were (plant time, optional)</label>
          <input id="at" type="datetime-local" name="at" [(ngModel)]="at" />
        </div>
        <div><button type="submit" [disabled]="busy()">Run due-soon and overdue reminders</button></div>
      </form>
      <p class="hint">Example: pick a date after a CAR's due date at 07:00 to see the overdue email and the Teams digest.</p>
      @if (result()) { <p class="ok" role="status">{{ result() }}</p> }
    </section>

    @if (error()) { <p class="error" role="alert">{{ error() }}</p> }

    <div class="actions">
      <button type="button" class="secondary" (click)="load()">Refresh</button>
      <span class="hint" aria-live="polite">{{ rows().length }} message(s), newest first</span>
    </div>

    <table class="list">
      <thead>
        <tr>
          <th scope="col">#</th><th scope="col">Event</th><th scope="col">Channel</th><th scope="col">Intended recipient</th>
          <th scope="col">Status</th><th scope="col">Attempts</th><th scope="col">Queued (UTC)</th><th scope="col">Sent (UTC)</th>
        </tr>
      </thead>
      <tbody>
        @for (r of rows(); track r.id) {
          <tr>
            <td>{{ r.id }}</td>
            <td>{{ r.template }}</td>
            <td>{{ r.channel === 'Teams' ? 'Teams card' : 'Email' }}</td>
            <td>{{ r.recipient }}</td>
            <td>
              <span class="badge" [class.status-Closed]="r.status === 'Sent'" [class.overdue]="r.status === 'Failed'">
                {{ r.status === 'Sent' ? '✔ Sent' : r.status === 'Failed' ? '✖ Failed' : '… Pending' }}
              </span>
              @if (r.lastError) { <div class="hint">{{ r.lastError }}</div> }
            </td>
            <td>{{ r.attempts }}</td>
            <td>{{ r.createdUtc | date: 'yyyy-MM-dd HH:mm:ss' : 'UTC' }}</td>
            <td>{{ r.sentUtc ? (r.sentUtc | date: 'yyyy-MM-dd HH:mm:ss' : 'UTC') : '—' }}</td>
          </tr>
        } @empty {
          <tr><td colspan="8">No notifications yet. Open, close or cancel a CAR to create some.</td></tr>
        }
      </tbody>
    </table>
  `,
})
export class NotificationsPage implements OnInit {
  private http = inject(HttpClient);
  rows = signal<OutboxEntry[]>([]);
  error = signal('');
  result = signal('');
  busy = signal(false);
  at = '';

  ngOnInit() { this.load(); }

  load() {
    this.error.set('');
    this.http.get<OutboxEntry[]>('/api/dev/outbox').subscribe({
      next: (r) => this.rows.set(r),
      error: (e) => this.error.set(e.status === 403 ? 'Only an Approver can see notifications.' : e.status === 404
        ? 'This page works only when the API runs in Development.' : problemMessage(e)),
    });
  }

  runReminders() {
    this.busy.set(true);
    this.result.set('');
    const params: Record<string, string> = this.at ? { at: this.at } : {};
    this.http.post<{ dueSoon: number; overdue: number; digest: boolean }>('/api/dev/reminders/run', null, { params }).subscribe({
      next: (r) => {
        this.result.set(`Queued ${r.dueSoon} due-soon and ${r.overdue} overdue email(s)${r.digest ? ' and a Teams digest' : ''}.`);
        this.busy.set(false);
        this.load();
      },
      error: (e) => {
        this.error.set(problemMessage(e));
        this.busy.set(false);
      },
    });
  }
}
