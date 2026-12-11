# S12: Round state and source labels

Priority **P1**. Depends on S10.

## 1. Goal and decisions implemented
- **Past rounds with no outcome:** show "Awaiting result" with one-click Passed / Rejected / Pending buttons. The choice flows to Tracker through `InterviewOutcomeRecorded`.
- **Undated rounds:** show "Date TBD" with a set-date action.
- **Labels:** drop the empty " · {date}" tail.
- **Locked layout stays as it is:** the horizontal timeline and the round card.

## 2. Current state
- **Timeline** (`web/src/app/features/playbook/playbook-detail.component.html:218-245`): shows `scheduledDate ?? 'Date TBD'`. Past rounds get no special treatment.
- **Ordering and numbering** (`redesign/v2.helpers.ts:229-262`): `sortRoundsByDate`, and the display number is the position in that sort.
- **"Next step"** (`v2.helpers.ts:340-370`): skips Pending rounds dated in the past.
- **Default selected round:** set at `v2.helpers.ts:384-390`.
- **Round card** (`redesign/round/round-card.component.ts`): the outcome `<select>` (`:114-121`) appears only in edit mode. It saves through `updateRound` → `PUT /api/interviews/{id}/rounds/{rid}` (`:378-394`).
- **Places that build "· {date}" labels:**
  - `round-card.component.ts:538` (export subtitle)
  - `prep-report.component.ts:763`
  - `intake/intake-panel.component.ts:115` (round option)
  - `prep-report.component.ts:230` (`pb.v2.p.sourceAuto`, which uses `round().order`, not the display number; undated rounds get a trailing "· ")
- **Knowledge source tags:** sent through `qa-import.component.ts:183-196` and `prep-report.component.ts:665-678` with `roundNo = order`.

## 3. Model / DB
None.

## 4. API / backend
None. Outcome and date are saved with the existing `PUT rounds/{rid}`; the Failed→Rejected alias is fixed in S10.

## 5. UI
- **New pure helpers in `redesign/v2.helpers.ts`:**
  - `roundDisplayState(round, today: string)` returns one of:
    - `'dateTbd'`: no date
    - `'upcoming'`: date > today and outcome Pending
    - `'today'`
    - `'awaitingResult'`: date < today and outcome Pending
    - `'done'`: outcome other than Pending
  - `formatSourceTag({company, roundNo, stage?, date?})` joins only the non-empty parts with " · ".
  - `displayRoundNo(round, rounds)` uses the sorted position.
- **Timeline nodes:** state badges (classes `.awaiting`, `.tbd`, `.today`).
- **Round card header:**
  - For `awaitingResult`, an inline bar: "This round was on {date}. How did it go?" with Passed / Rejected / Still waiting buttons. Clicking one saves the outcome, refreshes, and shows a toast that Tracker was updated.
  - For `dateTbd`, a "Set date" button opens an inline date and time picker and saves through `PUT`.
- **Use the helpers everywhere:** replace the 4 label builders and the Knowledge `roundNo` with `formatSourceTag` and `displayRoundNo`.
- **`nextStep`:** treats `awaitingResult` as an action item: "Record the result of Round N".
- **i18n:** `pb.v2.state.awaiting`, `.tbd`, `.today`, `pb.v2.recordResult.*` (zh, en, fr).

## 6. Integration
- An outcome change raises `InterviewOutcomeRecorded` (existing, `InterviewAggregates.cs:629-656`). Jobs status moves through S10's logic.

## 7. Libraries and assets
None.

## 8. Tests
- **Jest (new `v2.helpers.spec.ts` cases):**
  - `roundDisplayState` for past, today, future and undated rounds, and for each outcome.
  - `formatSourceTag` with every combination of missing parts.
  - `displayRoundNo` with mixed dated and undated rounds.
- **Playwright** `s12-awaiting-result.spec.ts`:
  - Seed a round dated yesterday through the API.
  - The awaiting bar shows. Click Rejected. The Tracker application status becomes Rejected.
  - Seed an undated round. Set its date. The "Date TBD" badge goes away.

## 9. Done when
- [ ] The helpers are in place with Jest tests that cover past, today, future and undated rounds.
- [ ] The awaiting-result bar and the set-date action work, and the outcome flows to Tracker.
- [ ] No label anywhere ends in an empty " · ". Source tags use the display number.
- [ ] E2E is green.

## 10. Risks and open items
- **Time zone:** "Today" uses the user's profile time zone (`AppUser.TimeZone`). The frontend reads it from the `/me` cache.
