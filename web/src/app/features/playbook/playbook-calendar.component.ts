import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { InterviewsApiService } from '../../core/api/interviews-api.service';
import { AuthService } from '../../core/auth/auth.service';
import { todayInTimeZone } from './redesign/v2.helpers';
import { RoundRemindersService } from './redesign/round/round-reminders.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { weekDayHeaders } from '../../core/i18n/localized-messages.helpers';
import { dueBanners, dueReminderIdsForRound } from './redesign/round/reminders.helpers';
import { UpcomingRound } from '../../core/models/api.models';
import {
  calendarDateKey,
  calendarGridRange,
  calendarMonthKey,
  calendarOutcomeKey,
  startOfCalendarMonth
} from './playbook-calendar.helpers';

/** 格内一条轮次:原始数据 + 结果标签键(无则不显示)。 */
interface CalRound {
  round: UpcomingRound;
  outcomeKey: string | null;
}

interface CalDay {
  date: Date;
  inMonth: boolean;
  isToday: boolean;
  isPast: boolean;
  rounds: CalRound[];
}

/**
 * R08 日历月视图(S14 按月加载):
 * 进入或翻到哪个月,就用范围端点取该月 42 格网格内的轮次(含过去),按月缓存。
 * 无日期轮次另列侧栏(不再被静默丢弃)。点击轮次跳条目详情 rounds tab。
 */
@Component({
  selector: 'app-playbook-calendar',
  standalone: true,
  imports: [CommonModule, RouterLink, MatCardModule, MatIconModule, MatButtonModule, MatTooltipModule],
  templateUrl: './playbook-calendar.component.html',
  styleUrl: './playbook-calendar.component.scss'
})
export class PlaybookCalendarComponent implements OnInit {
  private readonly interviewsApi = inject(InterviewsApiService);
  private readonly remindersSvc = inject(RoundRemindersService);
  private readonly i18n = inject(I18nService);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);

  /** CONF-CAL-2:已到期未确认的提醒(横幅数据源,与轮次卡共用同一份状态)。
      ★ ML-FIX-UI(W-UI-10):横幅按轮去重(每轮一条,最早到期),不再出现
      同一场面试两条完全相同的横幅。 */
  readonly dueList = computed(() => dueBanners(this.remindersSvc.reminders()));

  readonly t = (key: string) => this.i18n.t(key);

  /** 当前显示月份的第一天。 */
  readonly viewMonth = signal<Date>(startOfCalendarMonth(new Date()));

  /** 按月缓存:yyyy-MM → 该月网格范围内的轮次。 */
  readonly monthRounds = signal<Map<string, UpcomingRound[]>>(new Map());

  /** 无日期轮次(侧栏)。 */
  readonly undated = signal<UpcomingRound[]>([]);

  /** 当前月加载失败时为 true,展示重试(不影响侧栏)。 */
  readonly loadFailed = signal(false);

  /** 无日期列表加载失败时为 true(仅侧栏显示失败文案)。 */
  readonly undatedFailed = signal(false);

  /** 当前月尚未返回时为 true(切换月份即刻进入加载态)。 */
  readonly loading = computed(() =>
    !this.loadFailed() && !this.monthRounds().has(calendarMonthKey(this.viewMonth())));

  /** 去重后的全部已加载轮次(按 roundId),按本地日期分组。 */
  private readonly roundsByDate = computed(() => {
    const seen = new Set<string>();
    const map = new Map<string, UpcomingRound[]>();
    for (const list of this.monthRounds().values()) {
      for (const r of list) {
        if (!r.scheduledDate || seen.has(r.roundId)) continue;
        seen.add(r.roundId);
        const key = r.scheduledDate.slice(0, 10);
        const bucket = map.get(key) ?? [];
        bucket.push(r);
        map.set(key, bucket);
      }
    }
    return map;
  });

  /** 42 格日历(6 周 × 7 天),周一起始。 */
  readonly weeks = computed<CalDay[][]>(() => {
    const month = this.viewMonth();
    const byDate = this.roundsByDate();
    // 与 Playbook 同口径:「今天」按账号时区,而不是浏览器时区
    const todayKey = todayInTimeZone(this.auth.user()?.timeZone ?? 'America/Toronto');
    const { start } = calendarGridRange(month);

    const days: CalDay[] = [];
    for (let i = 0; i < 42; i++) {
      const d = new Date(start.getFullYear(), start.getMonth(), start.getDate() + i);
      const key = calendarDateKey(d);
      days.push({
        date: d,
        inMonth: d.getMonth() === month.getMonth(),
        isToday: key === todayKey,
        isPast: key < todayKey,
        rounds: (byDate.get(key) ?? []).map(round => ({
          round,
          outcomeKey: calendarOutcomeKey(round, todayKey)
        }))
      });
    }
    const weeks: CalDay[][] = [];
    for (let w = 0; w < 6; w++) weeks.push(days.slice(w * 7, w * 7 + 7));
    return weeks;
  });

  /** 当前月内的轮次数(空月提示用)。 */
  readonly monthCount = computed(() => {
    const month = calendarMonthKey(this.viewMonth());
    return (this.monthRounds().get(month) ?? []).filter(r => (r.scheduledDate ?? '').startsWith(month)).length;
  });

  /* 票 118 / F-8:月题写月份名(October 2026 / 2026年10月),不再是 2026 / 10 的数字拼接;
     语言随界面语言(Intl 长月份名)。 */
  readonly monthLabel = computed(() => {
    const d = this.viewMonth();
    const locale = { zh: 'zh-CN', fr: 'fr-FR', en: 'en-US' }[this.i18n.lang()] ?? 'en-US';
    return new Intl.DateTimeFormat(locale, { month: 'long', year: 'numeric' }).format(d);
  });

  /** A10(票35):星期头按界面语言取(zh 与改前逐字一致)。 */
  readonly weekHeaders = computed(() => weekDayHeaders(this.i18n.lang()));

  ngOnInit(): void {
    this.loadMonth(this.viewMonth());
    this.loadUndated();
    this.remindersSvc.ensureLoaded();
  }

  /** CONF-CAL-2:确认一条到期提醒,横幅即时消失。
      ★ ML-FIX-UI(W-UI-10):横幅已按轮去重,确认时须 ack 该轮全部到期行,
      否则被折叠的另一条(DayBefore/HourBefore 之另一)下次又冒出来。 */
  ackReminder(id: string): void {
    const row = this.dueList().find(r => r.id === id)
      ?? this.remindersSvc.reminders().find(r => r.id === id);
    if (!row) return;
    for (const rid of dueReminderIdsForRound(this.remindersSvc.reminders(), row.roundId)) {
      this.remindersSvc.ack(rid);
    }
  }

  /** 拉取某月网格范围内的轮次;已缓存则不再请求。 */
  loadMonth(month: Date): void {
    const key = calendarMonthKey(month);
    if (this.monthRounds().has(key)) return;
    const { from, to } = calendarGridRange(month);
    this.interviewsApi.getRoundsInRange(from, to).subscribe({
      next: (list) => {
        this.loadFailed.set(false);
        this.monthRounds.update(m => new Map(m).set(key, list ?? []));
      },
      error: () => this.loadFailed.set(true)
    });
  }

  loadUndated(): void {
    this.interviewsApi.getUndatedRounds().subscribe({
      next: (list) => {
        this.undatedFailed.set(false);
        this.undated.set(list ?? []);
      },
      error: () => this.undatedFailed.set(true)
    });
  }

  /** 加载失败后的重试:清掉当前月缓存与失败态,重新拉取。 */
  retry(): void {
    const key = calendarMonthKey(this.viewMonth());
    this.monthRounds.update(m => {
      const next = new Map(m);
      next.delete(key);
      return next;
    });
    this.loadFailed.set(false);
    this.loadMonth(this.viewMonth());
    this.loadUndated();
  }

  prevMonth(): void {
    const d = new Date(this.viewMonth());
    d.setMonth(d.getMonth() - 1);
    this.setMonth(startOfCalendarMonth(d));
  }

  nextMonth(): void {
    const d = new Date(this.viewMonth());
    d.setMonth(d.getMonth() + 1);
    this.setMonth(startOfCalendarMonth(d));
  }

  goToday(): void {
    this.setMonth(startOfCalendarMonth(new Date()));
  }

  private setMonth(month: Date): void {
    this.viewMonth.set(month);
    this.loadMonth(month);
  }

  goRound(r: UpcomingRound): void {
    this.router.navigate(['/playbook', r.entryId], { queryParams: { tab: 'rounds' } });
  }
}
