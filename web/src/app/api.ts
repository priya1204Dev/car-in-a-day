import { HttpClient, HttpEvent, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export type CarStatus =
  | 'Draft' | 'Open' | 'Containment' | 'RootCauseAnalysis' | 'CorrectiveAction' | 'Verification' | 'Closed' | 'Cancelled';
export type Severity = 'Low' | 'Medium' | 'High' | 'Critical';
export type TransitionCode = 'T1' | 'T2' | 'T3' | 'T4' | 'T5' | 'T6' | 'T7' | 'T8';

export const STATUSES: CarStatus[] = [
  'Draft', 'Open', 'Containment', 'RootCauseAnalysis', 'CorrectiveAction', 'Verification', 'Closed', 'Cancelled',
];
export const SEVERITIES: Severity[] = ['Low', 'Medium', 'High', 'Critical'];

export const STATUS_LABEL: Record<CarStatus, string> = {
  Draft: 'Draft', Open: 'Open', Containment: 'Containment', RootCauseAnalysis: 'Root cause analysis',
  CorrectiveAction: 'Corrective action', Verification: 'Verification', Closed: 'Closed', Cancelled: 'Cancelled',
};

/** What each transition is called on its button, and which field it needs. */
export const TRANSITIONS: Record<TransitionCode, { label: string; field?: StepField; fieldLabel?: string }> = {
  T1: { label: 'Open CAR' },
  T2: { label: 'Start containment' },
  T3: { label: 'Containment done', field: 'containmentAction', fieldLabel: 'Containment action' },
  T4: { label: 'Root cause found', field: 'rootCause', fieldLabel: 'Root cause' },
  T5: { label: 'Send to verification', field: 'correctiveActionPlan', fieldLabel: 'Corrective action plan' },
  T6: { label: 'Close CAR', field: 'verificationNotes', fieldLabel: 'Verification notes' },
  T7: { label: 'Reject', field: 'comment', fieldLabel: 'Reason for rejecting' },
  T8: { label: 'Cancel CAR', field: 'comment', fieldLabel: 'Reason for cancelling' },
};
export type StepField = 'containmentAction' | 'rootCause' | 'correctiveActionPlan' | 'verificationNotes' | 'comment';

export interface LoginResponse { accessToken: string; expiresUtc: string; userId: string; email: string; roles: string[]; }
export interface UserSummary { id: string; email: string; roles: string[]; }

export interface CarListItem {
  id: number; number: string; title: string; severity: Severity; status: CarStatus;
  initiatorId: string; ownerId?: string; ownerEmail?: string; approverId?: string;
  dueDate?: string; isOverdue: boolean; daysUntilDue?: number;
}

export interface CarDetail {
  id: number; number: string; title: string; description?: string; source?: string; severity: Severity;
  plant?: string; line?: string; partNumber?: string; dueDate?: string; status: CarStatus;
  initiatorId: string; initiatorEmail?: string; ownerId?: string; ownerEmail?: string; approverId?: string; approverEmail?: string;
  containmentAction?: string; rootCause?: string; correctiveActionPlan?: string; verificationNotes?: string;
  isOverdue: boolean; version: number; createdUtc: string; updatedUtc: string;
  availableTransitions: TransitionCode[]; canEdit: boolean; canReassign: boolean; canAddAttachments: boolean;
}

export interface CarFields {
  title: string; description?: string | null; source?: string | null; severity: Severity; plant?: string | null;
  line?: string | null; partNumber?: string | null; dueDate?: string | null; ownerId?: string | null; approverId?: string | null;
}

export interface HistoryEntry {
  id: number; occurredUtc: string; actorEmail: string; action: string; fromStatus?: CarStatus; toStatus?: CarStatus;
  field?: string; oldValue?: string; newValue?: string; comment?: string; attachmentId?: string;
}

export interface AttachmentInfo {
  id: string; originalName: string; contentType: string; sizeBytes: number; uploadedById: string; uploadedByEmail: string; uploadedUtc: string;
}

export interface Dashboard { open: number; overdue: number; byStatus: Record<string, number>; bySeverity: Record<string, number>; }

/** Reads the clearest message out of a ProblemDetails error response. */
export function problemMessage(err: any): string {
  const body = err?.error;
  if (body?.title) return body.detail ? `${body.title} ${body.detail}` : body.title;
  // The dev proxy answers 500/502/504 with no ProblemDetails body when the API is not running.
  if (err?.status === 0 || [500, 502, 504].includes(err?.status)) return 'Cannot reach the server. Is the API running?';
  return `Request failed (${err?.status ?? 'unknown'}).`;
}

@Injectable({ providedIn: 'root' })
export class Api {
  private http = inject(HttpClient);

  users(role?: string) {
    return this.http.get<UserSummary[]>('/api/users', { params: role ? { role } : {} });
  }

  cars(filter: { status?: string; severity?: string; overdue?: string }) {
    let params = new HttpParams();
    for (const [k, v] of Object.entries(filter)) if (v) params = params.set(k, v);
    return this.http.get<CarListItem[]>('/api/cars', { params });
  }

  dashboard() { return this.http.get<Dashboard>('/api/dashboard'); }
  car(id: number) { return this.http.get<CarDetail>(`/api/cars/${id}`); }
  create(fields: CarFields) { return this.http.post<CarDetail>('/api/cars', fields); }
  update(id: number, version: number, fields: CarFields) { return this.http.put<CarDetail>(`/api/cars/${id}`, { ...fields, version }); }
  history(id: number) { return this.http.get<HistoryEntry[]>(`/api/cars/${id}/history`); }

  transition(id: number, version: number, transition: TransitionCode, fields: Partial<Record<StepField, string>>) {
    return this.http.post<CarDetail>(`/api/cars/${id}/transitions`, { transition, version, ...fields });
  }

  reassign(id: number, version: number, ownerId: string, comment?: string) {
    return this.http.post<CarDetail>(`/api/cars/${id}/reassign`, { version, ownerId, comment });
  }

  attachments(id: number) { return this.http.get<AttachmentInfo[]>(`/api/cars/${id}/attachments`); }

  upload(id: number, file: File): Observable<HttpEvent<AttachmentInfo>> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<AttachmentInfo>(`/api/cars/${id}/attachments`, form, { reportProgress: true, observe: 'events' });
  }

  /** Downloads go through HttpClient so the bearer token is sent; the API never accepts a token in the URL. */
  download(id: number, att: AttachmentInfo) {
    return this.http.get(`/api/cars/${id}/attachments/${att.id}`, { responseType: 'blob' });
  }

  removeAttachment(id: number, attId: string) { return this.http.delete(`/api/cars/${id}/attachments/${attId}`); }
}
