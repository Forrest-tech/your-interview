import { Component, DestroyRef, inject, input, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { AuthApiService } from '../../core/api/auth-api.service';
import { I18nService } from '../../core/i18n/i18n.service';

/**
 * S05:重发验证邮件按钮(注册回执页、登录提示、验证失败页共用)。
 * 发送成功后进入 60 秒冷却,冷却期内按钮禁用并显示剩余秒数。
 * 后端对任何邮箱都回 202,因此这里统一显示"若该邮箱有待验证账号,已重新发送",不泄露账号是否存在。
 */
@Component({
  selector: 'app-resend-verification',
  standalone: true,
  imports: [CommonModule, MatButtonModule, MatIconModule],
  template: `
    <div class="resend">
      <button mat-stroked-button type="button" class="resend-btn"
              [disabled]="busy() || cooldown() > 0 || !email()"
              (click)="resend()">
        @if (cooldown() > 0) {
          {{ tf('auth.verify.resendWait', { n: cooldown() }) }}
        } @else {
          {{ t('auth.verify.resend') }}
        }
      </button>
      @if (sent()) {
        <p class="resend-note" role="status">{{ t('auth.verify.resent') }}</p>
      }
      @if (failed()) {
        <p class="resend-err" role="alert">{{ t('auth.verify.resendFailed') }}</p>
      }
    </div>
  `,
  styles: [`
    .resend { display: flex; flex-direction: column; gap: 8px; align-items: flex-start; }
    .resend-btn { min-width: 220px; }
    .resend-note { margin: 0; color: #15803d; font-size: 13px; }
    .resend-err { margin: 0; color: #b91c1c; font-size: 13px; }
  `]
})
export class ResendVerificationComponent {
  private readonly authApi = inject(AuthApiService);
  private readonly i18n = inject(I18nService);
  private readonly destroyRef = inject(DestroyRef);

  /** 要重发到的邮箱(由父组件给出)。为空时按钮禁用。 */
  readonly email = input.required<string>();

  readonly busy = signal(false);
  readonly cooldown = signal(0);
  readonly sent = signal(false);
  readonly failed = signal(false);

  private timer: ReturnType<typeof setInterval> | null = null;

  /** 冷却秒数(与后端每小时限额互补,防止连点)。 */
  static readonly COOLDOWN_SECONDS = 60;

  t = (key: string): string => this.i18n.t(key);
  tf = (key: string, params: Record<string, string | number>): string => this.i18n.tf(key, params);

  constructor() {
    this.destroyRef.onDestroy(() => this.stopTimer());
  }

  resend(): void {
    const address = this.email()?.trim();
    if (!address || this.busy() || this.cooldown() > 0) return;

    this.busy.set(true);
    this.failed.set(false);
    this.authApi.resendVerification(address).subscribe({
      next: () => {
        this.busy.set(false);
        this.sent.set(true);
        this.startCooldown();
      },
      error: () => {
        this.busy.set(false);
        this.failed.set(true);
      }
    });
  }

  private startCooldown(): void {
    this.stopTimer();
    this.cooldown.set(ResendVerificationComponent.COOLDOWN_SECONDS);
    this.timer = setInterval(() => {
      const next = this.cooldown() - 1;
      this.cooldown.set(Math.max(0, next));
      if (next <= 0) this.stopTimer();
    }, 1000);
  }

  private stopTimer(): void {
    if (this.timer !== null) {
      clearInterval(this.timer);
      this.timer = null;
    }
  }
}
