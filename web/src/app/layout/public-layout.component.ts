import { Component, inject } from '@angular/core';
import { RouterLink, RouterOutlet } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatMenuModule } from '@angular/material/menu';
import { MatTooltipModule } from '@angular/material/tooltip';
import { I18nService, Lang } from '../core/i18n/i18n.service';
import { LegalLinksComponent } from '../features/legal/legal-links.component';

/**
 * S26:公开布局(无需登录)。只承载法律页:品牌、语言切换、页脚。
 * 不挂 authGuard;已登录用户访问同样的页面,不做跳转。
 */
@Component({
  selector: 'app-public-layout',
  standalone: true,
  imports: [RouterOutlet, RouterLink, MatButtonModule, MatIconModule, MatMenuModule, MatTooltipModule, LegalLinksComponent],
  templateUrl: './public-layout.component.html',
  styleUrl: './public-layout.component.scss'
})
export class PublicLayoutComponent {
  readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);

  switchLang(code: Lang): void {
    this.i18n.setLang(code);
  }
}
