import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { AuthApiService } from '../../core/api/auth-api.service';
import { AuthService } from '../../core/auth/auth.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { ResendVerificationComponent } from './resend-verification.component';
import { extractVerificationToken } from './verify-email.helpers';
import { LegalLinksComponent } from '../legal/legal-links.component';

type VerifyState = 'verifying' | 'expired' | 'invalid' | 'missing';

/**
 * S05:/verify-email 公开页(壳外)。
 * 读取链接里的 token → POST /api/auth/verify-email → 成功则建立会话并进入仪表盘。
 * 过期(410)与无效/已用(400)各自给出提示,并提供输入邮箱后重发新邮件的入口。
 * 验证成功或失败后立即把 token 从地址栏去掉,避免留在历史记录里。
 */
@Component({
  selector: 'app-verify-email',
  standalone: true,
  imports: [
    CommonModule, FormsModule, RouterLink, MatFormFieldModule, MatInputModule,
    MatIconModule, MatProgressBarModule, ResendVerificationComponent, LegalLinksComponent
  ],
  templateUrl: './verify-email.component.html',
  styleUrl: './verify-email.component.scss'
})
export class VerifyEmailComponent implements OnInit {
  private readonly authApi = inject(AuthApiService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);

  readonly state = signal<VerifyState>('verifying');
  /** 失败状态下用于重发的邮箱(用户自行输入;链接里不带邮箱)。 */
  resendEmail = '';

  ngOnInit(): void {
    const token = extractVerificationToken(this.router.url);
    // 不论结果如何,先把 token 从地址栏移除(不留在历史记录与分享链接里)
    history.replaceState(null, '', '/verify-email');

    if (!token) {
      this.state.set('missing');
      return;
    }

    this.authApi.verifyEmail(token).subscribe({
      next: (result) => {
        this.auth.completeExternalLogin(result.tokens.accessToken, result.tokens.refreshToken).subscribe({
          next: (user) => {
            if (user) this.router.navigateByUrl('/dashboard');
            else this.state.set('invalid');
          },
          error: () => this.state.set('invalid')
        });
      },
      error: (e: { status?: number }) => {
        this.state.set(e?.status === 410 ? 'expired' : 'invalid');
      }
    });
  }
}
