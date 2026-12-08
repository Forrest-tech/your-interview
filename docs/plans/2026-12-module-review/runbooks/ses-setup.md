# Runbook: Amazon SES setup for inbox delivery

Used by [S05](../S05-email-platform-verification.md). This is an external step: Forrest owns the domain and the AWS account.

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
