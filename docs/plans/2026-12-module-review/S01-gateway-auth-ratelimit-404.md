# S01: Gateway authentication, rate limits and 404

Priority **P0**. Depends on S00. Unblocks S05, S07, S09 and S27.

## 1. Goal and decisions implemented
- The public app gets one real security boundary at the gateway.
- OCR requires a signed-in user and is rate-limited per user (M3).
- Unknown `/api/*` paths get a clear 404 (M0 cleanup c).

## 2. Current state
- **No JWT validation at the gateway.** `GatewayAuthMiddleware` (`src/Services.Gateway/Middleware/GatewayMiddleware.cs:54-115`) decodes `sub` without verifying the signature, never returns 401, and stores `context.Items["GatewayUserId"]`, which nothing reads.
- **Packages and routes:**
  - The gateway csproj references JwtBearer but never calls `AddAuthentication`.
  - YARP routes have no `AuthorizationPolicy` (`src/Services.Gateway/appsettings.json:16-98`).
- **Rate limiter** (`src/Services.Gateway/Program.cs:104-133`):
  - Global fixed window of 300 requests per 10 seconds.
  - The partition key is meant to be the user, but `ctx.User` is never authenticated, so it is always the IP.
  - Policy `auth` (20/min per IP) is defined but never attached.
- **Catch-all route:** `identity` matches `/api/{**catch-all}` (`appsettings.json:18-29`), so unknown paths are proxied to Identity and get its 404.
- **OCR:**
  - Route `ocr` → `127.0.0.1:5300` with a PathPattern rewrite (`appsettings.json:87-98`).
  - `src/ocr-service/app.py` has no authentication.
  - Compose exposes only the gateway (5200→8080). `ocr-service` is reachable only inside the compose network.
- **Shared validation:** `BuildTokenValidationParameters` exists in `src/BuildingBlocks/Hosting/ServiceDefaults.cs:243`. The gateway references only SharedContracts, not BuildingBlocks.

## 3. Model / DB
None.

## 4. API / backend
- **Gateway project:** add a project reference to BuildingBlocks. Alternatively, move `BuildTokenValidationParameters` and `JwtOptions` into SharedContracts so the gateway doesn't pull in EF, MediatR and the rest. **Pick the move**, because the gateway should stay thin.
- **`Program.cs`:**
  - `AddAuthentication(JwtBearer)` with the shared parameters (`Jwt__SigningKey`, issuer and audience from config).
  - `AddAuthorization` with an `"authenticated"` policy (`RequireAuthenticatedUser`).
  - Use `app.UseAuthentication(); app.UseAuthorization();` before `UseRateLimiter` and `MapReverseProxy`.
- **YARP routes** (`appsettings.json`):
  - Set `"AuthorizationPolicy": "authenticated"` on every route.
  - Add explicit anonymous routes with `"AuthorizationPolicy": "anonymous"`, ordered before the service route, for: `/api/auth/login`, `/api/auth/register`, `/api/auth/refresh`, `/api/auth/google/{**}`, `/api/auth/client-config`, `/api/auth/verify-email`, `/api/auth/resend-verification`, `/api/auth/forgot-password`, `/api/auth/reset-password`, `/api/auth/restore`, `/health*`, `/api/gateway/info`. Later slices add the routes they need to this list; they are listed here so the allowlist is designed once.
  - Attach `RateLimiterPolicy: "auth"` to the anonymous auth routes.
  - Attach a new `ocr` policy to the `ocr` route: a per-user token bucket of 30 per minute.
  - Remove the `/api/{**catch-all}` identity route.
- **Fallback 404:** `app.MapFallback("/api/{**path}", …)` returns ProblemDetails 404 with `code = "gateway.routeNotFound"`.
- **Delete `GatewayAuthMiddleware`**. Keep the correlation-ID middleware.
- **Global limiter:** partition by the authenticated `NameIdentifier`, falling back to the IP.

## 5. UI
None. The `authInterceptor` already handles 401 with a refresh (`web/src/app/core/interceptors/auth.interceptor.ts`). Check that a gateway 401 triggers the same refresh flow.

## 6. Integration
- **Compose:** the gateway service needs `Jwt__SigningKey` from the `x-service-env` anchor (`docker-compose.yml:20-36`). Check that the anchor is applied.
- **OCR:** with authentication enforced at the gateway, the Python service stays unauthenticated internally. It must never be published on a host port. Add a comment in compose saying so.
- **E2E:** `web/e2e/helpers.ts` already logs in through the API and puts the token in localStorage, so no change is needed. `t81-ocr-entry-to-card.spec.ts` must still pass.

## 7. Libraries and assets
- No new packages. `Microsoft.AspNetCore.Authentication.JwtBearer` 8.0.10 is already referenced centrally.

## 8. Tests
- **New `src/Services.Gateway.Tests`** (xunit, FluentAssertions, `WebApplicationFactory<Program>`), with downstream stubs from a Kestrel test server or YARP `ForwarderHttpClient` replaced by a stub handler:
  - No token on `/api/jobs/x` → 401.
  - Bad signature → 401.
  - Valid token → proxied.
  - `/api/auth/login` without a token → proxied.
  - `/api/nonexistent` → 404 with code `gateway.routeNotFound`.
  - The 21st login in one minute from one IP → 429.
  - The 31st OCR call in one minute for one user → 429, while a second user is unaffected.
- Add the project to `YourInterview.sln` and to the CI test list.
- **E2E:** all existing specs stay green.

## 9. Done when
- [ ] The gateway validates JWTs. Every non-allowlisted `/api` route returns 401 without a valid token.
- [ ] The `auth` rate policy is attached. The global limiter partitions by user.
- [ ] OCR requires a login and is limited to 30/min per user.
- [ ] Unknown `/api` paths return a gateway 404 ProblemDetails. The Identity catch-all is removed.
- [ ] `GatewayAuthMiddleware` is deleted.
- [ ] `Services.Gateway.Tests` is in CI and green. E2E is green.

## 10. Risks and open items
- **Anonymous paths outside the allowlist:** any endpoint that must stay anonymous and isn't listed breaks, for example Google callback redirects. Grep every `[AllowAnonymous]` in `src/Services.*` and mirror each one in the allowlist.
- **Order of slices:** later slices (S05–S08) add anonymous endpoints. Each must update the allowlist.
