import { Injectable, OnDestroy, computed, inject, signal } from '@angular/core';
import { AuthService } from '../../../../core/auth/auth.service';
import { InterviewsApiService } from '../../../../core/api/interviews-api.service';
import { RoundReminderDto } from '../../../../core/models/api.models';
import { REMINDER_POLL_MS, dueReminders, shouldPollReminders, withoutReminder } from './reminders.helpers';

/**
 * CONF-CAL-2 提醒的共享状态(日历页 + 条目详情的各轮次卡共用一份)。
 * 首次进入消费页面时拉取,之后每 5 分钟轮询(标签页隐藏时跳过);
 * ack 后本地摘除;拉取失败不毒化 loaded 标记,下次进入页面重试。
 * 提醒是后端派生数据:排期变更后 refresh() 重新对账读取即可自愈。
 * 请求携带账号时区,后端据此回填未记录时区的轮次。
 */
@Injectable({ providedIn: 'root' })
export class RoundRemindersService implements OnDestroy {
  private readonly api = inject(InterviewsApiService);
  private readonly auth = inject(AuthService);

  readonly reminders = signal<RoundReminderDto[]>([]);
  readonly due = computed(() => dueReminders(this.reminders()));
  private loaded = false;
  private started = false;
  private pollTimer: ReturnType<typeof setInterval> | null = null;

  /** 首次进入任一消费页面时拉一次并启动轮询;之后复用缓存。 */
  ensureLoaded(): void {
    if (!this.started) {
      this.started = true;
      this.pollTimer = setInterval(() => this.poll(), REMINDER_POLL_MS);
    }
    if (this.loaded) return;
    this.loaded = true;
    this.refresh();
  }

  refresh(): void {
    this.api.getReminders(this.auth.user()?.timeZone).subscribe({
      next: list => this.reminders.set(list ?? []),
      error: () => { this.loaded = false; }
    });
  }

  /** 轮询:仅在已开始使用提醒且页面可见时对账。 */
  private poll(): void {
    const visibility = typeof document !== 'undefined' ? document.visibilityState : undefined;
    if (!shouldPollReminders(visibility)) return;
    this.refresh();
  }

  /** 确认一条提醒:成功后本地摘除(横幅/日历条即时消失);失败保持原状。 */
  ack(id: string): void {
    this.api.acknowledgeReminder(id).subscribe({
      next: () => this.reminders.update(list => withoutReminder(list, id)),
      error: () => { /* 保持原状,下次 refresh 自愈 */ }
    });
  }

  ngOnDestroy(): void {
    if (this.pollTimer !== null) clearInterval(this.pollTimer);
    this.pollTimer = null;
  }
}
