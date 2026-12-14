import {
  AfterViewInit, Component, ElementRef, NgZone, OnDestroy, inject, output, signal, viewChild
} from '@angular/core';
import { AuthApiService } from '../../core/api/auth-api.service';
import { I18nService } from '../../core/i18n/i18n.service';
import {
  TURNSTILE_API_SRC, TURNSTILE_TOKEN_TTL_MS, buildTurnstileRenderOptions, TurnstileRenderOptions
} from './turnstile.helpers';

/** Turnstile 脚本全局对象(只声明本组件用到的部分)。 */
interface TurnstileApi {
  render(el: HTMLElement, options: TurnstileRenderOptions): string;
  reset(widgetId?: string): void;
  remove(widgetId?: string): void;
}

function turnstileApi(): TurnstileApi | undefined {
  return (window as unknown as { turnstile?: TurnstileApi }).turnstile;
}

/** 脚本只加载一次;失败后允许下次重试。 */
let scriptPromise: Promise<void> | null = null;
function loadTurnstileScript(): Promise<void> {
  if (turnstileApi()) return Promise.resolve();
  scriptPromise ??= new Promise<void>((resolve, reject) => {
    const s = document.createElement('script');
    s.src = TURNSTILE_API_SRC;
    s.async = true;
    s.defer = true;
    s.onload = () => resolve();
    s.onerror = () => {
      scriptPromise = null;
      reject(new Error('turnstile script failed to load'));
    };
    document.head.appendChild(s);
  });
  return scriptPromise;
}

/**
 * Cloudflare Turnstile 人机验证控件。
 *
 * - 站点密钥由后端 GET /api/auth/client-config 下发(环境变量),不写死在前端。
 * - 通过 (token) 输出令牌;令牌为 null 表示尚无有效令牌(未完成 / 已过期 / 出错)。
 * - 令牌只能用一次:父组件提交失败后调用 reset() 重新挑战。
 * - 令牌 300 秒后自动清空并重置控件。
 */
@Component({
  selector: 'app-turnstile-widget',
  standalone: true,
  template: `
    <div #container class="ts-container" [attr.aria-label]="t('auth.botCheckLabel')"></div>
    @if (loadError()) {
      <p class="ts-error" role="alert">{{ t('auth.botCheckUnavailable') }}</p>
    }
  `,
  styles: [`
    .ts-container { min-height: 65px; display: flex; justify-content: center; }
    .ts-error { color: #b3261e; font-size: 13px; margin: 6px 0 0; text-align: center; }
  `]
})
export class TurnstileWidgetComponent implements AfterViewInit, OnDestroy {
  private readonly authApi = inject(AuthApiService);
  private readonly i18n = inject(I18nService);
  private readonly zone = inject(NgZone);
  private readonly container = viewChild.required<ElementRef<HTMLElement>>('container');

  t = (key: string): string => this.i18n.t(key);

  /** 当前有效令牌;null = 无令牌。 */
  readonly token = output<string | null>();
  readonly loadError = signal(false);

  private widgetId: string | null = null;
  private expiryTimer: ReturnType<typeof setTimeout> | null = null;
  private destroyed = false;

  ngAfterViewInit(): void {
    this.authApi.getClientConfig().subscribe({
      next: (cfg) => void this.init(cfg.turnstileSiteKey),
      error: () => this.loadError.set(true)
    });
  }

  /** 父组件在提交失败后调用:令牌已被服务端消费,必须重新挑战。 */
  reset(): void {
    const api = turnstileApi();
    if (this.widgetId !== null && api) api.reset(this.widgetId);
    this.clearToken();
  }

  ngOnDestroy(): void {
    this.destroyed = true;
    this.cancelExpiry();
    const api = turnstileApi();
    if (this.widgetId !== null && api) api.remove(this.widgetId);
    this.widgetId = null;
  }

  private async init(siteKey: string): Promise<void> {
    if (!siteKey) {
      this.loadError.set(true);
      return;
    }
    try {
      await loadTurnstileScript();
    } catch {
      this.loadError.set(true);
      return;
    }
    const api = turnstileApi();
    if (this.destroyed || !api) {
      if (!api) this.loadError.set(true);
      return;
    }
    this.widgetId = api.render(this.container().nativeElement, buildTurnstileRenderOptions(siteKey, {
      onToken: (tok) => this.zone.run(() => this.setToken(tok)),
      onExpired: () => this.zone.run(() => this.clearToken()),
      onError: (code) => this.zone.run(() => {
        console.warn('[turnstile] error-callback', code);
        this.clearToken();
        this.loadError.set(true);
      })
    }));
  }

  private setToken(tok: string): void {
    this.loadError.set(false);
    this.cancelExpiry();
    this.expiryTimer = setTimeout(() => this.zone.run(() => this.expire()), TURNSTILE_TOKEN_TTL_MS);
    this.token.emit(tok);
  }

  private expire(): void {
    this.expiryTimer = null;
    const api = turnstileApi();
    if (this.widgetId !== null && api) api.reset(this.widgetId);
    this.clearToken();
  }

  private clearToken(): void {
    this.cancelExpiry();
    this.token.emit(null);
  }

  private cancelExpiry(): void {
    if (this.expiryTimer !== null) {
      clearTimeout(this.expiryTimer);
      this.expiryTimer = null;
    }
  }
}
