import { Component, computed, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { I18nService } from '../../core/i18n/i18n.service';
import { toSignal } from '@angular/core/rxjs-interop';
import { map } from 'rxjs';
import { LEGAL_CONTENT, LegalKind } from './legal-content';

/**
 * 法律页(条款 / 隐私 / 版权)。S26:挂在公开布局下(无需登录),对已登录用户同样可见。
 * 文案源与草稿标记见 legal-content.ts(待法律审阅,不是经审定的法律文件)。
 * 种类由路由 data.legalKind 决定。
 */
@Component({
  selector: 'app-legal',
  standalone: true,
  imports: [CommonModule, RouterLink, MatIconModule],
  templateUrl: './legal.component.html',
  styleUrl: './legal.component.scss'
})
export class LegalComponent {
  private readonly route = inject(ActivatedRoute);
  private readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);

  /** 当前文档类型,由路由 data 决定。 */
  readonly kind = toSignal(
    this.route.data.pipe(map((d) => (d['legalKind'] ?? 'terms') as LegalKind)),
    { initialValue: 'terms' as LegalKind }
  );

  /** 当前语言的文档(缺语言时回落中文)。 */
  readonly doc = computed(() => {
    const perLang = LEGAL_CONTENT[this.kind()];
    return perLang[this.i18n.lang()] ?? perLang.zh;
  });
}
