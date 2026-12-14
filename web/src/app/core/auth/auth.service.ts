import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { Observable, tap, map, catchError, throwError, of, shareReplay, finalize } from 'rxjs';
import { ApiClient } from '../api/api-client';
import { AuthApiService, RegistrationAccepted } from '../api/auth-api.service';
import { I18nService, Lang } from '../i18n/i18n.service';
import { AuthResult, AuthUser, Tokens } from '../models/api.models';
import { LogtoService } from './logto.service';

const TOKEN_KEY = 'yi.accessToken';
const REFRESH_KEY = 'yi.refreshToken';
const USER_KEY = 'yi.user';
/**
 * 票241 会话发行方标记：'logto' = 当前会话走 Logto（刷新必须走 Logto token 端点，
 * 绝不能拿 Logto refresh token 去调旧 /api/auth/refresh —— 旧 Identity 查不到它，
 * 只会报错并把用户踢回登录页）；'legacy' = 旧 Identity 会话。缺失时按 legacy 处理
 * （历史会话没有这个标记，本来就是旧会话）。
 */
const ISSUER_KEY = 'yi.tokenIssuer';

/**
 * 认证状态。
 *
 * 用 signal 而不是 BehaviorSubject:
 *   模板里直接读 auth.user() 就能响应式更新,少一层 async pipe 和订阅管理。
 *
 * 令牌存 localStorage:
 *   这是可接受的取舍 —— 本平台是单用户自用工具,不是面向公众的银行系统。
 *   若要更严格,应改为 httpOnly cookie + 后端 CSRF 防护(需要后端配合改发 cookie)。
 *   这里的选择已写进 README 的安全说明,不藏着。
 */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly api = inject(ApiClient);
  private readonly authApi = inject(AuthApiService);
  private readonly router = inject(Router);
  private readonly i18n = inject(I18nService);
  private readonly logto = inject(LogtoService);

  private readonly _user = signal<AuthUser | null>(readUser());
  readonly user = this._user.asReadonly();
  readonly isAuthenticated = computed(() => this._user() !== null);
  readonly displayName = computed(() => this._user()?.displayName ?? '');

  /**
   * ⚠️ 正在飞的刷新请求(共享给所有并发调用者)。
   *
   * 为什么必须是共享的:后端对刷新令牌有「复用检测」—— 同一个 refresh token
   * 若被使用第二次,后端会判定为令牌泄露,**撤销该用户全部令牌**并强制重新登录。
   * 而前端是单页应用,页面加载时可能有多个请求同时拿到 401(素材、录音、评分
   * 各自发请求)。如果每个 401 都各发一次 /api/auth/refresh,第二发就会踩中复用
   * 检测 —— 表现为「用着用着突然被弹回登录页」,而且是永久性登出。
   *
   * 所以:同一时刻只允许一个刷新在飞,其余调用者复用它。
   *
   * 另外用 shareReplay(1) 让刷新结果可以被多个订阅者拿到;finalize 保证
   * 请求结束后清空引用,下次 401 能重新发起。
   */
  private refreshInFlight$: Observable<Tokens> | null = null;

  /** 权限判断 —— 与后端 perm: 策略同源(后端 claim 里的 perm 数组)。 */
  can(permission: string): boolean {
    const u = this._user();
    if (!u) return false;
    return u.permissions?.includes(permission) ?? false;
  }

  canAny(...permissions: string[]): boolean {
    return permissions.some((p) => this.can(p));
  }

  hasRole(role: string): boolean {
    return this._user()?.roles?.includes(role) ?? false;
  }

  /** turnstileToken 由登录页 Turnstile 组件签发;后端服务端校验,缺失/无效回 400 auth.botCheckFailed。 */
  login(email: string, password: string, turnstileToken: string): Observable<AuthResult> {
    return this.api.post<AuthResult>('/api/auth/login', { email, password, turnstileToken }).pipe(
      tap((r) => this.persist(r)),
      catchError((e) => throwError(() => e))
    );
  }

  /** S08:宽限期内恢复账号。成功即签发会话(与登录同款落库)。 */
  restoreAccount(email: string, password: string, turnstileToken: string): Observable<AuthResult> {
    return this.authApi.restoreAccount(email, password, turnstileToken).pipe(
      tap((r) => this.persist(r)),
      catchError((e) => throwError(() => e))
    );
  }

  /**
   * Google 登录收尾(M2.1):后端回调把 token 放在 URL fragment 里带回,
   * 这里落库并拉取 /me 建立会话。失败(令牌无效)会清掉残留并返回 null。
   */
  completeExternalLogin(accessToken: string, refreshToken: string): Observable<AuthUser | null> {
    localStorage.setItem(TOKEN_KEY, accessToken);
    localStorage.setItem(REFRESH_KEY, refreshToken);
    localStorage.setItem(ISSUER_KEY, 'legacy');
    return this.restoreSession();
  }

  /**
   * 票241 Logto 登录收尾：与 completeExternalLogin 同款落库，但会话建立走
   * /api/auth/logto/me —— 旧 /api/auth/me 查本地 users 表，Logto-only 用户
   * 在旧表里没有行，会 404，绝不能复用 restoreSession()。
   * 返回 null = 会话没建成（调用方据此显示错误）；permissions 为空数组 =
   * 待审批账号（门已翻译 NameIdentifier 所以 /me 是 200 不是 401），调用方
   * 据此显示待审批提示、清会话、绝不进 Dashboard（见 logto-callback 组件）。
   */
  completeLogtoLogin(accessToken: string, refreshToken: string): Observable<AuthUser | null> {
    localStorage.setItem(TOKEN_KEY, accessToken);
    localStorage.setItem(REFRESH_KEY, refreshToken);
    localStorage.setItem(ISSUER_KEY, 'logto');
    return this.api.get<AuthUser>('/api/auth/logto/me').pipe(
      tap((u) => this.applyProfile(u)),
      catchError(() => {
        this.clear();
        return of(null);
      })
    );
  }

  /** Google 登录是否可用(后端配置了 OAuth 凭据)。匿名端点。 */
  googleLoginStatus(): Observable<{ enabled: boolean }> {
    return this.api.get<{ enabled: boolean }>('/api/auth/google/status');
  }

  /**
   * 用服务端返回的最新资料覆盖本地缓存(M2.2)。
   * 个人中心保存、/me 刷新都走这里 —— 顶栏名字/头像跟着 signal 立即更新,
   * 不需要重新登录。preferredLanguage 非法值(脏数据)时不动当前语言。
   */
  applyProfile(u: AuthUser): void {
    this._user.set(u);
    localStorage.setItem(USER_KEY, JSON.stringify(u));
    this.applyLanguage(u);
  }

  /**
   * 保存资料/偏好到账号(PUT /api/auth/me),成功后同步本地缓存。
   * 语义与后端对齐:不传的字段沿用当前值;avatarUrl 传 null = 保留,
   * 传空串 = 清除(这是后端区分"不改"与"清空"的唯一方式)。
   */
  saveProfile(patch: {
    displayName?: string;
    avatarUrl?: string | null;
    preferredLanguage?: string;
    timeZone?: string;
    reminderEmailEnabled?: boolean;
  }): Observable<AuthUser> {
    const u = this._user();
    if (!u) return throwError(() => new Error('尚未登录'));
    const body = {
      displayName: patch.displayName ?? u.displayName,
      avatarUrl: patch.avatarUrl !== undefined ? patch.avatarUrl : (u.avatarUrl ?? null),
      preferredLanguage: patch.preferredLanguage ?? u.preferredLanguage ?? null,
      timeZone: patch.timeZone ?? u.timeZone ?? null,
      reminderEmailEnabled: patch.reminderEmailEnabled ?? null, // S15:null = 保持
      version: u.version ?? null // 票101:读时 xmin 回传,过期后端 409
    };
    return this.api.put<AuthUser>('/api/auth/me', body).pipe(tap((nu) => this.applyProfile(nu)));
  }

  /** 账号里保存的界面语言若有效则全站切换(登录/刷新会话时调用)。 */
  private applyLanguage(u: AuthUser): void {
    const l = u.preferredLanguage;
    if (l === 'zh' || l === 'en' || l === 'fr') this.i18n.setLang(l as Lang);
  }

  /**
   * 票241 已废弃（灰度期服务端直接 410）：注册统一走 Logto hosted 注册页
   * （register 路由在 logto.enabled 时重定向到 Logto sign-up），本方法只在
   * 双轨关闭（logto.enabled=false）的旧环境里仍被注册页调用；灰度期开始后
   * 不要再从任何新入口调用它，调用只会拿到 410。
   */
  /**
   * S05:注册只建号并发验证邮件,后端回 202 回执、不签发令牌 —— 因此这里不落会话。
   * 用户须点击邮件链接(/verify-email)后才会被登录。Turnstile 令牌先于一切校验。
   */
  register(email: string, displayName: string, password: string, turnstileToken: string, preferredLanguage?: string): Observable<RegistrationAccepted> {
    return this.api.post<RegistrationAccepted>('/api/auth/register', {
      email, displayName, password, turnstileToken, preferredLanguage
    });
  }

  /**
   * 本地登出 —— 清状态 + 跳登录页,**不发后端请求**。
   *
   * 为什么不像以前那样再调 /api/auth/logout:
   *   那个方法接收的是「当前 refresh token」。在**刷新失败**这条路径上,
   *   令牌要么已过期、要么已被轮转消费掉 —— 拿它去调 logout 会命中后端的
   *   复用检测,导致后端把该用户全部令牌一起撤销。结果是用户只是想重新登录,
   *   却被后端判为「令牌泄露」,下次登录后又被踢。这就是之前反复
   *   「点 AI practice 就弹回登录」的根因之一。
   *
   * 主动登出(用户点「退出」)走 logout() —— 那里主动撤销令牌是正确且有意义的。
   */
  clearSession(): void {
    this.clear();
  }

  /** 用户主动退出 —— 撤销后端令牌后本地登出。 */
  logout(): void {
    const token = this.refreshToken();
    // 先通知后端撤销刷新令牌 —— 失败也不影响本地登出(用户要的是立刻退出)
    // 只在确实有令牌时才发,避免发一个空 refreshToken 造成后端无谓处理。
    if (token) {
      this.api.post('/api/auth/logout', { refreshToken: token })
        .pipe(catchError(() => of(null)))
        .subscribe();
    }

    // ⚠️ 只清一次。以前这里 clear() 被调用两次(一次在 subscribe 回调里,
    //    一次在方法体末尾),虽然 removeItem 幂等不出错,但读起来像是两码事,
    //    更重要的是会触发两次 navigate(['/login'])。
    this.clear();
  }

  /** 会话恢复:刷新页面后用已有令牌拉一次 /me,顺便验证令牌还有效。 */
  restoreSession(): Observable<AuthUser | null> {
    if (!this.accessToken()) {
      // 没有令牌 —— 可能是全新的访客(停在登录页是正常的)。
      // 本地若有残留的 user 对象(令牌被删但 user 没删干净),一并清掉,
      // 否则 authGuard 会以为已登录而放行,又变成"进去才被踢"。
      if (this._user()) this.clear();
      return of(null);
    }

    return this.api.get<AuthUser>('/api/auth/me').pipe(
      tap((u) => this.applyProfile(u)),
      catchError(() => {
        // /me 失败(令牌过期且刷新也救不回来)才清会话。
        this.clear();
        return of(null);
      })
    );
  }

  /**
   * 刷新访问令牌 —— 并发安全。
   *
   * 关键:同一时刻只有一个请求真正打到后端,其余调用者复用同一个 Observable。
   * 这直接避免了后端「刷新令牌复用检测」被误触发(详见 refreshInFlight$ 注释)。
   */
  refresh(): Observable<Tokens> {
    if (this.refreshInFlight$) return this.refreshInFlight$;

    const refreshToken = this.refreshToken();
    if (!refreshToken) {
      // 没有刷新令牌 —— 不可能刷新成功,直接给出错误,不发无意义的空请求。
      return throwError(() => new Error('缺少刷新令牌'));
    }

    // 票241 双轨刷新：Logto 会话的 refresh token 只能向 Logto token 端点刷新
    // （旧 Identity 的刷新存储里没有它）；旧会话走老路。失败时两路都一样：
    // 拦截器 catch → clearSession() → 回登录页（收敛后旧刷新 410 也走这条路）。
    if (localStorage.getItem(ISSUER_KEY) === 'logto') {
      this.refreshInFlight$ = new Observable<Tokens>((sub) => {
        this.logto.refreshLogto(refreshToken).then(
          (r) => {
            const tokens: Tokens = {
              accessToken: r.access_token,
              // Logto 未轮转出新 refresh token 时沿用旧的（不清空，否则下次无法刷新）。
              refreshToken: r.refresh_token ?? refreshToken,
              expiresIn: r.expires_in
            };
            localStorage.setItem(TOKEN_KEY, tokens.accessToken);
            localStorage.setItem(REFRESH_KEY, tokens.refreshToken);
            sub.next(tokens);
            sub.complete();
          },
          (e) => sub.error(e)
        );
      }).pipe(
        shareReplay({ bufferSize: 1, refCount: false }),
        finalize(() => {
          this.refreshInFlight$ = null;
        })
      );
      return this.refreshInFlight$;
    }

    this.refreshInFlight$ = this.api.post<{ tokens: Tokens }>('/api/auth/refresh', {
      refreshToken
    }).pipe(
      // 后端返回 { tokens: {...} },这里用 map 拆出 tokens 而不是 as 强转 ——
      // 强转只是骗过编译器,调用方拿到的仍是包装对象,刷新后取 accessToken 会 undefined。
      map((r) => {
        localStorage.setItem(TOKEN_KEY, r.tokens.accessToken);
        localStorage.setItem(REFRESH_KEY, r.tokens.refreshToken);
        return r.tokens;
      }),
      shareReplay({ bufferSize: 1, refCount: false }),
      // finalize 无论成功失败都清空,保证下一次 401 能重新发起刷新。
      finalize(() => {
        this.refreshInFlight$ = null;
      })
    );

    return this.refreshInFlight$;
  }

  accessToken(): string | null {
    return localStorage.getItem(TOKEN_KEY);
  }

  refreshToken(): string | null {
    return localStorage.getItem(REFRESH_KEY);
  }

  private persist(r: AuthResult): void {
    localStorage.setItem(TOKEN_KEY, r.tokens.accessToken);
    localStorage.setItem(REFRESH_KEY, r.tokens.refreshToken);
    localStorage.setItem(ISSUER_KEY, 'legacy');
    localStorage.setItem(USER_KEY, JSON.stringify(r.profile));
    this._user.set(r.profile);
    // 登录即采用账号里保存的语言偏好(个人中心"记住"的效果)
    this.applyLanguage(r.profile);
  }

  private clear(): void {
    localStorage.removeItem(TOKEN_KEY);
    localStorage.removeItem(REFRESH_KEY);
    localStorage.removeItem(ISSUER_KEY);
    localStorage.removeItem(USER_KEY);
    this._user.set(null);
    // 已经在登录页就不必再 navigate —— 否则登录页自身初始化时的会话恢复失败
    // 会产生一次多余跳转(丢掉 returnUrl 查询参数,用户重新登录后回不到原页面)。
    if (!this.router.url.startsWith('/login')) {
      this.router.navigate(['/login'], {
        queryParams: { returnUrl: this.router.url }
      });
    }
  }
}

function readUser(): AuthUser | null {
  try {
    const raw = localStorage.getItem(USER_KEY);
    return raw ? (JSON.parse(raw) as AuthUser) : null;
  } catch {
    return null;
  }
}
