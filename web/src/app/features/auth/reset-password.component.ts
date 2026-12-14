import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { AuthApiService } from '../../core/api/auth-api.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { extractVerificationToken } from './verify-email.helpers';
import { isPasswordPolicyMet, passwordRuleStatus, resetErrorKind } from './password-reset.helpers';

type ResetState = 'form' | 'missing' | 'expired' | 'invalid';
import { LegalLinksComponent } from '../legal/legal-links.component';

/**
 * S06:/reset-password 公开页(壳外)。
 * 读取链接中的 token(与验证链接同一取值口径,见 extractVerificationToken)→
 * POST /api/auth/reset-password。成功后回登录页并提示;地址栏中的 token 立即移除。
 * 规则提示与后端 PasswordPolicy 一致。
 */
@Component({
  selector: 'app-reset-password',
  standalone: true,
  imports: [
    CommonModule, FormsModule, RouterLink, MatFormFieldModule, MatInputModule,
    MatButtonModule, MatIconModule, MatProgressBarModule, LegalLinksComponent
  ],
  templateUrl: './reset-password.component.html',
  styleUrl: './reset-password.component.scss'
})
export class ResetPasswordComponent implements OnInit {
  private readonly authApi = inject(AuthApiService);
  private readonly i18n = inject(I18nService);
  private readonly router = inject(Router);
  t = (key: string): string => this.i18n.t(key);

  private token: string | null = null;
  readonly state = signal<ResetState>('form');
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly hidePassword = signal(true);

  // 必须是 signal:computed 只会追踪 signal 依赖。若用普通字段,首次渲染(密码为空)后
  // 派生值被永久缓存,提交按钮将始终禁用(票 S06 E2E 失败的根因)。
  readonly password = signal('');
  readonly confirm = signal('');

  readonly rules = computed(() => passwordRuleStatus(this.password()));
  readonly policyMet = computed(() => isPasswordPolicyMet(this.password()));
  readonly mismatch = computed(() => this.confirm().length > 0 && this.confirm() !== this.password());
  readonly canSubmit = computed(() =>
    this.state() === 'form' && this.policyMet() && this.password() === this.confirm() && !this.busy());

  ngOnInit(): void {
    this.token = extractVerificationToken(this.router.url);
    // 不论结果如何,先把 token 从地址栏移除(不留在历史记录与分享链接里)
    history.replaceState(null, '', '/reset-password');
    if (!this.token) this.state.set('missing');
  }

  submit(): void {
    if (!this.canSubmit() || !this.token) return;
    this.busy.set(true);
    this.error.set(null);
    this.authApi.resetPassword(this.token, this.password()).subscribe({
      next: () => {
        this.busy.set(false);
        this.token = null;
        void this.router.navigate(['/login'], { queryParams: { reset: '1' } });
      },
      error: (e: { status?: number }) => {
        this.busy.set(false);
        const kind = resetErrorKind(e?.status);
        if (kind === 'expired') this.state.set('expired');
        else if (kind === 'invalid') this.state.set('invalid');
        else this.error.set(this.t('auth.reset.errGeneric'));
      }
    });
  }
}
