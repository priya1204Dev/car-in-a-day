import { Component, inject, input, OnInit, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Api, CarFields, SEVERITIES, Severity, UserSummary, problemMessage } from '../api';

/** Create a Draft (WF-01) or edit your own Draft (WF-10). The server re-checks everything. */
@Component({
  selector: 'app-car-form',
  imports: [ReactiveFormsModule, RouterLink],
  template: `
    <h1>{{ id() ? 'Edit CAR' : 'New CAR' }}</h1>
    <p class="hint">Only the title is needed to save a Draft. Everything marked * is needed to open it.</p>
    <form class="card" [formGroup]="form" (ngSubmit)="save()">
      <label for="title">Title *</label>
      <input id="title" formControlName="title" maxlength="200" required />

      <label for="description">Description *</label>
      <textarea id="description" formControlName="description" rows="4" maxlength="4000"></textarea>

      <div class="grid">
        <div>
          <label for="source">Source *</label>
          <input id="source" formControlName="source" placeholder="e.g. Internal audit" />
        </div>
        <div>
          <label for="severity">Severity *</label>
          <select id="severity" formControlName="severity">
            @for (s of severities; track s) { <option [value]="s">{{ s }}</option> }
          </select>
        </div>
        <div>
          <label for="plant">Plant *</label>
          <input id="plant" formControlName="plant" />
        </div>
        <div>
          <label for="line">Line</label>
          <input id="line" formControlName="line" />
        </div>
        <div>
          <label for="part">Part number</label>
          <input id="part" formControlName="partNumber" />
        </div>
        <div>
          <label for="due">Due date *</label>
          <input id="due" type="date" formControlName="dueDate" />
        </div>
        <div>
          <label for="owner">Owner *</label>
          <select id="owner" formControlName="ownerId">
            <option value="">Choose…</option>
            @for (u of owners(); track u.id) { <option [value]="u.id">{{ u.email }}</option> }
          </select>
        </div>
        <div>
          <label for="approver">Approver *</label>
          <select id="approver" formControlName="approverId">
            <option value="">Choose…</option>
            @for (u of approvers(); track u.id) { <option [value]="u.id">{{ u.email }}</option> }
          </select>
        </div>
      </div>

      @if (error()) { <p class="error" role="alert">{{ error() }}</p> }
      <div class="actions">
        <button type="submit" [disabled]="busy() || form.invalid">Save draft</button>
        <a [routerLink]="id() ? ['/cars', id()] : ['/cars']">Back</a>
      </div>
    </form>
  `,
})
export class CarFormPage implements OnInit {
  private api = inject(Api);
  private router = inject(Router);
  id = input<string>();

  severities = SEVERITIES;
  owners = signal<UserSummary[]>([]);
  approvers = signal<UserSummary[]>([]);
  error = signal('');
  busy = signal(false);
  private version = 0;

  form = inject(FormBuilder).nonNullable.group({
    title: ['', [Validators.required, Validators.maxLength(200)]],
    description: [''],
    source: [''],
    severity: ['Medium' as Severity],
    plant: ['Acme Rockets Plant 1'],
    line: [''],
    partNumber: [''],
    dueDate: [''],
    ownerId: [''],
    approverId: [''],
  });

  ngOnInit() {
    this.api.users('Car.Owner').subscribe((u) => this.owners.set(u));
    this.api.users('Car.Approver').subscribe((u) => this.approvers.set(u));
    const id = this.id();
    if (id) {
      this.api.car(+id).subscribe({
        next: (c) => {
          this.version = c.version;
          this.form.patchValue({
            title: c.title, description: c.description ?? '', source: c.source ?? '', severity: c.severity,
            plant: c.plant ?? '', line: c.line ?? '', partNumber: c.partNumber ?? '', dueDate: c.dueDate ?? '',
            ownerId: c.ownerId ?? '', approverId: c.approverId ?? '',
          });
        },
        error: (e) => this.error.set(problemMessage(e)),
      });
    }
  }

  save() {
    this.busy.set(true);
    this.error.set('');
    const v = this.form.getRawValue();
    const fields: CarFields = { ...v, dueDate: v.dueDate || null, ownerId: v.ownerId || null, approverId: v.approverId || null };
    const id = this.id();
    const call = id ? this.api.update(+id, this.version, fields) : this.api.create(fields);
    call.subscribe({
      next: (c) => this.router.navigate(['/cars', c.id]),
      error: (e) => {
        this.error.set(problemMessage(e));
        this.busy.set(false);
      },
    });
  }
}
