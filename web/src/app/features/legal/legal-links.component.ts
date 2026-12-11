import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { I18nService } from '../../core/i18n/i18n.service';

/**
 * S26:条款 / 隐私 / 版权三个链接。登录、注册、邮箱验证、公开布局页脚共用。
 */
@Component({
  selector: 'app-legal-links',
  standalone: true,
  imports: [RouterLink],
  template: `
    <nav class="legal-links" aria-label="legal">
      <a routerLink="/terms">{{ t('shell.terms') }}</a>
      <span class="dot" aria-hidden="true">|</span>
      <a routerLink="/privacy">{{ t('shell.privacy') }}</a>
      <span class="dot" aria-hidden="true">|</span>
      <a routerLink="/copyright">{{ t('shell.copyright') }}</a>
    </nav>
  `,
  styles: [`
    .legal-links {
      display: flex; flex-wrap: wrap; justify-content: center; gap: 6px;
      font-size: 12px; color: #64748b;
    }
    .legal-links a { color: #2563eb; text-decoration: none; }
    .legal-links a:hover { text-decoration: underline; }
    .dot { color: #94a3b8; }
  `]
})
export class LegalLinksComponent {
  private readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);
}
