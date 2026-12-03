# TotalHomeAid API endpoints

The API has 62 endpoints and one real-time hub:

- health checks
- signing up and in, your own account, admin user management
- the service catalog, contractor services, media uploads and push devices
- jobs (customer and contractor views), quotes, messaging and the scope PDF

**General behaviour:**

- Caddy forwards every request to the API unchanged, so the paths below are the same from outside.
- Errors come back as standard problem-detail JSON (RFC 9457). Form-field errors are returned per field.
- Access tokens are JWTs that last 15 minutes. Send them as `Authorization: Bearer <token>`.
- Refresh tokens last 30 days and rotate on every use.
- Enums are sent and returned as names (`"Painting"`, `"Residential"`). Prices are in dollars with at most 2 decimals.
- Lengths are in feet; door/window sizes and stair rise/tread are in inches.

## Health (no sign-in needed)

| Method | Path | What it does |
|---|---|---|
| GET | `/health` | Returns `{status: "ok", service: "TotalHomeAid.Api"}` to show the API is running. |
| GET | `/health/ready` | Readiness check, including whether the database can be reached. |
| GET | `/openapi/v1.json` | Machine-readable description of the API. Development mode only. |

## Auth: `/auth/*`

These need no sign-in, except `resend-confirmation`. Each IP can make at most 20 requests per minute (`RateLimits:AuthPerMinute`).

| Method | Path | What it does |
|---|---|---|
| POST | `/auth/register` | Creates an account with email, password, first and last name, optional phone, account type (Customer or Contractor), terms accepted, and device name. Logs the confirmation email (none is actually sent yet) and returns tokens plus the user. **409** if the email is taken. |
| POST | `/auth/login` | Email and password. A wrong email and a wrong password get the same 401, so nobody can check who has an account. Repeated failures lock the account (**429**). If 2FA is on, it returns `requiresTwoFactor: true`; the app then sends the login again with a `twoFactorCode` or `recoveryCode`. A disabled account gets **403**. |
| POST | `/auth/external/{provider}` | Sign in or sign up with a Google, Apple or Facebook token, which the server verifies. See the notes after this table. **404** if that provider isn't configured. |
| POST | `/auth/refresh` | Swaps a refresh token for a new access token (15 minutes) and a new refresh token (30 days). Reusing an old refresh token ends that whole sign-in. |
| POST | `/auth/logout` | Revokes this device's refresh token. Works even after the access token has expired. |
| POST | `/auth/confirm-email` | Confirms the email using the user ID and token from the link. |
| POST | `/auth/resend-confirmation` | Sends the confirmation email again. **Needs sign-in.** |
| POST | `/auth/forgot-password` | Logs a password-reset link (no email is sent yet). Always answers 202, so it can't reveal whether an email has an account. |
| POST | `/auth/reset-password` | Sets a new password from the reset link. It also confirms the email, clears any lockout and signs out every device. |

More on `/auth/external/{provider}`:

- If the provider says the email is verified and an account with that email exists, the provider is linked to that account.
- If that account had never confirmed its email, its password is removed. This blocks someone who registered with another person's email first.
- A brand-new user must send the account type and accept the terms.
- The response is **201** for a new account and **200** for an existing one.

## Your account: `/users/me/*` (needs sign-in)

| Method | Path | What it does |
|---|---|---|
| GET | `/users/me` | Returns your profile: name, email, phone, roles, 2FA status and linked logins. |
| PATCH | `/users/me` | Updates first name, last name or phone; only the fields you send change. A new phone number is marked unconfirmed. |
| POST | `/users/me/password` | Changes your password, or adds a first one to a social-only account. Signs out all other devices and returns new tokens for this one. |
| POST | `/users/me/2fa/setup` | Starts authenticator-app setup and returns a key plus an `otpauth://` link for a QR code. 2FA stays off until you enable it. |
| POST | `/users/me/2fa/enable` | Turns 2FA on once you send a code from the app. Returns 10 recovery codes, shown only this once. |
| POST | `/users/me/2fa/disable` | Turns 2FA off. Needs a current code or a recovery code. |
| POST | `/users/me/2fa/recovery-codes` | Replaces the recovery codes; the old ones stop working. Needs a code. |
| DELETE | `/users/me/logins/{provider}` | Unlinks Google, Apple or Facebook. Refused (**409**) if it's your only way to sign in. |
| GET | `/users/me/sessions` | Lists the devices you're signed in on, with device name, first sign-in and last use. |
| DELETE | `/users/me/sessions/{id}` | Signs out one of those devices. |
| DELETE | `/users/me` | Deletes your account: wipes personal details, removes logins and 2FA, and signs out everywhere. Accounts with a password must confirm it. Apple requires apps to offer this. |

## Admin: `/admin/users/*` (Admin role only)

| Method | Path | What it does |
|---|---|---|
| GET | `/admin/users` | Lists users, newest first, with paging (`page`, and `pageSize` up to 100). Optional filters: `search` (name, email or phone), `role`, `disabled`, `includeDeleted`. |
| GET | `/admin/users/{id}` | Gets one user, including admin-only fields. |
| POST | `/admin/users/{id}/disable` | Blocks the account with a reason and signs it out everywhere. You can't disable yourself. |
| POST | `/admin/users/{id}/enable` | Unblocks the account. |
| POST | `/admin/users/{id}/unlock` | Clears a lockout from too many wrong passwords or codes. |
| PUT | `/admin/users/{id}/roles` | Replaces the user's roles (Customer, Contractor or Admin). Takes effect at their next token refresh, within 15 minutes. You can't remove your own Admin role. |

Admins are set by email in configuration (`Database__AdminEmails__0` in `docker-compose.yml`) rather than through the API.

## Catalog: `/catalog/*` (no sign-in needed)

| Method | Path | What it does |
|---|---|---|
| GET | `/catalog/services` | The 13 services, each with its measurement kind (`Area`, `Walls`, `Length`, `Openings`, `Stairs`) and its questions (key, label, type, options, limits). The server checks submitted answers against this. |
| GET | `/catalog/terms` | The current terms version (`Terms__CurrentVersion`) and the payment acknowledgement fields. A job is refused if it was accepted under an older version. |

## Contractor profile: `/contractors/me/*` (Contractor role)

| Method | Path | What it does |
|---|---|---|
| GET | `/contractors/me/services` | The services you offer. An empty list means first-time setup isn't done. |
| PUT | `/contractors/me/services` | Replaces your services; at least one. |

## Media: `/media/*` (needs sign-in)

Upload first, then pass the returned id when submitting a job or sending a message. Uploads not used within 24 hours are deleted.

| Method | Path | What it does |
|---|---|---|
| POST | `/media` | Multipart upload: `file` (JPEG, PNG, WebP or HEIC photo up to 20 MB; MP4 or MOV video up to 250 MB) and an optional `thumbnail` (JPEG/PNG/WebP, made by the app; videos need one for previews). The file's first bytes must match its type. |
| GET | `/media/{id}` | **302** redirect to a download URL that works for 15 minutes. Only the uploader, people who can see the job, or the two people in the chat can open it; everyone else gets 404. |
| GET | `/media/{id}/thumbnail` | Same, for the thumbnail. Photos without one fall back to the full image. |
| DELETE | `/media/{id}` | Deletes your own upload. **409** once it's on a submitted job or a sent message. |

## Customer jobs: `/jobs/*` (Customer role)

| Method | Path | What it does |
|---|---|---|
| POST | `/jobs` | Submits a job for quotes: name, property type, optional address, services (each with method, measurement, answers and photo ids), extra media ids, notes, the belongings flag, optional preferred dates, and the acceptance record (scope confirmed, the 3 payment acknowledgements, terms version, app version, the app's scope hash). The server works out each service's confidence, the overall confidence (the lowest), the measurement summaries, the assumptions and its own scope hash, and records the time and IP. Errors are per field, e.g. `services[1].measurement.areas`. Contractors offering a matching service get a push. |
| GET | `/jobs` | Your jobs, newest first, with paging. Each job includes quote count, how many contractors have messaged, and unread messages. |
| GET | `/jobs/{id}` | One job. |
| POST | `/jobs/{id}/cancel` | Cancels an open or accepted job. Pending quotes are closed and the contractors who quoted get a push. |
| POST | `/jobs/{id}/complete` | Marks a job with an accepted quote as completed. |
| GET | `/jobs/{id}/scope.pdf` | The scope as a PDF. Also open to contractors who can see the job; the address is only included for the contractor whose quote was accepted. |

Job statuses: `Open` (waiting for quotes) → `QuoteAccepted` → `Completed`, or `Cancelled`. A submitted job can't be edited; cancel it and submit a new one.

Confidence per service: **High** = AR plus a photo; **Medium** = AR without a photo, or typed with a photo; **Low** = typed with no photo.

## Contractor jobs: `/contractor/jobs/*` (Contractor role)

| Method | Path | What it does |
|---|---|---|
| GET | `/contractor/jobs` | Open jobs. Filters: `scope` (`myServices`, the default, or `all`), `propertyType`, `timing` (`any`, `next7Days`, `next30Days`; flexible jobs only show under `any`), `needsQuote`, and paging. Sorted by soonest preferred start, with flexible jobs last. Each job says whether it's in your services, your quote's status and price, and your conversation id. |
| GET | `/contractor/jobs/{id}` | The full scope without the address, until your quote is accepted. You can also open jobs you've quoted on or messaged about after they close. |

## Quotes

| Method | Path | Who | What it does |
|---|---|---|---|
| PUT | `/jobs/{jobId}/quote` | Contractor | Sends or updates your quote: `price`, `availability` (`CustomerDates` or `SuggestedDates` with `suggestedStart`/`suggestedEnd`; only `CustomerDates` when the customer's dates are flexible) and `notes`. **409** once the customer has decided. The customer gets a push. |
| GET | `/jobs/{jobId}/quote` | Contractor | Your quote on that job. |
| GET | `/contractor/quotes` | Contractor | All your quotes, most recently updated first, including accepted ones. |
| GET | `/jobs/{jobId}/quotes` | Customer | The quotes for your job, cheapest first. |
| POST | `/quotes/{id}/accept` | Customer | Accepts the quote. The job moves to `QuoteAccepted`, that contractor can now see the address, and the other pending quotes become `Closed`. Two accepts at once can't both succeed. |
| POST | `/quotes/{id}/decline` | Customer | Declines the quote. |

Quote statuses: `Pending`, `Accepted`, `Declined`, `Closed` (another quote won or the job was cancelled).

## Messaging (needs sign-in)

| Method | Path | What it does |
|---|---|---|
| GET | `/conversations` | Your inbox: conversations with at least one message, most recent first, each with the other person, job title, last message and unread count. |
| GET | `/conversations/unread-count` | Total unread messages, for the badge. |
| GET | `/jobs/{jobId}/conversations` | **Customer:** the contractors who have messaged about one of your jobs. |
| POST | `/jobs/{jobId}/conversations` | **Contractor:** opens your conversation with the job's customer (**201** when new, **200** if it exists). |
| GET | `/conversations/{id}` | One conversation. |
| GET | `/conversations/{id}/messages` | Messages, newest first. `limit` (up to 100) and `before=<messageId>` page back through history. |
| POST | `/conversations/{id}/messages` | Sends `body` and/or up to 10 uploaded `mediaIds`. If a customer types the job's street address before accepting this contractor's quote, the answer is **409** with `code: "addressDetected"` until it is sent again with `confirmAddressShare: true`. The other person gets a push. |
| POST | `/conversations/{id}/read` | Marks the conversation read. |

Customers see contractors as "First L."; contractors see customers by first name only.

**Real-time hub:** `/hubs/messaging` (SignalR, JSON protocol). Connect with `?access_token=<access token>`. The server sends `messageCreated` (the message) and `conversationRead` (`conversationId`, `readerId`, `readAt`) to both people in the conversation. Messages are sent with the REST endpoint, not through the hub.

## Push devices: `/users/me/devices/*` (needs sign-in)

| Method | Path | What it does |
|---|---|---|
| GET | `/users/me/devices` | Your registered devices. |
| PUT | `/users/me/devices` | Registers this device's FCM/APNs `token` and `platform` (`Android` or `Ios`). Call it after notifications are allowed and whenever the token changes. A token is tied to the sign-in that registered it, so signing out stops its pushes. |
| DELETE | `/users/me/devices/{id}` | Stops pushes to that device. |

Pushes are sent for new matching jobs, new or updated quotes, accepted, declined and closed quotes, and new messages. **No push provider is connected yet: pushes are written to the API log.**

## Email

Emails (confirmation, password reset) go through SendGrid when `SENDGRID_API_KEY` is set in `.env`; otherwise they're only written to the API log.

## Storage

Media is stored in S3. Locally that's SeaweedFS (the `storage` service in `docker-compose.yml`), and download links point at `S3_PUBLIC_URL` (`http://localhost:8333` by default; use `http://10.0.2.2:8333` for the Android emulator, or your computer's LAN IP for a phone). For AWS, set `Storage__S3__ServiceUrl` empty, set the region and bucket, and remove the `storage` service.

## Not built yet

- **Push provider:** sending through FCM/APNs instead of the log.
- **Contractor map and service radius**, and **fair job pools**.
- **Admin tools** for jobs, quotes and conversations.
