import { Component, input } from '@angular/core';
import { CarStatus, Severity, STATUS_LABEL } from '../api';

/** Status is always written out in text; colour only repeats it (UI-03). */
@Component({
  selector: 'app-status',
  template: `<span class="badge status-{{ status() }}">{{ label() }}</span>`,
})
export class StatusBadge {
  status = input.required<CarStatus>();
  label = () => STATUS_LABEL[this.status()];
}

@Component({
  selector: 'app-severity',
  template: `<span class="badge sev-{{ severity() }}">{{ severity() }}</span>`,
})
export class SeverityBadge {
  severity = input.required<Severity>();
}

@Component({
  selector: 'app-overdue',
  template: `@if (overdue()) {<span class="badge overdue">⚠ Overdue</span>}`,
})
export class OverdueBadge {
  overdue = input.required<boolean>();
}
