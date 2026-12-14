import { Component, inject, signal, viewChild } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { AuthApiService } from '../../core/api/auth-api.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { TurnstileWidgetComponent } from '../../shared/turnstile/turnstile-widget.component';
import { isBotCheckFailure } from '../../shared/turnstile/turnstile.helpers';
import { LegalLinksComponent } from '../legal/legal-links.component';

/**
 * S06:/forgot-password 公开页(壳外)。
 * 输入邮箱 + Turnstile → POST /api/auth/forgot-password。
 * 无论邮箱是否注册,成功回执文案完全一致(不泄露账号是否存在)。
 */
@Component({
  selector: 'app-forgot-password',
  standalone: true,
  imports: [
    CommonModule, FormsModule, RouterLink, MatFormFieldModule, MatInputModule,
    MatButtonModule, MatIconModule, MatProgressBarModule, TurnstileWidgetComponent, LegalLinksComponent
  ],
  templateUrl: './forgot-password.component.html',
  styleUrl: './forgot-password.component.scss'
})
export class ForgotPasswordComponent {
  private readonly authApi = inject(AuthApiService);
  private readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);

  email = '';
  /** Cloudflare Turnstile 令牌 —— 有效时才允许提交;服务端校验后即失效。 */
  turnstileToken: string | null = null;
  private readonly botCheck = viewChild(TurnstileWidgetComponent);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  /** 提交成功后显示统一回执(与邮箱是否存在无关)。 */
  readonly sent = signal(false);

  submit(): void {
    const token = this.turnstileToken;
    if (!this.email || !token || this.busy()) return;

    this.busy.set(true);
    this.error.set(null);
    this.authApi.forgotPassword(this.email.trim(), token).subscribe({
      next: () => {
        this.busy.set(false);
        this.sent.set(true);
      },
      error: (e: Error) => {
        this.busy.set(false);
        // 令牌一次性:失败后必须重新过人机验证。
        this.turnstileToken = null;
        this.botCheck()?.reset();
        this.error.set(this.friendlyError(e));
      }
    });
  }

  private friendlyError(e: Error): string {
    if (isBotCheckFailure(e)) return this.t('auth.botCheckFailed');
    return this.t('auth.forgot.errGeneric');
  }
}
