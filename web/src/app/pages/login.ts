import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { problemMessage } from '../api';
import { Auth } from '../auth';

@Component({
  selector: 'app-login',
  imports: [ReactiveFormsModule],
  template: `
    <section class="card narrow">
      <h1>Sign in</h1>
      <form [formGroup]="form" (ngSubmit)="submit()">
        <label for="user">User name or email</label>
        <input id="user" formControlName="userName" autocomplete="username" required />

        <label for="password">Password</label>
        <input id="password" type="password" formControlName="password" autocomplete="current-password" required />

        @if (error()) {
          <p class="error" role="alert">{{ error() }}</p>
        }
        <button type="submit" [disabled]="busy() || form.invalid">Sign in</button>
      </form>
      <p class="hint">Accounts are created by an administrator with the car-admin tool.</p>
    </section>
  `,
})
export class LoginPage {
  private auth = inject(Auth);
  private router = inject(Router);
  form = inject(FormBuilder).nonNullable.group({
    userName: ['', Validators.required],
    password: ['', Validators.required],
  });
  error = signal('');
  busy = signal(false);

  submit() {
    this.busy.set(true);
    this.error.set('');
    const { userName, password } = this.form.getRawValue();
    this.auth.login(userName, password).subscribe({
      next: () => this.router.navigate(['/']),
      error: (e) => {
        this.error.set(problemMessage(e));
        this.busy.set(false);
      },
    });
  }
}
