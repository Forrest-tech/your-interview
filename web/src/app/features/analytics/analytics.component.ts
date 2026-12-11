import {
  AfterViewInit, Component, ElementRef, NgZone, OnDestroy, OnInit,
  computed, inject, signal, viewChild
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { RouterLink } from '@angular/router';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatChipsModule } from '@angular/material/chips';
import { MatTooltipModule } from '@angular/material/tooltip';
import * as echarts from 'echarts';
import { catchError, of } from 'rxjs';
import { AnalyticsApiService } from '../../core/api/analytics-api.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { AbilityTrend, Dashboard, Funnel, RadarSource } from '../../core/models/api.models';
import { formatPercent, conversionPercent } from '../../core/models/funnel.helpers';
import { weakestRadarBySource } from '../../core/models/radar.helpers';
import { dimensionLabel, localizeInsight } from '../../core/i18n/localized-messages.helpers';

/** 漏斗阶段的颜色档:越靠后越"贵",用同一色系由浅到深表示推进。 */
const FUNNEL_COLORS = ['#bfdbfe', '#60a5fa', '#60a5fa', '#2563eb', '#2563eb'];

/** S21:能力来源的固定顺序与雷达叠加色(与 analytics.source.* 键一一对应)。 */
export const ABILITY_SOURCE_KEYS = ['interview', 'mock', 'practice', 'knowledge'] as const;
const SOURCE_COLORS: Record<string, string> = {
  interview: '#2563eb',
  mock: '#d97706',
  practice: '#7c3aed',
  knowledge: '#0d9488'
};

/**
 * 数据分析页。
 *
 * 为什么用 ECharts 画雷达而不是 CSS:
 * 六边形雷达用 CSS 要拿 clip-path + 固定顶点坐标硬算,轴标签定位更难;
 * echarts 一行配置就能出,且能给出 tooltip。
 * 其余图形(漏斗、熟练度)用纯 CSS 条形 —— 它们本质是"一排宽度不同的条",
 * 再引第二套图表库属于杀鸡用牛刀。
 */
@Component({
  selector: 'app-analytics',
  standalone: true,
  imports: [
    CommonModule, RouterLink, MatCardModule, MatIconModule, MatButtonModule,
    MatProgressBarModule, MatChipsModule, MatTooltipModule
  ],
  templateUrl: './analytics.component.html',
  styleUrl: './analytics.component.scss'
})
export class AnalyticsComponent implements OnInit, AfterViewInit, OnDestroy {
  private readonly analyticsApi = inject(AnalyticsApiService);
  /** ★ 2026-09-23:页面 tooltip 接入全站语言设置。 */
  private readonly i18n = inject(I18nService);
  t = (key: string): string => this.i18n.t(key);
  tn = (key: string, n: string | number | null | undefined): string => this.i18n.tn(key, n);

  private readonly zone = inject(NgZone);

  readonly loading = signal(true);
  readonly error = signal<string | null>(null);

  readonly dashboard = signal<Dashboard | null>(null);
  readonly trend = signal<AbilityTrend | null>(null);

  /** 雷达容器:用 viewChild 而不是 @ViewChildren,Angular 17 的 signal query 更贴合 signal 风格。 */
  private readonly radarHost = viewChild<ElementRef<HTMLDivElement>>('radarHost');

  private chart: echarts.ECharts | null = null;

  /**
   * ResizeObserver 比 window.resize 更准:侧边栏折叠时 window 尺寸不变,
   * 但容器宽度变了,监听 window 会导致图表被拉伸变形。
   */
  private resizeObserver: ResizeObserver | null = null;

  // FUN-07(票35):后端 insight 只回 {code, params, severity},文案在此本地化
  readonly insightRaw = computed(() => this.dashboard()?.insight ?? null);
  readonly insight = computed(() => {
    const raw = this.insightRaw();
    if (!raw) return null;
    const text = localizeInsight(raw, this.i18n.lang(),
      (k) => this.i18n.t(k), (k, p) => this.i18n.tf(k, p));
    return text ? { ...text, severity: raw.severity } : null;
  });

  /** B3 口径维度名(与 Dashboard 共用纯函数):缺键仅 zh 回退 nameZh。 */
  dimLabelOf(dimension: string, nameZh?: string): string {
    return dimensionLabel(dimension, nameZh, this.i18n.lang(), (k) => this.i18n.t(k));
  }

  /** S21:按来源分开的雷达(后端固定返回四个来源,维度恒为六轴,无数据的轴 hasData=false)。 */
  readonly radarSources = computed<RadarSource[]>(() => this.dashboard()?.radar?.sources ?? []);

  /** 雷达叠加:当前勾选的来源(默认勾选有数据的来源)。 */
  readonly selectedSources = signal<string[]>([]);

  /** 趋势所用来源(下拉框);null = 后端无数据。 */
  readonly trendSource = signal<string | null>(null);

  /** 四个来源的芯片:是否有数据、是否勾选。 */
  readonly sourceChips = computed(() => {
    const sources = this.radarSources();
    const selected = this.selectedSources();
    return ABILITY_SOURCE_KEYS.map((key) => {
      const src = sources.find((x) => x.source === key);
      return {
        key,
        label: this.t(`analytics.source.${key}`),
        hasData: !!src && src.points.some((p) => p.hasData ?? p.current != null),
        selected: selected.includes(key),
        color: SOURCE_COLORS[key]
      };
    });
  });

  /** 是否有任何来源有数据;全无 → 雷达空态。 */
  readonly hasAnyRadarData = computed(() => this.sourceChips().some((c) => c.hasData));

  /** 勾选中且有数据的来源的 "no data" 维度清单(雷达上的缺口说明)。 */
  readonly noDataRows = computed(() => {
    const sources = this.radarSources();
    return this.selectedSources().flatMap((key) => {
      const src = sources.find((x) => x.source === key);
      if (!src) return [];
      const missing = src.points.filter((p) => !(p.hasData ?? p.current != null));
      if (missing.length === 0) return [];
      return [{
        source: key,
        label: this.t(`analytics.source.${key}`),
        dims: missing.map((p) => this.dimLabelOf(p.dimension, p.nameZh))
      }];
    });
  });

  /**
   * S22:漏斗数据来自 /api/analytics/funnel(曾到达 / 当前 / 转化率),不再从日快照推算。
   * 三列口径分开标注:reached 曾到达(只增不减)、current 当前在阶段(时点值)、
   * conversion 相对上一阶段"曾到达"的比例(分母 0 → 破折号,不是 0)。
   */
  readonly funnelData = signal<Funnel | null>(null);

  readonly funnelRows = computed(() => {
    const f = this.funnelData();
    if (!f || f.stages.length === 0) return [];
    const maxReached = Math.max(...f.stages.map((x) => x.reached), 1);
    return f.stages.map((x, i) => {
      const prev = i > 0 ? f.stages[i - 1].reached : null;
      return {
        stage: x.stage,
        reached: x.reached,
        current: x.current,
        // 转化率在前端按同一公式复算(与后端 conversionFromPrevious 一致),分母 0 → null
        conversion: prev === null ? null : conversionPercent(x.reached, prev),
        barPct: Math.round((x.reached / maxReached) * 100)
      };
    });
  });

  /** 空态:没有任何曾到达与当前计数。 */
  readonly funnelEmpty = computed(() =>
    this.funnelRows().every((r) => r.reached === 0 && (r.current ?? 0) === 0));

  readonly funnelCurrentUnavailable = computed(() => this.funnelData()?.currentAvailable === false);

  readonly formatPercent = formatPercent;

  /** 熟练度分布:以 total 为分母算百分比,条形宽度才有可比性。 */
  readonly masteryRows = computed(() => {
    const rows = this.dashboard()?.mastery ?? [];
    return rows.map((m) => {
      const total = m.total > 0 ? m.total : 1;
      return {
        topic: m.topic,
        total: m.total,
        mastered: m.mastered,
        masteredPct: Math.round((m.mastered / total) * 100),
        familiarPct: Math.round((m.fresh / total) * 100),
        learningPct: Math.round((m.learning / total) * 100)
      };
    }).sort((a, b) => b.total - a.total);
  });

  /** REQ-08:是否有 scored 数据——无数据时弱项区走 an.noRadar 空态,不列 Top 3、不渲染 Best。 */
  readonly hasScoredData = computed(() => weakestRadarBySource(this.radarSources()).source !== null);

  /** S21:最弱项取真实面试优先,无则模拟;source 用于副标题。 */
  readonly weakestPick = computed(() => weakestRadarBySource(this.radarSources()));
  readonly weakest = computed(() => this.weakestPick().points);
  readonly weakestSubtitleKey = computed(() => {
    const src = this.weakestPick().source;
    return src ? `analytics.weakFrom.${src}` : null;
  });

  /** 趋势只做粗粒度摘要 —— 先把"在变好还是变差"说清楚,曲线细节留给图表。 */
  readonly trendSummary = computed(() => {
    const t = this.trend();
    if (!t || !t.series || t.series.length === 0) return null;

    return t.series.map((ser) => {
      // points 后端已按日期升序给出;仍然不假设顺序,显式排序更稳
      const pts = [...(ser.points ?? [])].sort((a, b) => a.date.localeCompare(b.date));
      const first = pts.length > 0 ? pts[0].value : 0;
      const last = pts.length > 0 ? pts[pts.length - 1].value : 0;
      return {
        dimension: ser.dimension,
        nameZh: ser.nameZh,
        name: this.dimLabelOf(ser.dimension, ser.nameZh),
        delta: Math.round((last - first) * 10) / 10,
        from: first,
        to: last
      };
    }).sort((a, b) => a.delta - b.delta);
  });

  ngOnInit(): void {
    this.load();
  }

  ngAfterViewInit(): void {
    // 首帧时容器可能还没尺寸,交给 load 完成后再画
    this.tryRenderChart();
  }

  ngOnDestroy(): void {
    // 必须显式销毁:echarts 实例持有 canvas 与全局事件,不 dispose 会在反复进出页面时泄漏
    this.resizeObserver?.disconnect();
    this.resizeObserver = null;
    this.chart?.dispose();
    this.chart = null;
  }

  load(): void {
    this.loading.set(true);
    this.error.set(null);

    let pending = 3;
    const done = () => {
      if (--pending === 0) {
        this.loading.set(false);
        this.tryRenderChart();
      }
    };

    this.analyticsApi.getDashboard().subscribe({
      next: (d) => {
        this.dashboard.set(d);
        // 默认勾选有数据的来源(S21);全无数据则不勾选任何来源
        const withData = (d.radar?.sources ?? [])
          .filter((src) => src.points.some((p) => p.hasData ?? p.current != null))
          .map((src) => src.source);
        this.selectedSources.set(withData);
        done();
      },
      error: (e: Error) => { this.error.set(e.message); done(); }
    });

    // S22:漏斗失败时降级为空(区块走空态),不拖累整页
    this.analyticsApi.getFunnel()
      .pipe(catchError(() => of<Funnel | null>(null)))
      .subscribe((f) => {
        this.funnelData.set(f);
        done();
      });

    // 趋势接口为正式端点(FUN-08/票36:后端基于 AbilitySnapshots 按天聚合);
    // 请求失败时降级为空 series,让区块走本地化空态(an.trendEmpty),不让整页报错
    this.analyticsApi.getAbilityTrend()
      .pipe(catchError(() => of<AbilityTrend>({ days: 30, source: null, series: [] })))
      .subscribe((t) => {
        this.trend.set(t);
        this.trendSource.set(t.source ?? null);
        done();
      });
  }

  /** S21:切换雷达叠加的来源(芯片),重绘 overlay。 */
  toggleSource(key: string): void {
    this.selectedSources.update((cur) =>
      cur.includes(key) ? cur.filter((k) => k !== key) : [...cur, key]);
    this.tryRenderChart();
  }

  /** S21:趋势来源下拉切换,重新拉取该来源的趋势。 */
  setTrendSource(key: string): void {
    this.trendSource.set(key);
    this.analyticsApi.getAbilityTrend(30, key)
      .pipe(catchError(() => of<AbilityTrend>({ days: 30, source: key, series: [] })))
      .subscribe((t) => this.trend.set(t));
  }

  // ------------------------------ 图表 ------------------------------

  private tryRenderChart(): void {
    const host = this.radarHost()?.nativeElement;
    if (!host) return;

    if (!this.hasAnyRadarData()) {
      // 没有任何来源有数据就不建实例,否则会渲染出一个空骨架让人以为加载失败
      this.chart?.dispose();
      this.chart = null;
      return;
    }

    // echarts 的 init 与 resize 都在 Angular 之外触发重绘,放进 runOutsideAngular 避免
    // 每帧都触发变更检测(图层多的页面会明显卡)。
    this.zone.runOutsideAngular(() => {
      if (!this.chart) {
        this.chart = echarts.init(host, undefined, { renderer: 'canvas' });
      }
      this.chart.setOption(this.buildOption(), true);

      if (!this.resizeObserver) {
        this.resizeObserver = new ResizeObserver(() => this.chart?.resize());
        this.resizeObserver.observe(host);
      }
      this.chart.resize();
    });
  }

  /**
   * S21:每个勾选来源一条雷达 overlay。无数据的维度值为 null → ECharts 留缺口,
   * tooltip 与下方清单标注 "no data",绝不画成 0。
   */
  private buildOption(): echarts.EChartsOption {
    const sources = this.radarSources();
    const dimKeys = (sources[0]?.points ?? []).map((p) => p.dimension);
    const dims = (sources[0]?.points ?? []).map((p) => this.dimLabelOf(p.dimension, p.nameZh));
    const noData = this.t('analytics.noData');
    const chosen = sources.filter((src) => this.selectedSources().includes(src.source));
    const names = chosen.map((src) => this.t(`analytics.source.${src.source}`));
    // ECharts 雷达的 null 顶点会画到圆心(等同 0),无法画缺口;因此在轴名上标注"无数据",
    // 避免用户把圆心的点误读为 0。
    const dimHasData = dimKeys.map((k) => chosen.some((src) => {
      const p = src.points.find((q) => q.dimension === k);
      return !!p && (p.hasData ?? p.current != null);
    }));

    return {
      tooltip: {
        trigger: 'item',
        formatter: (p: { name: string; value: (number | null)[] }) =>
          [p.name, ...dims.map((d, i) => `${d}: ${p.value[i] ?? noData}`)].join('<br/>')
      },
      legend: {
        bottom: 0,
        itemWidth: 10,
        itemHeight: 10,
        textStyle: { fontSize: 12, color: '#475569' },
        data: names
      },
      radar: {
        indicator: dims.map((name, i) => ({
          name: dimHasData[i] ? name : `${name} · ${noData}`,
          max: 100
        })),
        radius: '62%',
        center: ['50%', '46%'],
        splitNumber: 4,
        axisName: { color: '#475569', fontSize: 12 },
        splitLine: { lineStyle: { color: 'rgba(15, 23, 42, 0.09)' } },
        splitArea: { areaStyle: { color: ['rgba(37, 99, 235, 0.02)', 'rgba(37, 99, 235, 0.05)'] } },
        axisLine: { lineStyle: { color: 'rgba(15, 23, 42, 0.12)' } }
      },
      series: chosen.map((src, idx) => {
        const color = SOURCE_COLORS[src.source] ?? '#64748b';
        const byDim = new Map(src.points.map((p) => [p.dimension, p]));
        return {
          type: 'radar',
          name: names[idx],
          symbolSize: 5,
          // 系列级颜色:图例图标取系列色,与多边形颜色一致(否则图例回落到 ECharts 默认调色板)
          itemStyle: { color },
          lineStyle: { width: 2, color },
          data: [
            {
              name: names[idx],
              value: dimKeys.map((k) => {
                const p = byDim.get(k);
                return p && (p.hasData ?? p.current != null) ? p.current : null;
              }),
              lineStyle: { width: 2, color },
              itemStyle: { color },
              areaStyle: { color: `${color}1f` }
            }
          ]
        };
      })
    } as echarts.EChartsOption;
  }

  // ------------------------------ 展示辅助 ------------------------------

  scoreClass(score: number): string {
    if (score >= 75) return 'good';
    if (score >= 55) return 'mid';
    return 'bad';
  }

  statusLabel(s: string): string {
    const keyMap: Record<string, string> = {
      Saved: 'status.Saved', Applied: 'status.Applied', Screen: 'status.Screen',
      Interview: 'status.Interview', Offer: 'status.Offer', Rejected: 'status.Rejected',
      Paused: 'status.Paused', Withdrawn: 'status.Withdrawn'
    };
    const key = keyMap[s];
    return key ? this.t(key) : s;
  }

  funnelColor(i: number): string {
    return FUNNEL_COLORS[i % FUNNEL_COLORS.length];
  }
}
