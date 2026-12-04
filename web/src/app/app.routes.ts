import { Routes } from '@angular/router';
import { authGuard } from './auth';
import { LoginPage } from './pages/login';
import { DashboardPage } from './pages/dashboard';
import { CarListPage } from './pages/car-list';
import { CarFormPage } from './pages/car-form';
import { CarDetailPage } from './pages/car-detail';
import { NotificationsPage } from './pages/notifications';

export const routes: Routes = [
  { path: 'login', component: LoginPage, title: 'Sign in · CAR' },
  { path: '', component: DashboardPage, canActivate: [authGuard], title: 'Dashboard · CAR' },
  { path: 'cars', component: CarListPage, canActivate: [authGuard], title: 'CARs' },
  { path: 'cars/new', component: CarFormPage, canActivate: [authGuard], title: 'New CAR' },
  { path: 'cars/:id/edit', component: CarFormPage, canActivate: [authGuard], title: 'Edit CAR' },
  { path: 'cars/:id', component: CarDetailPage, canActivate: [authGuard], title: 'CAR' },
  { path: 'notifications', component: NotificationsPage, canActivate: [authGuard], title: 'Notifications · CAR' },
  { path: '**', redirectTo: '' },
];
