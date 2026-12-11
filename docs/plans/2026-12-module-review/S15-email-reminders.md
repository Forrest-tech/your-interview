# S15: Email reminders

Priority **P2**. Depends on S05 (email) and S14.

## 1. Goal and decisions implemented
- Keep the existing in-app reminders, sent 1 day and 1 hour before each round (CAL-2, ruling 4A).
- Add an optional email copy. Users can turn it off; it is on by default (recorded as an assumption).
- Fix reminder times, which are currently computed in the server's time zone instead of the user's.

## 2. Current state
- **`RoundReminder` entity** (`src/Services.Interviews/Domain/RoundReminder.cs:30`): UserId, EntryId, RoundId, Kind (DayBefore/HourBefore), RemindAt, Status (Pending/Acknowledged/Cancelled), AcknowledgedAt.
- **`ReminderSchedule`** (`Application/ReminderSchedule.cs`): round start = date + `ScheduledTime`, defaulting to 10:00, interpreted in **server-local time**.
- **`ReminderSync`** (`Application/ReminderSync.cs`): reconciles reminders when rounds are written (`InterviewCommandHandlers.cs:82,107,136,511,755,777`) and when they are read (`ReminderHandlers.cs:28-73`).
- **No delivery job.** There is no hosted service, so delivery is pull-only. The frontend `RoundRemindersService` (`redesign/round/round-reminders.service.ts`) loads once.
- **Preferences.** The user's time zone and language live in Identity (`AppUser.TimeZone` defaults to `America/Toronto`; `PreferredLanguage`). Interviews knows neither the email address nor the time zone.

## 3. Model / DB
- **Interviews migration `S15_RoundTimeZoneAndReminderEmail`:**
  - Add `rounds.TimeZone` (IANA string, nullable). Set by the frontend when a round is saved, from the user profile. Backfill null to the user's time zone at the next sync, falling back to UTC.
  - Add `round_reminders.EmailDispatchedAt` (timestamptz, nullable).
- **Identity migration `S15_ReminderEmailPreference`:** add `users.ReminderEmailEnabled` (bool, default true).

## 4. API / backend
- **Time zone handling.** `ReminderSchedule` converts the local date and time into UTC with `TimeZoneInfo.FindSystemTimeZoneById(round.TimeZone ?? "UTC")`. Re-sync reschedules any changed times.
- **`ReminderDueDispatcher : BackgroundService`** (Interviews). Every minute it:
  1. finds Pending reminders with `RemindAt <= now` and `EmailDispatchedAt IS NULL`;
  2. publishes `RoundReminderDue(UserId, EntryId, RoundId, Kind, StartsAtUtc, TimeZone, Company, Role, Stage, MeetingLink?)`;
  3. sets `EmailDispatchedAt`.

  It also runs `SyncUserAsync` for users whose rounds changed.
- **Identity consumer `RoundReminderDueConsumer`:**
  - Skips the reminder if the user is not Active or `ReminderEmailEnabled=false`.
  - Otherwise enqueues the `round-reminder` email from S05 in the user's language. Start time is shown in the user's time zone, with a deep link to `{PublicBaseUrl}/playbook/{entryId}`.
  - Uses idempotency key `reminder:{reminderId}`, so the event gets an id field.
- **Preference API.** `PUT /api/auth/me` gains `reminderEmailEnabled`. Concurrency uses the existing version field.

## 5. UI
- **Profile** (`features/profile/`): a "Notifications" section with an "Email me before interviews" toggle.
- **Round save.** Saving a round sends `timeZone` from `AuthService` user data.
- **Reminder polling.** `RoundRemindersService` polls `/reminders/due` every 5 minutes while the app is open (today it loads once). The in-app banner stays as it is.
- **i18n.** New keys `profile.notifications.*`.

## 6. Integration
- **New SharedContracts event:** `RoundReminderDue`.
- **Email template:** `round-reminder`, from S05.

## 7. Libraries and assets
None.

## 8. Tests
- **Interviews.Tests:**
  - A round at 10:00 `Asia/Shanghai` produces the correct UTC values for both reminders.
  - A time-zone change reschedules the reminders.
  - The dispatcher publishes exactly once per reminder.
  - Cancelled reminders are never published.
- **Identity.Tests:**
  - The consumer enqueues the email when the preference is on, and doesn't when it's off.
  - The email shows the start time in the user's time zone.
- **Playwright:** toggle the preference in Profile, reload, and check it is persisted. Email delivery itself is covered by backend tests.

## 9. Done when
- [ ] Reminders are computed in the round's time zone.
- [ ] The email copy is sent once per reminder, respects the preference, and shows local time.
- [ ] The Profile toggle works.
- [ ] Tests are green.

## 10. Risks and open items
- **Time zone IDs on Windows.** These are only an issue if containers run on Windows. Linux containers use IANA IDs.

## 11. Deviations recorded at merge (2026-12-11)

Recorded at merge (PR #52, `e96e1b38`, stacked on #42, 2026-12-11).
- Reminders are computed in the round's IANA time zone (`rounds.TimeZone`). An unknown or missing zone falls back to UTC, not server-local time.
- `ReminderDueDispatcher` (every minute) publishes `RoundReminderDue` once per reminder. The email goes through the S05 outbox with idempotency key `reminder:{ReminderId}`.
- The Profile toggle is `reminderEmailEnabled` (default on). The browser walkthrough of the toggle is not done (`evidence/S15-live.md`).
