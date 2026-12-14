import { Component, inject, OnInit, signal, viewChild } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { AuthService } from '../../core/auth/auth.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { AuthApiService } from '../../core/api/auth-api.service';
import { LogtoService } from '../../core/auth/logto.service';
import { TurnstileWidgetComponent } from '../../shared/turnstile/turnstile-widget.component';
import { isBotCheckFailure } from '../../shared/turnstile/turnstile.helpers';
import { ResendVerificationComponent } from './resend-verification.component';
import { LegalLinksComponent } from '../legal/legal-links.component';

/** Google 登录状态(是否配置了凭据)。 */
interface GoogleLoginStatus {
  enabled: boolean;
}

/** S08:从登录 409 的 ProblemDetails 读取到期时间(后端扩展字段 scheduledFor,ISO)。 */
function scheduledForOf(e: unknown): string | null {
  const original = (e as { original?: { error?: { scheduledFor?: unknown } } } | null)?.original;
  const v = original?.error?.scheduledFor;
  return typeof v === 'string' ? v : null;
}

@Component({
  selector: 'app-login',
  standalone: true,
  imports: [
    CommonModule, FormsModule, RouterLink, MatCardModule, MatFormFieldModule,
    MatInputModule, MatButtonModule, MatIconModule, MatProgressBarModule,
    TurnstileWidgetComponent, ResendVerificationComponent, LegalLinksComponent
  ],
  templateUrl: './login.component.html',
  styleUrl: './login.component.scss'
})
export class LoginComponent implements OnInit {
  private readonly auth = inject(AuthService);
  private readonly authApi = inject(AuthApiService);
  private readonly logto = inject(LogtoService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);

  /** 票241：Logto 入口是否展示（环境未启用或关键字段缺失时不展示，旧登录不受影响）。 */
  readonly logtoEnabled = this.logto.isEnabled();

  email = '';
  password = '';
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  /** S05:登录被拒因邮箱未验证(auth.emailNotVerified)时记下该邮箱,页面据此提供重发入口。 */
  readonly unverifiedEmail = signal<string | null>(null);
  /** 中性提示(区别于红色报错):如改密成功后"请重新登录"。 */
  readonly notice = signal<string | null>(null);
  readonly hidePassword = signal(true);
  /**
   * S08:账号处于删除宽限期(auth.pendingDeletion / Google 回程 pendingDeletion 参数)。
   * 记下到期时间(ISO)与邮箱,页面显示"待删除 + 恢复账号"。
   */
  readonly pendingDeletionAt = signal<string | null>(null);
  readonly pendingEmail = signal<string | null>(null);
  /** Google 回程进来的待删除账号只能经 Google 恢复(无密码可用)。 */
  readonly pendingViaGoogle = signal(false);
  readonly restoreBusy = signal(false);
  /** Cloudflare Turnstile 令牌 —— 有效时才允许提交;服务端校验后即失效。 */
  turnstileToken: string | null = null;
  private readonly botCheck = viewChild(TurnstileWidgetComponent);

  /** Google 登录按钮是否展示(后端配置了凭据才展示)。 */
  readonly googleEnabled = signal(false);
  /** Google 回程是否正在建立会话(拉 /me 期间)。 */
  readonly googleBusy = signal(false);

  private returnUrl = '/dashboard';

  ngOnInit(): void {
    // returnUrl:登录后要回的页面(路由守卫跳转时带过来的)
    const q = this.route.snapshot.queryParamMap;
    const r = q.get('returnUrl');
    if (r && r.startsWith('/') && !r.startsWith('//')) this.returnUrl = r;

    // Google 流程失败时后端重定向回来带 googleError
    const gErr = q.get('googleError');
    if (gErr) this.error.set(gErr);

    // S06:重置密码成功后回到登录页(/login?reset=1)
    if (q.get('reset') === '1') this.notice.set(this.t('auth.reset.successToast'));

    // 中性提示(如修改密码成功后被引导回来:"密码已修改,请重新登录")
    const n = q.get('notice');
    if (n) this.notice.set(n);

    // S08:删除申请已提交 → 登出后回到登录页,显示确认与到期日
    const scheduled = q.get('accountDeletionScheduled');
    if (scheduled) {
      this.notice.set(this.t('account.delete.scheduledNotice').replace('{date}', this.formatDate(scheduled)));
    }

    // S08:Google 回程发现账号处于宽限期 → 显示恢复入口(经 Google 重新授权)
    const pendingAt = q.get('pendingDeletion');
    if (pendingAt) {
      this.pendingDeletionAt.set(pendingAt);
      this.pendingViaGoogle.set(q.get('restoreVia') === 'google');
    }

    // Google 回调把 token 放在 URL fragment(#access_token=…)带回来
    this.consumeGoogleHash();

    // 后端配了 Google 凭据才显示按钮(端点匿名可查)
    this.auth.googleLoginStatus().subscribe({
      next: (s) => this.googleEnabled.set(!!(s as GoogleLoginStatus)?.enabled),
      error: () => this.googleEnabled.set(false)
    });
  }

  submit(): void {
    const token = this.turnstileToken;
    if (!this.email || !this.password || !token || this.busy()) return;

    this.busy.set(true);
    this.error.set(null);
    this.unverifiedEmail.set(null);
    const address = this.email.trim();

    this.auth.login(address, this.password, token).subscribe({
      next: () => {
        this.busy.set(false);
        this.router.navigateByUrl(this.returnUrl);
      },
      error: (e: Error & { code?: string }) => {
        this.busy.set(false);
        // 令牌一次性:失败后必须重新过人机验证,防止暴力破解。
        this.resetBotCheck();
        if (e?.code === 'auth.emailNotVerified') {
          this.unverifiedEmail.set(address);
          this.error.set(this.t('auth.verify.notVerified'));
          return;
        }
        if (e?.code === 'auth.pendingDeletion') {
          // S08:宽限期内 → 不报错,显示到期日与恢复入口(密码已验证,可直接恢复)
          this.pendingEmail.set(address);
          this.pendingViaGoogle.set(false);
          this.pendingDeletionAt.set(scheduledForOf(e));
          this.error.set(null);
          return;
        }
        this.error.set(this.friendlyError(e));
      }
    });
  }

  /** S08:用密码恢复待删除账号(宽限期内)。 */
  restoreAccount(): void {
    const email = this.pendingEmail();
    const token = this.turnstileToken;
    if (!email || !this.password || !token || this.restoreBusy()) return;
    this.restoreBusy.set(true);
    this.error.set(null);
    this.auth.restoreAccount(email, this.password, token).subscribe({
      next: () => {
        this.restoreBusy.set(false);
        this.pendingDeletionAt.set(null);
        this.router.navigateByUrl(this.returnUrl);
      },
      error: (e: Error & { code?: string }) => {
        this.restoreBusy.set(false);
        this.resetBotCheck();   // 令牌一次性,失败后重新挑战
        if (e?.code === 'auth.deletionExpired' || e?.code === 'auth.notPendingDeletion') {
          this.pendingDeletionAt.set(null);
        }
        this.error.set(e?.message || this.t('auth.loginFailed'));
      }
    });
  }

  /** S08:Google 账号恢复 —— 重新走一次授权,回程带 restore 标记。 */
  restoreWithGoogle(): void {
    window.location.href = this.authApi.getGoogleRestoreUrl(this.returnUrl);
  }

  /** 把 ISO 时间格式化为本地日期(仅日期部分,展示用)。 */
  formatDate(iso: string): string {
    const d = new Date(iso);
    return Number.isNaN(d.getTime()) ? iso : d.toLocaleDateString();
  }

  /** 清空令牌并让 Turnstile 重新挑战。 */
  private resetBotCheck(): void {
    this.turnstileToken = null;
    this.botCheck()?.reset();
  }

  /**
   * 把后端/网络的原始错误翻译成用户能看懂的话。
   * 之前直接显示 "Cannot POST /api/auth/login" 的 HTML,用户完全看不懂。
   */
  private friendlyError(e: Error): string {
    if (isBotCheckFailure(e)) return this.t('auth.botCheckFailed');
    const msg = (e?.message ?? '').toLowerCase();
    // 后端没起 / 网络不通:fetch 失败或返回 HTML 错误页
    if (!msg || msg.includes('cannot post') || msg.includes('<!doctype') ||
        msg.includes('failed to fetch') || msg.includes('networkerror') ||
        msg.includes('load failed')) {
      return this.t('auth.errServerUnreachable');
    }
    // 401 等:后端故意不区分"邮箱不存在"和"密码错误"(防枚举攻击)
    return e.message || this.t('auth.loginFailed');
  }

  /**
   * 票241：跳 Logto hosted 登录/注册页（Logto 自带人机与邮箱验证，不走本站的人机验证）。
   * returnUrl 带过去，回调页登录成功后回到原页面。
   */
  loginWithLogto(firstScreen: 'sign_in' | 'register'): void {
    void this.logto.beginLogin(firstScreen, this.returnUrl);
  }

  /** 跳到后端 authorize 端点 → 302 到 Google 授权页。 */
  loginWithGoogle(): void {
    if (this.googleBusy()) return;
    window.location.href =
      this.authApi.getGoogleAuthorizeUrl(this.returnUrl);
  }

  /**
   * 解析并消费 Google 回调 fragment:
   *   /login#access_token=…&refresh_token=…&returnUrl=…
   * fragment 不会进服务器日志;消费后立刻从地址栏清掉,
   * 避免刷新/分享链接时把 token 带在 URL 里。
   */
  private consumeGoogleHash(): void {
    const hash = window.location.hash;
    if (!hash || hash.length < 2) return;

    const params = new URLSearchParams(hash.slice(1));
    const access = params.get('access_token');
    const refresh = params.get('refresh_token');

    // 清掉 fragment(先清再异步建会话,防止 token 残留在地址栏)
    history.replaceState(null, '', window.location.pathname + window.location.search);

    if (!access || !refresh) return;   // 不是 Google 回程的 fragment,忽略

    const r = params.get('returnUrl');
    if (r && r.startsWith('/') && !r.startsWith('//')) this.returnUrl = r;

    this.googleBusy.set(true);
    this.auth.completeExternalLogin(access, refresh).subscribe({
      next: (user) => {
        this.googleBusy.set(false);
        if (user) {
          this.router.navigateByUrl(this.returnUrl);
        } else {
          this.error.set(this.t('auth.googleSessionReturnedFail'));
        }
      },
      error: () => {
        this.googleBusy.set(false);
        this.error.set(this.t('auth.googleSessionFail'));
      }
    });
  }
}
