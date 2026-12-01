# Web BFF contract

## Граница

`Intelligence.TradeSystem.Bff` — ASP.NET Core Backend-for-Frontend (BFF) для browser. Он не содержит business logic, не раздаёт React assets, не обращается к PostgreSQL и Bybit и не ссылается на Domain, Application, Infrastructure, MarketIntelligence, Exchanges, Api или Identity.

Topology:

```text
Browser
   ↓
Frontend service (единый public origin)
   ├── React SPA
   └── /bff/**, /signin-oidc, /signout-callback-oidc → BFF
                                                        ├── OIDC → Identity
                                                        └── Bearer → Api
```

- Browser обращается к BFF только через frontend service того же origin, по relative URLs.
- BFF выполняет OAuth 2.0 / OpenID Connect Authorization Code + PKCE как confidential client `trade-web-bff` отдельного `Identity`.
- `Api` остаётся client-agnostic resource server и принимает только Bearer access token; cookie authentication в `Api` не используется.
- Generic reverse proxy к `Api` отсутствует: BFF вызывает только явно реализованные операции.

## Разделение frontend и BFF

Frontend и BFF — независимые units на всех уровнях; их стабильный контракт — same-origin `/bff/**` и OIDC callback paths.

- Source: frontend — `frontend/intelligence-trade-web` (React + TypeScript + Vite + npm); BFF — `backend/src/Intelligence.TradeSystem.Bff`.
- Build: Vite собирает `frontend/intelligence-trade-web/dist` и не знает расположения backend; `dotnet build` собирает BFF без Node.js/npm и без frontend assets.
- Container: frontend image собирается из context `frontend/intelligence-trade-web` (Node.js build stage → nginx runtime только с `dist` и nginx config); BFF image — из context `backend` (.NET SDK → ASP.NET Core runtime). Ни один image не содержит source или artifacts другого; изменение одного не требует rebuild другого.
- Deployment: Compose services `frontend` и `bff`, Aspire resources `frontend` (Dockerfile) и `bff` (project). Public port `8082` принадлежит frontend; BFF не публикуется как browser endpoint.
- Configuration BFF — секция `Bff` (`Bff:Oidc:*`, `Bff:Api:BaseAddress`, `Bff:Session:Lifetime`, `Bff:Token:*`, `Bff:ForwardedHeaders:KnownNetworks`; environment `Bff__*`). Configuration читается и проверяется один раз при старте; изменение применяется только restart.
- `Bff:Token:EndpointTimeout` — timeout server-to-server запроса BFF к OIDC token endpoint Identity (по умолчанию `00:00:10`, больше нуля). Значение по умолчанию задано в `appsettings.json` BFF. Порог refresh access token — внутренний invariant 60 секунд и deployment setting не является.
- Logical OIDC client id G-01 — `trade-web-bff`. Это invariant, а не environment-specific setting. `Identity:WebBffClient:ClientId` и `Bff:Oidc:ClientId` обязаны быть равны `trade-web-bff`; отсутствующее, пустое или другое значение останавливает запуск и не раскрывает client secret. Compose и Aspire задают это значение константой. Переменной окружения для подмены client id нет.

## Same-origin routing

Frontend service (nginx) — единственный browser-facing origin (`http://localhost:8082` в Compose и Aspire):

| Path | Обработчик |
|---|---|
| `/bff/**`, `/bff` | BFF |
| `/signin-oidc`, `/signout-callback-oidc` (exact) | BFF |
| `/assets/**` | static assets frontend; отсутствующий файл — `404` |
| остальные paths (`/`, `/app/**`, …) | React SPA, fallback на `index.html` |

- BFF paths никогда не попадают в SPA fallback. Сам BFF не раздаёт React: `GET /app` напрямую к BFF возвращает `404`.
- Internal адрес BFF задаётся deployment setting frontend `BFF_UPSTREAM` (например, `http://bff:8080`) и не попадает в React bundle. CORS, `SameSite=None` и отдельный browser origin для BFF не используются.
- Схема public origin задаётся обязательным deployment setting frontend `PUBLIC_SCHEME` (`http` или `https`, см. «Forwarded request context»). Frontend container без `BFF_UPSTREAM` или с отсутствующим/некорректным `PUBLIC_SCHEME` не стартует.
- Frontend container не получает server secrets: client secret, dev password, tokens и credential-protection keys передаются только BFF/Identity/Api.
- Health: frontend проверяется собственным container healthcheck (nginx отдаёт `index.html`), BFF — своими `/alive` и `/healthz` во внутренней сети. Готовность одного service не означает готовность другого.

## Forwarded request context

- Frontend proxy передаёт BFF `Host` и `X-Forwarded-Host` исходного запроса, `X-Forwarded-Proto` и `X-Forwarded-For`; значения `X-Forwarded-Host`/`X-Forwarded-Proto` proxy задаёт сам, а не пересылает от client.
- `X-Forwarded-Proto` равен deployment setting `PUBLIC_SCHEME`, а не схеме соединения, которое принял nginx (`$scheme`): за внешним TLS terminator frontend container получает plain HTTP, хотя browser открывает origin по HTTPS. `X-Forwarded-Proto` от browser или внешнего client не пересылается и на OIDC redirect URIs не влияет.
  - `PUBLIC_SCHEME=http` — browser обращается к frontend напрямую по HTTP (local Compose и Aspire, `http://localhost:8082`).
  - `PUBLIC_SCHEME=https` — TLS завершается перед frontend container (внешний load balancer/TLS terminator); BFF строит `https://<public host>/signin-oidc`.
- BFF применяет forwarded headers до authentication/OIDC middleware, поэтому OIDC `redirect_uri` и `post_logout_redirect_uri` строятся от public origin (`http://localhost:8082/...`), а не от internal endpoint BFF.
- Forwarded headers принимаются только от loopback и CIDR-сетей `Bff:ForwardedHeaders:KnownNetworks`; от остальных адресов они игнорируются. Учитывается только последнее значение `X-Forwarded-For` (ForwardLimit = 1). Defaults BFF доверяют только loopback; сеть reverse proxy задаёт deployment.
  - Compose: network `trade-agent-network` создаётся с фиксированным subnet `172.28.0.0/24`, и BFF доверяет forwarded headers только от этого subnet. В нём находятся только services этого stack, а browser попадает к BFF исключительно через frontend container; BFF host port не публикует. Subnet network и `Bff:ForwardedHeaders:KnownNetworks` обязаны совпадать: если frontend получит адрес вне trusted subnet, BFF проигнорирует `X-Forwarded-*` и построит OIDC redirect URIs от internal endpoint (`http://bff:8080/...`). Согласованность проверяет CI (`.github/scripts/compose-bff-trusted-network.sh`).
  - Production deployment задаёт фактическую сеть своего reverse proxy отдельно; Compose subnet не является production default.

## Server-side browser session

- После успешного OIDC callback BFF создаёт server-side authentication ticket.
- Browser получает только opaque session cookie `TradeSystem.Bff.Session`: `HttpOnly`, `SameSite=Lax`, `Path=/`, `Secure` вне локальных окружений.
- Access token, refresh token и id token хранятся только в server-side ticket и не возвращаются browser.
- Session store находится в памяти процесса (`IMemoryCache`): restart BFF завершает все browser sessions, а несколько replicas без sticky sessions не поддерживаются. Durable/distributed session store не входит в текущий контракт.
- Lifetime session задаётся `Bff:Session:Lifetime` (по умолчанию 8 часов, не больше 24 часов) и продлевается скользяще.
- Session создаётся только при успешном OIDC sign-in. Продление ticket (`RenewAsync`), запись logout intent и сохранение обновлённых tokens изменяют только существующую session: запрос, прочитавший ticket до logout или истечения session, не может её восстановить.
- Удаление session (`RemoveAsync`: logout, завершение session при ошибке refresh, истечение lifetime) терминально. Создание, продление и удаление выполняются под одной блокировкой store, поэтому продление, начатое до удаления, не воскрешает session.

## Browser-facing endpoints

Все ответы `/bff/auth/**` и `/bff/me/**` содержат `Cache-Control: no-store`. Неизвестные пути `/bff/**` возвращают `404` BFF и не попадают в SPA fallback frontend.

### `GET /bff/auth/session`

Возвращает состояние session без tokens и claims Identity:

```json
{ "authenticated": true, "user": { "userId": "<guid>", "subject": "<sub>" } }
```

```json
{ "authenticated": false }
```

- Для authenticated session BFF получает актуальный access token и вызывает `GET /api/v1/auth/me`; `userId` берётся только из ответа `Api`.
- `403` — `Api` отклонил principal как не допущенный к user-owned данным. Server-side session сохраняется, и browser UI оставляет full logout доступным.
- `503` — Identity token endpoint или `Api` временно недоступны; session при этом сохраняется, full logout остаётся доступным.
- Завершённая или отклонённая session возвращается как `authenticated: false`, а не как `401`.

### `GET /bff/auth/session/timing` и `POST /bff/auth/session/extend`

- Оба маршрута возвращают только `serverTimeUtc` и `expiresAtUtc` в ISO 8601 либо `401` при отсутствии действующего ticket или активном logout intent. Оба ответа используют `Cache-Control: no-store`. Маршруты не обращаются к Identity token endpoint и business API.
- GET не запускает sliding renewal и не переиздаёт session cookie. Получение обычного antiforgery token также не сдвигает срок. POST требует существующей централизованной CSRF-проверки, которая отвечает `400` при отказе.
- POST по явному действию продлевает тот же ticket на полный настроенный срок от серверного времени. Если срок уже позже, он сохраняется. Операция сериализуется с удалением ticket и учитывает logout intent. Конкурентный token refresh не откатывает срок, а sliding renewal не откатывает поколение OAuth-токенов.
- Успешный POST переиздаёт текущую opaque cookie с существующими атрибутами через настроенный cookie manager. Продление не создаёт новую session и не меняет действующие правила OIDC, OAuth revocation или авторизации realtime.

### `GET /bff/auth/login?returnUrl=<local-path>`

- Без session перенаправляет на настроенный Identity `/account/web-login`. При действующей BFF-сессии сразу выполняет local redirect.
- `returnUrl` принимает только local relative path (до и после percent-decoding): без scheme, host, `//`, `\`, управляющих и пробельных символов, длиной не больше 2048. Пустое значение заменяется на `/app`, некорректное возвращает `400`.
- Identity использует действующую SSO-сессию или показывает форму. POST формы проверяет antiforgery и credentials, затем отвечает `303` на локальное продолжение `/account/web-login/continue`. Для перехода в BFF Identity использует origin зарегистрированного `/signin-oidc`. При нескольких зарегистрированных origin требуется указать `Identity:WebBffClient:PublicOrigin` с одним из них.

### `GET /bff/auth/login/continue?returnUrl=<local-path>`

- Проверяет назначение по тем же правилам. При действующей BFF-сессии выполняет локальный redirect. В остальных случаях запускает свежий OIDC Authorization Code challenge с PKCE и `prompt=none`.
- При утрате Identity SSO OpenIddict возвращает `login_required` на зарегистрированный callback. BFF переводит браузер на собственную публичную страницу с сообщением об ошибке и явным повтором. После ошибки в параметрах остаётся только проверенный локальный путь назначения.
- BFF выдаёт сессию после штатной проверки OIDC callback. Ответы обоих маршрутов используют `Cache-Control: no-store`.

### `GET /bff/auth/antiforgery`

- Требует authenticated session, иначе `401`.
- Возвращает `{ "requestToken": "<token>" }` и устанавливает antiforgery cookie `TradeSystem.Bff.Antiforgery` (`HttpOnly`, `SameSite=Strict`).

### `POST /bff/auth/logout`

Первая фаза logout:

- требует authenticated session (`401` без неё) и centralized CSRF-проверку;
- записывает в server-side ticket logout intent `logout_intent_expires_at` со сроком 2 минуты; если session уже завершена параллельным запросом, возвращает `401`;
- действующий intent не стирается параллельным продлением ticket, прочитанного до logout;
- возвращает только same-origin адрес второй фазы: `{ "redirectUrl": "/bff/auth/logout/complete" }`.

### `GET /bff/auth/logout/complete`

Вторая фаза logout:

- без authenticated session или без действующего logout intent выполняет redirect на `/` и session не завершает, поэтому внешняя ссылка или prefetch не разлогинивают пользователя;
- с действующим intent одновременно удаляет BFF session (cookie и server-side ticket) и выполняет standard OIDC sign-out, который перенаправляет browser на Identity end-session endpoint.

### Подключения биржевых аккаунтов `/bff/me/exchange-accounts/**`

Browser управляет read-only подключениями Bybit только через явные BFF endpoints. Каждый из них вызывает ровно одну операцию `Api` с Bearer access token текущей session:

| Browser endpoint | Операция `Api` |
|---|---|
| `GET /bff/me/exchange-accounts` | `GET /api/v1/me/exchange-accounts` |
| `POST /bff/me/exchange-accounts` | `POST /api/v1/me/exchange-accounts` |
| `PATCH /bff/me/exchange-accounts/{id}` | `PATCH /api/v1/me/exchange-accounts/{id}` |
| `POST /bff/me/exchange-accounts/{id}/verify` | `POST /api/v1/me/exchange-accounts/{id}/verify` |
| `PUT /bff/me/exchange-accounts/{id}/credentials` | `PUT /api/v1/me/exchange-accounts/{id}/credentials` |
| `DELETE /bff/me/exchange-accounts/{id}` | `DELETE /api/v1/me/exchange-accounts/{id}` |

- `{id}` принимается только как GUID. Другие методы и paths под этим prefix, включая `GET` отдельного подключения, не реализованы и возвращают `404` без обращения к `Api`; `portfolio` и `sync` описаны в следующем разделе. Generic proxy и forwarding произвольного path отсутствуют; query string в `Api` не передаётся.
- Unsafe endpoints проходят centralized CSRF-проверку (см. «CSRF»). JSON body запроса передаётся в `Api` без интерпретации. BFF очищает весь собственный буфер с телом после отправки, отказа, ошибки чтения или отмены. Credentials не логируются, не сохраняются в BFF session и не возвращаются browser.
- Для `POST /bff/me/exchange-accounts`, `PATCH /bff/me/exchange-accounts/{id}` и `PUT /bff/me/exchange-accounts/{id}/credentials` BFF принимает не более 8 192 байт JSON-тела включительно. Лимит учитывает все байты тела, включая пробелы и JSON-экранирование.
- BFF проверяет размер после централизованной CSRF-проверки и получения пригодного access token. Если `Content-Length` превышает лимит, BFF отклоняет запрос без чтения тела. Во всех остальных случаях, включая запросы без `Content-Length` (например, chunked), BFF проверяет фактически считанные байты и останавливает чтение на 8 193-м байте.
- При превышении лимита BFF возвращает `413 Payload Too Large` с пустым телом и `Cache-Control: no-store` без вызова business API. BFF не задаёт `Content-Type` в этом ответе. Отказ сам по себе не вызывает принудительный refresh, повтор запроса или завершение сессии. Ответ при более раннем отказе хоста или reverse proxy определяется этим слоем.
- Статус и JSON body (`application/json`, `application/problem+json` и другие `+json`) ответа `Api`, кроме `401`, передаются browser без изменения, включая `ProblemDetails` с `code`, `traceId` и `errors`. Non-JSON body отбрасывается.
- `401` от `Api` приводит к одному принудительному refresh и ровно одному повтору того же запроса с тем же body (см. «Access token и refresh»); повторный `401` завершает BFF session. Других автоматических повторов, в том числе unsafe-запросов после timeout, network error или `5xx`, BFF не выполняет.
- Ответы, сформированные самим BFF, не содержат body: `401` — нет session или session завершена; `503` — token endpoint Identity или `Api` недоступны (network error, timeout 30 секунд), session при этом сохраняется. Пустой ответ `413` описан выше.

### Портфель, ручная синхронизация и позиции

Обзор выбранного подключения использует четыре явные операции. Каждая вызывает одну операцию `Api` с Bearer access token текущей session:

| Browser endpoint | Операция `Api` |
|---|---|
| `GET /bff/me/exchange-accounts/{id}/portfolio` | `GET /api/v1/exchange-accounts/{id}/portfolio` |
| `GET /bff/me/exchange-accounts/{id}/position-counts` | `GET /api/v1/exchange-accounts/{id}/position-counts` |
| `POST /bff/me/exchange-accounts/{id}/sync` | `POST /api/v1/exchange-accounts/{id}/sync` |
| `GET /bff/me/positions` | `GET /api/v1/positions` |

- `{id}` принимается только как GUID; upstream path строится из фиксированного route. Другие методы и paths возвращают `404` без обращения к `Api`; операции отдельной позиции описаны в следующем разделе.
- `portfolio`, `position-counts` и `sync` не передают в `Api` query string и body запроса.
- `position-counts` возвращает `Cache-Control: no-store`. GUID из нулей попадает в фиксированный upstream route и получает `400` от `Api`. Чужое или отсутствующее подключение возвращает `404` от `Api`.
- `GET /bff/me/positions` передаёт в `Api` только параметры allowlist: `exchangeAccountId`, `trackingState`, `symbol`, `side`, `pageSize`, `cursor`. Значения передаются без интерпретации и URL-encoded, повторяющиеся значения сохраняются; валидацию, фильтрацию и разбор opaque cursor выполняет `Api`. Остальные параметры, включая `userId`, отбрасываются.
- `sync` — unsafe-запрос: он проходит centralized CSRF-проверку, и без валидного `X-CSRF-TOKEN` `Api` не вызывается.
- Статус и JSON body ответа `Api`, кроме `401`, передаются browser без изменения, включая `204` портфеля без данных и `ProblemDetails`; non-JSON body отбрасывается. `401` приводит к одному принудительному refresh и ровно одному повтору; повторный `401` завершает BFF session.
- Для `sync` других автоматических повторов нет: после network error, timeout (30 секунд) или `5xx` повтор не выполняется, а решение о новой синхронизации принимает пользователь. Ответы, сформированные самим BFF, такие же, как у подключений: `401` без body или `503` без body.

### Страница позиции `/bff/me/positions/{id}/**`

Страница позиции использует шесть явных операций. Каждая вызывает ровно одну операцию `Api` с Bearer access token текущей session:

| Browser endpoint | Операция `Api` |
|---|---|
| `GET /bff/me/positions/{id}` | `GET /api/v1/positions/{id}` |
| `GET /bff/me/positions/{id}/market` | `GET /api/v1/positions/{id}/market` |
| `GET /bff/me/positions/{id}/candles` | `GET /api/v1/positions/{id}/candles` |
| `GET /bff/me/positions/{id}/evaluation` | `GET /api/v1/positions/{id}/evaluation` |
| `POST /bff/me/positions/{id}/evaluation` | `POST /api/v1/positions/{id}/evaluation` |
| `GET /bff/me/positions/{id}/timeline` | `GET /api/v1/positions/{id}/timeline` |

- `{id}` принимается только как GUID; upstream path строится из фиксированного route. Другие методы и paths под `/bff/me/positions/{id}`, включая синхронизацию позиции, возвращают `404` без обращения к `Api`.
- `candles` передаёт в `Api` только параметры allowlist `interval` и `limit`: значения передаются без интерпретации и URL-encoded, повторяющиеся значения сохраняются; валидацию выполняет `Api`. Остальные параметры отбрасываются.
- `timeline` передаёт в `Api` только параметры allowlist `pageSize`, `type` и `cursor`: значения передаются без интерпретации и URL-encoded, повторяющийся `type` и пустые значения сохраняются; валидацию значений, фильтрацию по типам и разбор opaque cursor выполняет `Api`. Остальные параметры, включая `userId`, отбрасываются. Остальные операции query string не передают.
- `POST .../evaluation` — unsafe-запрос без body: он проходит centralized CSRF-проверку, и без валидного `X-CSRF-TOKEN` `Api` не вызывается. Оценку запускает только явная команда пользователя; BFF и React не выполняют её автоматически и не запускают синхронизацию подключения.
- Статус и JSON body ответа `Api`, кроме `401`, передаются browser без изменения, включая `204` оценки, которой ещё нет, и `ProblemDetails` с `code`, `traceId` и extension `reason` (`409 position_not_evaluable`); non-JSON body отбрасывается. `401` приводит к одному принудительному refresh и ровно одному повтору; повторный `401` завершает BFF session.
- Других автоматических повторов для операций позиций, включая `GET /bff/me/positions` из предыдущего раздела, нет: после network error, timeout (30 секунд) или `5xx` повтор не выполняется. Так повтор не может выполнить оценку дважды; повторное чтение выполняет пользователь. Ответы, сформированные самим BFF: `401` без body или `503` без body.

## CSRF

- Все state-changing запросы (`POST`, `PUT`, `PATCH`, `DELETE`) к `/bff/**` централизованно требуют antiforgery request token в header `X-CSRF-TOKEN`; при его отсутствии или недействительности возвращается `400`.
- `SameSite` cookie не считается достаточной CSRF-защитой.
- Новые unsafe `/bff/**` endpoints автоматически попадают под эту проверку и не должны её обходить.

## Access token и refresh

- Access token считается пригодным, если до его истечения остаётся больше 60 секунд; иначе BFF выполняет `refresh_token` grant к token endpoint из discovery Identity. Запрос к token endpoint ограничен `Bff:Token:EndpointTimeout` (по умолчанию 10 секунд).
- До отправки grant отмена browser request прерывает refresh. После начала отправки `grant_type=refresh_token` получение ответа, запись новых tokens и повторное чтение ticket завершаются независимо от отключения browser. Эту часть отменяют только timeout token endpoint и остановка host.
- Refresh одного subject выполняется по одному. Lock не снимается, пока grant выполняется или его ожидают другие запросы. Параллельные запросы используют результат одного refresh и не расходуют ротируемый refresh token повторно.
- Automatic retry для `refresh_token` grant не выполняется: повтор может израсходовать уже ротированный refresh token.
- `invalid_grant` завершает BFF session.
- Network error, timeout, недоступный discovery, `5xx` и другие ответы token endpoint возвращают `503` и сохраняют session для следующей попытки.
- Если `Api` отвечает `401` на ещё не истёкший token, BFF выполняет один принудительный refresh и один повтор запроса; повторный `401` завершает BFF session.
- Logout имеет приоритет над refresh и продлением session: если session удалена, пока refresh ожидал token endpoint, полученные tokens не сохраняются, session не восстанавливается, а запрос возвращает `authenticated: false`.

## Full SSO logout

- Logout завершает BFF session и через standard OIDC end-session (`/connect/endsession`) — собственную SSO session Identity. После него новый authorization request требует повторного ввода credentials.
- Identity принимает только `post_logout_redirect_uri`, зарегистрированный у client (`Identity:WebBffClient:PostLogoutRedirectUris`); незарегистрированный адрес отклоняется. BFF использует `/signout-callback-oidc` и затем возвращает browser на `/`.
- Identity завершает SSO session только для end-session request, прошедшего валидацию OpenIddict, с валидным `id_token_hint` и зарегистрированным `post_logout_redirect_uri`. Request без любого из них, в том числе «голый» `/connect/endsession` по внешней ссылке, отклоняется standard OAuth error `invalid_request` и SSO session не завершает. Поэтому full logout возможен только через CSRF-защищённую цепочку BFF.
- При активной SSO session subject (`sub`) из `id_token_hint` обязан совпадать со стабильным user id пользователя этой session. Валидный ID token другого пользователя (например, собственный token атакующего) отклоняется `invalid_request` и чужую SSO session не завершает. Без активной SSO session request с валидным `id_token_hint` и зарегистрированным `post_logout_redirect_uri` завершается обычным redirect: завершать нечего, а BFF logout возвращает browser на `/signout-callback-oidc`.
- Logout не означает мгновенный отзыв уже выданных JWT access tokens: они остаются валидными для `Api` до истечения срока. Token introspection, blacklist и immediate revocation не входят в контракт.

## `prompt=login`

- Identity поддерживает `prompt=login` как явную возможность повторной аутентификации: authorization request с `prompt=login` показывает login form даже при действующей SSO session.
- BFF не добавляет `prompt=login` автоматически.
- `max_age`, MFA и другие step-up механизмы не входят в контракт.

## Token isolation

- Access и refresh tokens не попадают в JavaScript, `localStorage`, `sessionStorage`, IndexedDB, URL, browser-visible JSON, Vite build output и логи.
- Client secret передаётся BFF и Identity только через environment/secret store и не попадает в checked-in configuration и client bundle.
- React-клиент не хранит auth state в browser storage: источник истины — `GET /bff/auth/session`.

## Realtime

Browser подключается к `/bff/hubs/v1/updates` через тот же public origin. BFF завершает SignalR WebSocket, принимает только действующую cookie session с `sub` и проверяет `Origin` против public scheme/host после trusted forwarded headers. Browser использует WebSocket без negotiate и не передаёт bearer token; token в query отклоняется. Существующая CSRF-проверка unsafe `/bff/**` не обходится.

Для каждого browser connection BFF создаёт отдельный upstream SignalR client к API `/hubs/v1/updates` с server-side Bearer token. Четыре события v1 передаются только соответствующему browser connection без полного business state; новых методов для выбора пользователя нет. После успешного upstream start и повторной проверки ticket BFF отправляет служебное `bff.realtime.ready` без business payload. При потере upstream browser connection закрывается; новый `ready` инициирует REST recovery.

Реестр соединений привязан к opaque session key. Logout intent и удаление ticket прекращают связанные соединения; наличие действительного ticket проверяется перед каждой отправкой и периодически. Token refresh использует существующую сериализацию и ротацию, без сохранения исходного `HttpContext`. Успешный logout intent сохраняет ticket до штатного OIDC logout-complete. Действующий intent запрещает новые подключения; ровно в момент истечения он перестаёт действовать. Если OIDC logout не завершён и ticket остаётся действительным, новое соединение проходит обычную авторизацию, но ранее отозванные connection ID не восстанавливаются. Истёкший intent не препятствует удалению session при отклонённом refresh. При временной недоступности Identity действующая session не удаляется.

Nginx явно передаёт WebSocket upgrade и доверенные forwarded headers. При недоступности WebSocket REST остаётся доступен, а UI отдельно показывает состояние канала. Bearer-контракт API и события описаны в [Realtime contract v1](realtime-v1-contract.md); BFF не становится обязательным для native clients.
