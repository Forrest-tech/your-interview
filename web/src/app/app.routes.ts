import { Routes } from '@angular/router';
import { authGuard, permissionGuard } from './core/auth/auth.guard';
import { ShellComponent } from './layout/shell.component';
import { PublicLayoutComponent } from './layout/public-layout.component';

/**
 * 路由采用"布局父路由 + 懒加载子路由":
 * 布局只初始化一次,切换模块不重建侧边栏;
 * 子模块按需加载,首屏体积小。
 */
export const routes: Routes = [
  {
    path: 'login',
    loadComponent: () =>
      import('./features/auth/login.component').then((m) => m.LoginComponent)
  },
  {
    // ★ ML-FIX-UI(W-UI-5):注册入口 —— 后端 /api/auth/register 早已开放,
    // 前端此前无路由无链接,账号只能经 API/管理员创建。
    path: 'register',
    loadComponent: () =>
      import('./features/auth/register.component').then((m) => m.RegisterComponent)
  },
  {
    // S05:邮箱验证落地页(壳外):读取验证链接的 token,验证并建立会话。
    path: 'verify-email',
    loadComponent: () =>
      import('./features/auth/verify-email.component').then((m) => m.VerifyEmailComponent)
  },
  {
    // S06:忘记密码(壳外,公开):输入邮箱 + Turnstile,回执文案与邮箱是否注册无关。
    path: 'forgot-password',
    loadComponent: () =>
      import('./features/auth/forgot-password.component').then((m) => m.ForgotPasswordComponent)
  },
  {
    // S06:重置密码(壳外,公开):凭邮件链接中的 token 设新密码,成功后回 /login?reset=1。
    path: 'reset-password',
    loadComponent: () =>
      import('./features/auth/reset-password.component').then((m) => m.ResetPasswordComponent)
  },
  {
    // 票241：Logto 授权回调（壳外，与登录页同级；回调页内建会话或回登录页）。
    path: 'auth/logto/callback',
    loadComponent: () =>
      import('./features/auth/logto-callback.component').then((m) => m.LogtoCallbackComponent)
  },
  {
    // 根路径必须在公开布局之前显式重定向:否则 '/' 会落进下面 path:'' 的公开布局(其子路由都不匹配 '/'),
    // 渲染出只有页眉页脚的空白页,登录后回到 '/' 就是一片空白。重定向后由 authGuard 决定去 /dashboard 还是 /login。
    path: '',
    pathMatch: 'full',
    redirectTo: 'dashboard'
  },
  {
    // S26:法律页公开(无需登录),挂在公开布局下;不经 authGuard,已登录用户同样可见。
    path: '',
    component: PublicLayoutComponent,
    children: [
      {
        path: 'terms',
        data: { legalKind: 'terms' },
        loadComponent: () =>
          import('./features/legal/legal.component').then((m) => m.LegalComponent)
      },
      {
        path: 'privacy',
        data: { legalKind: 'privacy' },
        loadComponent: () =>
          import('./features/legal/legal.component').then((m) => m.LegalComponent)
      },
      {
        path: 'copyright',
        data: { legalKind: 'copyright' },
        loadComponent: () =>
          import('./features/legal/legal.component').then((m) => m.LegalComponent)
      }
    ]
  },
  {
    path: '',
    component: ShellComponent,
    canActivate: [authGuard],
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'dashboard' },
      {
        path: 'dashboard',
        loadComponent: () =>
          import('./features/dashboard/dashboard.component').then((m) => m.DashboardComponent)
      },
      {
        path: 'tracker',
        loadComponent: () =>
          import('./features/tracker/tracker.component').then((m) => m.TrackerComponent)
      },
      {
        path: 'playbook',
        loadComponent: () =>
          import('./features/playbook/playbook.component').then((m) => m.PlaybookComponent)
      },
      {
        path: 'playbook/calendar',
        loadComponent: () =>
          import('./features/playbook/playbook-calendar.component').then((m) => m.PlaybookCalendarComponent)
      },
      {
        path: 'playbook/:id',
        loadComponent: () =>
          import('./features/playbook/playbook-detail.component').then((m) => m.PlaybookDetailComponent)
      },
      {
        path: 'tech-stack',
        loadComponent: () =>
          import('./features/techstack/techstack.component').then((m) => m.TechStackComponent)
      },
      {
        path: 'practice',
        loadComponent: () =>
          import('./features/ai-practice/ai-practice.component').then((m) => m.AiPracticeComponent)
      },
      {
        path: 'mock',
        loadComponent: () =>
          import('./features/mock/mock.component').then((m) => m.MockComponent)
      },
      {
        path: 'mock/:id',
        loadComponent: () =>
          import('./features/mock/mock-session.component').then((m) => m.MockSessionComponent)
      },
      {
        path: 'analytics',
        loadComponent: () =>
          import('./features/analytics/analytics.component').then((m) => m.AnalyticsComponent)
      },
      {
        path: 'admin',
        canActivate: [permissionGuard('admin.users.read')],
        loadComponent: () =>
          import('./features/admin/admin.component').then((m) => m.AdminComponent)
      },
      {
        // S09:管理员只读查看用户内容(授权令牌仅在内存中)
        path: 'admin/users/:id/content',
        canActivate: [permissionGuard('admin.content.moderate')],
        loadComponent: () =>
          import('./features/admin/admin-content-viewer.component').then((m) => m.AdminContentViewerComponent)
      },
      {
        // 票 146：GitHub 式设置中心 —— /settings 父路由 + 子路由。
        // 票 244：旧 /settings/ai 拆为 voice / llm 两页；旧 URL 全部重定向，不 404。
        // 票 247：My Account 移出设置中心（profile 为顶级路由）；旧 /settings/profile 重定向到 /profile，不 404。
        path: 'settings',
        loadComponent: () =>
          import('./features/settings/settings-hub.component').then((m) => m.SettingsHubComponent),
        children: [
          { path: '', pathMatch: 'full', redirectTo: 'voice' },
          {
            // 票 244：语音设置页（Azure Speech 凭据 + 语音教程 + 发音评测说明）。
            path: 'voice',
            loadComponent: () =>
              import('./features/settings/voice-setting.component').then((m) => m.VoiceSettingComponent)
          },
          {
            // 票 244：LLM 设置页（LLM 凭据 + 备考数据源）。
            path: 'llm',
            loadComponent: () =>
              import('./features/settings/llm-setting.component').then((m) => m.LlmSettingComponent)
          },
          { path: 'ai', pathMatch: 'full', redirectTo: 'llm' },
          {
            // 票 240：配置邮箱页，与 LLM 配置页平行。
            path: 'mail',
            loadComponent: () =>
              import('./features/settings/mailbox-setting.component').then((m) => m.MailboxSettingComponent)
          }
        ]
      },
      {
        // 票 247：My Account 与 Settings 平级 —— 顶级路由，主布局，无设置左导航。
        path: 'profile',
        loadComponent: () =>
          import('./features/profile/profile.component').then((m) => m.ProfileComponent)
      },
      { path: 'settings/profile', redirectTo: '/profile' },
      { path: 'account/ai-setting', redirectTo: 'settings/llm' },
      {
        path: 'resume',
        loadComponent: () =>
          import('./features/resume/resume.component').then((m) => m.ResumeComponent)
      },
      {
        path: 'forbidden',
        loadComponent: () =>
          import('./features/forbidden/forbidden.component').then((m) => m.ForbiddenComponent)
      }
    ]
  },
  { path: '**', redirectTo: 'dashboard' }
];
