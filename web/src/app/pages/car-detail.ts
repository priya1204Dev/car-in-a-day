import { DatePipe } from '@angular/common';
import { HttpEventType } from '@angular/common/http';
import { Component, OnInit, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import {
  Api, AttachmentInfo, CarDetail, HistoryEntry, STATUS_LABEL, StepField, TRANSITIONS, TransitionCode, UserSummary, problemMessage,
} from '../api';
import { Auth } from '../auth';
import { OverdueBadge, SeverityBadge, StatusBadge } from './badges';

const MAX_BYTES = 25 * 1024 * 1024;
const ALLOWED = ['jpg', 'jpeg', 'png', 'heic', 'pdf', 'docx', 'xlsx', 'pptx', 'txt', 'csv'];

@Component({
  selector: 'app-car-detail',
  imports: [FormsModule, RouterLink, DatePipe, StatusBadge, SeverityBadge, OverdueBadge],
  template: `
    @if (car(); as c) {
      <h1>{{ c.number }} · {{ c.title }}</h1>
      <p class="badges">
        <app-status [status]="c.status" /> <app-severity [severity]="c.severity" /> <app-overdue [overdue]="c.isOverdue" />
        @if (c.canEdit) { <a [routerLink]="['/cars', c.id, 'edit']">Edit draft</a> }
      </p>
      @if (message()) { <p class="ok" role="status">{{ message() }}</p> }
      @if (error()) { <p class="error" role="alert">{{ error() }}</p> }

      <div class="two-col">
        <section class="card">
          <h2>Details</h2>
          <dl>
            <dt>Description</dt><dd class="pre">{{ c.description || '—' }}</dd>
            <dt>Source</dt><dd>{{ c.source || '—' }}</dd>
            <dt>Plant / line</dt><dd>{{ c.plant || '—' }} / {{ c.line || '—' }}</dd>
            <dt>Part number</dt><dd>{{ c.partNumber || '—' }}</dd>
            <dt>Due date</dt><dd>{{ c.dueDate || '—' }}</dd>
            <dt>Initiator</dt><dd>{{ c.initiatorEmail }}</dd>
            <dt>Owner</dt><dd>{{ c.ownerEmail || '—' }}</dd>
            <dt>Approver</dt><dd>{{ c.approverEmail || '—' }}</dd>
            <dt>Containment action</dt><dd class="pre">{{ c.containmentAction || '—' }}</dd>
            <dt>Root cause</dt><dd class="pre">{{ c.rootCause || '—' }}</dd>
            <dt>Corrective action plan</dt><dd class="pre">{{ c.correctiveActionPlan || '—' }}</dd>
            <dt>Verification notes</dt><dd class="pre">{{ c.verificationNotes || '—' }}</dd>
          </dl>
        </section>

        <div>
          @if (c.availableTransitions.length) {
            <section class="card">
              <h2>Next step</h2>
              <form (ngSubmit)="move()">
                <fieldset>
                  <legend>Choose an action</legend>
                  @for (t of c.availableTransitions; track t) {
                    <label class="radio"><input type="radio" name="t" [value]="t" [(ngModel)]="chosen" (change)="prefill()" /> {{ transitions[t].label }}</label>
                  }
                </fieldset>
                @if (chosenField(); as f) {
                  <label for="step-text">{{ transitions[chosen!].fieldLabel }} (required)</label>
                  <textarea id="step-text" name="stepText" rows="4" maxlength="4000" [(ngModel)]="stepText"></textarea>
                }
                <button type="submit" [disabled]="!chosen || busy()">Confirm</button>
              </form>
            </section>
          }

          @if (c.canReassign) {
            <section class="card">
              <h2>Reassign owner</h2>
              <form (ngSubmit)="reassign()">
                <label for="new-owner">New owner</label>
                <select id="new-owner" name="newOwner" [(ngModel)]="newOwner">
                  <option value="">Choose…</option>
                  @for (u of owners(); track u.id) { <option [value]="u.id">{{ u.email }}</option> }
                </select>
                <label for="reassign-comment">Comment</label>
                <input id="reassign-comment" name="reassignComment" [(ngModel)]="reassignComment" />
                <button type="submit" [disabled]="!newOwner || busy()">Reassign</button>
              </form>
            </section>
          }

          <section class="card">
            <h2>Attachments ({{ attachments().length }} of 20)</h2>
            <ul class="files">
              @for (a of attachments(); track a.id) {
                <li>
                  <button type="button" class="link" (click)="download(a)">{{ a.originalName }}</button>
                  <span class="hint">{{ size(a.sizeBytes) }} · {{ a.uploadedByEmail }}</span>
                  @if (canRemove(a)) {
                    <button type="button" class="secondary small" (click)="remove(a)" [attr.aria-label]="'Remove ' + a.originalName">Remove</button>
                  }
                </li>
              } @empty { <li>No files.</li> }
            </ul>
            @if (c.canAddAttachments) {
              <label for="file">Add a file (up to 25 MB: {{ allowed }})</label>
              <input id="file" type="file" (change)="upload($event)" [disabled]="progress() !== null" />
              @if (progress() !== null) {
                <div class="progress">
                  <progress max="100" [value]="progress()" aria-labelledby="progress-text"></progress>
                  <span id="progress-text" aria-live="polite">Uploading {{ uploading() }}: {{ progress() }}%</span>
                </div>
              }
            }
          </section>
        </div>
      </div>

      <section class="card">
        <h2>History</h2>
        <ol class="timeline">
          @for (h of history(); track h.id) {
            <li>
              <time [attr.datetime]="h.occurredUtc">{{ h.occurredUtc | date: 'yyyy-MM-dd HH:mm' }}</time>
              <strong>{{ h.actorEmail }}</strong> {{ describe(h) }}
              @if (h.comment) { <div class="pre hint">“{{ h.comment }}”</div> }
            </li>
          }
        </ol>
      </section>
    } @else if (error()) {
      <p class="error" role="alert">{{ error() }}</p>
    } @else {
      <p>Loading…</p>
    }
  `,
})
export class CarDetailPage implements OnInit {
  private api = inject(Api);
  private auth = inject(Auth);
  id = input.required<string>();

  transitions = TRANSITIONS;
  allowed = ALLOWED.join(', ');
  car = signal<CarDetail | null>(null);
  history = signal<HistoryEntry[]>([]);
  attachments = signal<AttachmentInfo[]>([]);
  owners = signal<UserSummary[]>([]);
  error = signal('');
  message = signal('');
  busy = signal(false);
  progress = signal<number | null>(null);
  uploading = signal('');

  chosen: TransitionCode | null = null;
  stepText = '';
  newOwner = '';
  reassignComment = '';

  chosenField(): StepField | null {
    return this.chosen ? TRANSITIONS[this.chosen].field ?? null : null;
  }

  ngOnInit() {
    this.load();
    if (this.auth.isApprover()) this.api.users('Car.Owner').subscribe((u) => this.owners.set(u));
  }

  private get carId() { return +this.id(); }

  load() {
    this.api.car(this.carId).subscribe({ next: (c) => this.car.set(c), error: (e) => this.error.set(problemMessage(e)) });
    this.api.history(this.carId).subscribe((h) => this.history.set(h));
    this.api.attachments(this.carId).subscribe((a) => this.attachments.set(a));
  }

  /** Pre-fill the step field with what is saved, so a rejected plan can be revised. */
  prefill() {
    const f = this.chosen ? TRANSITIONS[this.chosen].field : undefined;
    const c = this.car();
    this.stepText = f && f !== 'comment' && c ? ((c as any)[f] ?? '') : '';
  }

  move() {
    const c = this.car();
    if (!c || !this.chosen) return;
    const f = TRANSITIONS[this.chosen].field;
    this.run(this.api.transition(c.id, c.version, this.chosen, f ? { [f]: this.stepText } : {}), `${TRANSITIONS[this.chosen].label}: done.`);
  }

  reassign() {
    const c = this.car();
    if (!c) return;
    this.run(this.api.reassign(c.id, c.version, this.newOwner, this.reassignComment), 'Owner reassigned.');
  }

  private run(call: ReturnType<Api['car']>, done: string) {
    this.busy.set(true);
    this.error.set('');
    this.message.set('');
    call.subscribe({
      next: (c) => {
        this.car.set(c);
        this.chosen = null;
        this.stepText = '';
        this.newOwner = '';
        this.reassignComment = '';
        this.message.set(done);
        this.busy.set(false);
        this.api.history(c.id).subscribe((h) => this.history.set(h));
      },
      error: (e) => {
        this.error.set(problemMessage(e));
        this.busy.set(false);
      },
    });
  }

  upload(event: Event) {
    const inputEl = event.target as HTMLInputElement;
    const file = inputEl.files?.[0];
    inputEl.value = '';
    if (!file) return;
    this.error.set('');
    this.message.set('');

    // Quick checks for speed; the server still decides.
    const ext = file.name.split('.').pop()?.toLowerCase() ?? '';
    if (file.size > MAX_BYTES) return this.error.set(`${file.name}: files must be 25 MB or smaller.`);
    if (!ALLOWED.includes(ext)) return this.error.set(`${file.name}: this file type is not allowed. Allowed: ${this.allowed}.`);

    this.uploading.set(file.name);
    this.progress.set(0);
    this.api.upload(this.carId, file).subscribe({
      next: (e) => {
        if (e.type === HttpEventType.UploadProgress && e.total) this.progress.set(Math.round((100 * e.loaded) / e.total));
        if (e.type === HttpEventType.Response) {
          this.progress.set(null);
          this.message.set(`${file.name} uploaded.`);
          this.load();
        }
      },
      error: (e) => {
        this.progress.set(null);
        this.error.set(`${file.name}: ${problemMessage(e)}`);
      },
    });
  }

  download(a: AttachmentInfo) {
    this.api.download(this.carId, a).subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = a.originalName;
        link.click();
        URL.revokeObjectURL(url);
      },
      error: (e) => this.error.set(problemMessage(e)),
    });
  }

  canRemove(a: AttachmentInfo) {
    const c = this.car();
    const final = c?.status === 'Closed' || c?.status === 'Cancelled';
    return !final && (a.uploadedById === this.auth.user()?.userId || this.auth.isApprover());
  }

  remove(a: AttachmentInfo) {
    if (!confirm(`Remove ${a.originalName}? It stays in the history.`)) return;
    this.api.removeAttachment(this.carId, a.id).subscribe({
      next: () => {
        this.message.set(`${a.originalName} removed.`);
        this.load();
      },
      error: (e) => this.error.set(problemMessage(e)),
    });
  }

  size(bytes: number) {
    return bytes > 1024 * 1024 ? `${(bytes / 1024 / 1024).toFixed(1)} MB` : `${Math.ceil(bytes / 1024)} KB`;
  }

  describe(h: HistoryEntry) {
    const s = (x?: string) => (x ? STATUS_LABEL[x as keyof typeof STATUS_LABEL] ?? x : '');
    switch (h.action) {
      case 'Created': return 'created the CAR as Draft';
      case 'Transition': return `moved it from ${s(h.fromStatus)} to ${s(h.toStatus)}`;
      case 'Reassigned': return 'reassigned the owner';
      case 'FieldChanged': return `changed ${h.field} from “${h.oldValue ?? '—'}” to “${h.newValue ?? '—'}”`;
      case 'AttachmentAdded': return `added file ${h.newValue}`;
      case 'AttachmentRemoved': return `removed file ${h.oldValue}`;
      default: return h.action;
    }
  }
}
