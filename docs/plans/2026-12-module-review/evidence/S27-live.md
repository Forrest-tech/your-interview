# S27 live evidence

Date: 2026-12-10. Branch `feature/s27-ocr-consumers`.

## Environment

- Test stack: `docker compose -p yi-test` with `docker-compose.test.yml`. Test Postgres on 127.0.0.1:5434.
  The gateway is moved to 127.0.0.1:5210 by a scratch override, because the real stack holds 5200.
  Logto's host port is dropped for the same reason. The real stack (5200 / 5432) was not touched.
- Gateway health: `GET http://127.0.0.1:5210/health/live` returned HTTP 200. All yi-test containers reported healthy.
- Frontend: `ng serve` on 127.0.0.1:4201, proxied to 5210. Port 4200 was not used.
- OCR: the `yourinterview-ocr-test` container (RapidOCR) was healthy behind the gateway `/api/ocr`.
- Fixtures are synthetic, generated from fictional text. No personal data.

## Command and output (Playwright, system Chrome)

```
E2E_WEB=http://127.0.0.1:4201 E2E_API=http://127.0.0.1:5210 \
  npx playwright test --config <scratch config using system Chrome> \
  s27-resume-scan s27-smart-add-screenshot s27-techstack-screenshot

[e2e] 网关健康 就绪
[e2e] 网关可用(登录 200)
[e2e] 前端 就绪
[e2e] 依赖全部就绪
  ✓  1 s27-resume-scan.spec.ts › scanned PDF resume: OCR text fills the editable box with a review notice (3.6s)
  ✓  2 s27-smart-add-screenshot.spec.ts › tracker smart-add: pasting a screenshot fills the textarea with OCR text and runs parsing (3.8s)
  ✓  3 s27-techstack-screenshot.spec.ts › tech stack: "From screenshot" fills the question and notes, then saves a card (6.8s)
  3 passed (15.6s)
```

The scratch config only changes the browser executable (the Playwright-bundled headless shell is not cached on this machine). The repo config is unchanged.

## What each test proves (live UI through the gateway)

1. **Resume, scanned PDF.** Uploads `scanned-resume.pdf`, an image-only PDF with no text layer. The OCR notice `resume-ocr-notice` appears. The editable textarea contains the recognised text (asserted as one of "Acme", "Angular", "Sample"). A typed line is kept, so the text is editable. Nothing is saved.
2. **Tracker smart-add.** Pastes `screenshot-jd.png` into the textarea. The textarea fills with OCR text containing "Backend Engineer" and "Example Labs". Parsing then runs and the `jdCompany` field appears.
3. **Tech Stack.** "From screenshot" opens the file chooser and loads the screenshot. The question becomes "Backend Engineer". The concept notes contain "Example Labs". The card is saved and then deleted by the test.

## Not verified here

- The vision fallback (`engine = vision`) path was not exercised live. It needs a user LLM key on the test account. It is covered by Jest logic tests only.
- CI runtime of the real OCR path was not measured.
