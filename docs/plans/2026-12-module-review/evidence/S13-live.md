# S13 live check: fill the JD and resume from Playbook

Branch `feature/s13-playbook-inplace-jd-resume` · code commits `d688bbc`, `512d120`.

## 1. Isolation

Compose project `s13live` (not `yi-test`, not the real stack). Overlay file kept outside the repo.

- Own Postgres (no host port) and RabbitMQ (no host port). Every service's seven `ConnectionStrings__*` keys point at `postgres`, not `host.docker.internal:5432`. The base file's shared `x-service-env` block would otherwise leave six of them on the real database.
- Gateway published on host port **5230** only (not 5200, 5432 or 4200).
- Web dev server on **4230** (`ng serve --proxy-config` pointing `/api` and `/hubs` at 5230).
- Resolved-config check: `docker compose -p s13live ... config` contains six `host.docker.internal;Port=5432` strings, all inside the top-level `x-service-env` extension block. No service environment references them.

Started services: postgres, rabbitmq, identity, jobs, interviews, knowledge, assessment, analytics, aigateway, gateway. Logto, OCR and analysis-worker were not started.

```
$ docker compose -p s13live ps --format '{{.Name}} {{.Status}} {{.Ports}}'
s13live-aigateway    Up (healthy)   8080/tcp
s13live-analytics    Up (healthy)   8080/tcp
s13live-assessment   Up (healthy)   8080/tcp
s13live-gateway      Up (healthy)   0.0.0.0:5230->8080/tcp
s13live-identity     Up (healthy)   8080/tcp
s13live-interviews   Up (healthy)   8080/tcp
s13live-jobs         Up (healthy)   8080/tcp
s13live-knowledge    Up (healthy)   8080/tcp
s13live-postgres     Up (healthy)   5432/tcp
s13live-rabbit       Up (healthy)   4369/tcp, 5671-5672/tcp, ...
```

Seeded admin login through the gateway: `POST /api/auth/login` returned HTTP 200 with an access token.

## 2. User actions (Playwright, `web/e2e/s13-playbook-paste-jd.spec.ts`)

Each test creates its own data (timestamp suffix) and cleans it up.

| # | Action in the browser | Result |
|---|---|---|
| 1 | Linked entry with empty JD: open the JD cell, "Paste JD", save | Strip shows the pasted text. Jobs application `jdText` contains it (same record the Tracker uses). |
| 2 | Linked entry, resume cell: "Attach resume" > "Upload tailored PDF" with `t147-one-page.pdf` | Resume cell shows `t147-one-page.pdf`. `GET /api/jobs/applications/{id}/resume` returns that file name. |
| 3 | Unlinked entry: "Paste JD" opens the picker, search, pick the candidate | `POST link-application` 204. Entry `jobApplicationId` equals the chosen application. Then paste saves to that application. |
| 4 | Unlinked entry with no match: "Attach resume" > "Create application from this entry" | Company created, application created with the entry's role, entry linked to it. |

## 3. Results

Two consecutive runs on the isolated stack, same command, no code change between them:

```
$ sh s13-run-e2e.sh   (E2E_WEB=http://127.0.0.1:4230 E2E_API=http://127.0.0.1:5230)
  ✓  1 paste JD into an empty JD cell ... (1.5s)
  ✓  2 attach a tailored PDF ... (1.4s)
  ✓  3 unlinked entry: link it ... through the picker (1.8s)
  ✓  4 unlinked entry: create an application from the entry and link it (1.3s)
  4 passed (6.8s)
```

Earlier failing runs (before the final commit) are explained in the PR under "Blocked/conflicts" and the commit `512d120` message.

### 3a. Re-run after merging develop (`499a1b8`)

The stack was rebuilt from the merged tree and the same E2E ran twice more:

```
  ✓  1 paste JD into an empty JD cell ... (1.5s)
  ✓  2 attach a tailored PDF ... (1.4s)
  ✓  3 unlinked entry: link it ... through the picker (1.9s)
  ✓  4 unlinked entry: create an application from the entry and link it (1.3s)
  4 passed (6.9s)
```

Backend neighbours on the merged tree, test DB 5434 (`scripts/dotnet-in-docker.sh test`): Services.Jobs.Tests 539/539, Services.Interviews.Tests 607/607. Test DB note: the yi-test Postgres container was no longer present on 5434 at that point. A standalone `postgres:16-alpine` was started on 5434 for the run, `ef database update` was applied to the `jobs` and `interviews` schemas, and the container was then removed.

## 4. Teardown

`docker compose -p s13live ... down` (no `-v`).

```
$ docker compose -p s13live ... down
 Container s13live-gateway / interviews / jobs / identity ... Removed
 Container s13live-postgres Removed
 Container s13live-rabbit Removed
 Network s13live_default Removed
DOWN_EXIT=0

$ docker ps -a --filter name=s13live | wc -l
0
$ docker volume ls | grep s13live
s13live_interview-recordings
s13live_pgdata
s13live_rabbitdata
```

The three named volumes are kept, as required. The web dev server on 4230 (started for this check) was stopped. Other processes (the real stack on 5200 and the yi-test stack on 5210) were not touched.

## 5. Coordinator decisions (Option A and paste-text endpoint)

- **Option A:** Paste JD saves `jdText`, then runs the Tracker parse (`parse-jd`) and writes `jdSummary` (with the current role, since the update body requires it). The Tracker drawer's "Job Description" card now shows the pasted text. Checked on the isolated stack: the summary is returned by `parse-jd`, and the E2E asserts the drawer shows the marker.
- **Paste tailored text:** new `POST applications/{id}/resume-text` `{ textContent }`. Stored as the application's tailored resume row (`tailored-resume.txt`, text/plain); PDF upload unchanged.

Final live run on the isolated stack (`s13live`, gateway 5230, web 4230): 5/5 passed, twice (8.9s and 9.7s):

```
  ✓ paste JD into an empty JD cell: strip and the Tracker application record hold the same text
  ✓ attach a tailored PDF: the resume cell shows the file
  ✓ unlinked entry: link it to an existing application through the picker
  ✓ unlinked entry: create an application from the entry and link it
  ✓ paste tailored resume text (no PDF): the resume cell shows the pasted text as the effective resume
  5 passed
```

Backend on test DB 5434 (migrations applied with `ef database update`): Services.Jobs.Tests 545/545 (includes 6 new S13 tests), Services.Interviews.Tests 607/607. Jest 74/74 suites, 1244/1244; `ng build` OK; `tsc --noEmit` clean.

Teardown: `docker compose -p s13live ... down` (no `-v`), `DOWN_EXIT=0`, no `s13live` containers left, volumes kept.
