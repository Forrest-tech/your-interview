# Runbook: Amazon SES setup for inbox delivery

Used by [S05](../S05-email-platform-verification.md). This is an external step: Forrest owns the domain and the AWS account.

**Status (2026-12-10, S05 branch):** the code side is in place. `Email:Provider=Ses` selects the SES v2 sender; the default is `Log`, which never sends. Steps 1–8 below are Forrest's and are **BLOCKED-EXTERNAL** until done. Nothing has been sent through SES. Evidence and open items: [evidence/S05-live.md](../evidence/S05-live.md).

Values to type into `.env` (never into chat or commits):

- `EMAIL_PROVIDER=Ses` (only after steps 1–7), `EMAIL_FROM_ADDRESS=no-reply@<domain>`, `EMAIL_CONFIGURATION_SET=<set name>`
- `AWS_REGION`, `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`
- `APP_PUBLIC_BASE_URL=https://<domain>` (the verification link is built from this)

**Before the first start on the real database:** the S05 migration adds `users.EmailVerifiedAt` as NULL. Existing accounts would then be unable to log in. Set `EmailVerification__BackfillExistingUsersBefore` to the deploy time (ISO-8601) for that one start, so accounts created before it are marked verified. This needs Forrest's OK first, and the real DB is backed up with `scripts/backup-real-db.sh` before any change. The setting is not in `docker-compose.yml`, so it is only applied when Forrest sets it.

1. **Pick the region and domain.** Choose one SES region near the deployment (e.g. `us-east-1`) and the sending domain `<domain>`. Use the From address `no-reply@<domain>`.
2. **Domain identity with Easy DKIM.** Create the identity in SES → Verified identities and add the 3 DKIM CNAME records to DNS. Wait for the status to show *Verified*.
3. **Custom MAIL FROM.** Use the subdomain `mail.<domain>` and add:
   - `MX 10 feedback-smtp.<region>.amazonses.com`
   - `TXT "v=spf1 include:amazonses.com ~all"`
4. **DMARC.** Add `TXT _dmarc.<domain> "v=DMARC1; p=quarantine; rua=mailto:dmarc@<domain>; adkim=s; aspf=s"`. Start with `p=none` for one week if you are unsure.
5. **Configuration set.** Create `your-interview-default` with an SNS destination for Bounce and Complaint, and set it in `Email__ConfigurationSet`.
6. **Leave the sandbox.** Request production access. In the request, describe the use case as transactional only (verification, password reset, reminders), state the expected volume, and explain how bounces and complaints are handled.
7. **IAM.** Create a user or role with only `ses:SendEmail` and `ses:SendRawEmail` on the identity. Put its credentials in `.env` (`AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `AWS_REGION`).
8. **Inbox placement test.** Send the verify-email template to test mailboxes at Gmail, Outlook/Hotmail, Yahoo, iCloud, QQ and 163. Record inbox vs spam for each in the S05 evidence.
9. **Hygiene.**
   - Always send both a text part and an HTML part.
   - No URL shorteners. Links must use `App__PublicBaseUrl` on the same domain.
   - Keep a consistent From name and address.
   - Keep the bounce rate below 2% and the complaint rate below 0.1%.
10. **If QQ or 163 still sends mail to spam:**
    - Check the domain's reputation.
    - Add a plain-text-leaning template variant.
    - Consider an SES dedicated IP once volume justifies it.
