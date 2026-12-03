# TotalHomeAid mobile screens

The app is built with Kotlin Multiplatform and Compose, and runs on Android and iOS.

**Where the code lives:**

- Screens are in `shared/src/ui/`.
- Navigation is in `shared/src/App.kt`, as a back stack of the `Screen` enum.

**What's stored where:**

- **Auth uses the real API.** Sign-up, login, 2FA, forgot password and session restore all call it.
- **Everything else stays on the phone for now:** jobs, quotes, messages and contractor services. It lives in the app's memory and survives rotation, but there is no backend for it yet.

## Flow at a glance

```
Welcome → Are you a member? → Log in ─┬─ (2FA) Two-step verification ─┐
                                      └─ Sign up ──────────────────────┤
                                                                       ▼
        Customer: Permissions → My jobs → Request a quote (wizard) → Job submitted
        Contractor: Your services (first time) → Permissions → Available jobs → Job → Quote sent
        Both: Messages inbox → Chat
```

When the app starts with a saved session, it skips the welcome screens and goes straight home. Signing out clears the back stack and all local data, then returns to Welcome.

---

## Signed out

### Welcome (`ui/welcome/WelcomeScreen.kt`)
The first screen a new user sees: "Welcome to TotalHomeAid" with a **Get started** button.

### Are you a member? (`ui/auth/AuthChoiceScreen.kt`)
Asks whether the user already has an account. **Yes, log me in** goes to Log in; **No, create an account** goes to Sign up.

### Log in (`ui/auth/LoginScreen.kt`)
- Email and password login against the API, with errors shown in a banner: wrong credentials, offline, locked out.
- **Forgot password?** opens a dialog that asks the API to send a reset link. It always replies "Check your email".
- Google, Apple and Facebook buttons only say "coming soon", because the provider SDKs aren't added yet.
- **Create an account** switches to Sign up.

### Sign up (`ui/auth/SignUpScreen.kt`)
- **Fields:**
  - account type (**Customer** or **Contractor**)
  - first and last name
  - email
  - phone (optional)
  - password and confirm password
  - a required "I agree to the Terms of Service and Privacy Policy" checkbox
- Validated on the phone first, then sent to `POST /auth/register`.
- A duplicate email offers to log in instead.

### Two-step verification (`ui/auth/TwoFactorScreen.kt`)
Shown after login when the account has 2FA. The user enters the 6-digit code from their authenticator app, or a recovery code.

### Launch splash
Shown briefly while a saved session is restored and its token refreshed.

---

## After sign-in

### Permissions (`ui/permissions/PermissionsScreen.kt`)
Shown once after signing in or up. It explains each permission and lets the user allow it:

- **Customers:** camera, to measure with AR and take photos; notifications, to hear about quotes.
- **Contractors:** notifications, to hear about new jobs and accepted quotes.

Every permission is optional, so Continue always works. If a permission was refused before, the screen links to the phone's Settings.

### Account menu (`ui/components/AccountMenu.kt`)
The **⋮** button on the main screens. It shows who's signed in and has **Sign out**.

---

## Customer side

### My jobs (`ui/jobs/CustomerJobsScreen.kt`)
The customer's home screen: the jobs they've sent out for quotes, newest first.

- **Each card shows:**
  - property type and a "Waiting for quotes" badge
  - the job name, or its services joined with "+"
  - one line per service with its measurement
  - the overall confidence (Low, Medium or High)
  - preferred dates, or "Dates: flexible"
  - the 🔒 address
  - photo and video thumbnails
  - a **Messages** button with how many contractors have written
- **Request a quote** starts the wizard below.
- The header has the messages inbox (with an unread count) and the account menu.

### Request a quote: the create-job wizard (`ui/jobs/NewJobScreen.kt`)
A step-by-step form following the MVP spec, with a progress bar showing "Step x of n". Back goes to the previous step. Everything typed is kept across rotation.

1. **Basics**
   - The "How it works" panel (`HowItWorks.kt`): describe the job, contractors send quotes, you choose.
   - Job name (optional) and property type (Residential or Commercial).
   - Optional address. A 🔒 note says contractors only see it after the customer accepts their quote.
2. **Services:** a checklist of the 13 services, at least one required:
   - Cleaning
   - Painting
   - Drywall
   - Flooring / carpet
   - Tile
   - Trim
   - Doors & windows
   - Fence
   - Snow plowing
   - Lawn mowing
   - Brush / tree removal
   - Stairs
   - Trash removal
3. **One measuring step per chosen service** (`ServiceMeasureStep.kt`). Each is measured with AR or typed in:
   - **Area** (floors, cleaning, tile, outdoor work): AR shape mode, tapping each corner, or typed length × width.
   - **Walls** (painting, drywall): width × height for each wall.
   - **Length** (trim, fence): AR line mode, or typed runs.
   - **Doors & windows:** each opening's kind and size.
   - **Stairs:** total rise, number of steps, tread depth, and optional handrail length.

   **Questions for some services:**
   - painting and drywall: is the ceiling included?
   - painting: number of coats
   - fence: height
   - trim: profile
   - tile: material
   - snow and lawn: flat or sloped?
   - outdoor work: access notes

   **Photos and confidence:**
   - Photos can be attached to each measurement.
   - A confidence badge follows the rule: High = AR plus a photo; Medium = AR without a photo, or typed with a photo; Low = typed with no photo.
4. **Details:**
   - extra photos and videos
   - notes
   - a "Furniture or belongings are in the work area" checkbox
   - optional preferred dates, which can be cleared
5. **Review your job** (`ScopeReview.kt`):
   - Shows the whole scope: overall confidence, job and address, each service with its measurement, confidence and photos, the details, and the assumptions.
   - Each section has an **Edit** link back to its step.
   - A required checkbox reads: "I confirm this scope accurately represents the work requested…"
   - Changing the scope afterwards clears that checkbox.
6. **Payment expectations:**
   - Three required acknowledgements: contractors may ask for a deposit; payment terms are between customer and contractor; not paying may limit future use.
   - The platform notice.
   - **Submit for quotes**, which saves the acceptance record: time, app version, scope fingerprint and terms version.

**AR overlays used by the measuring step:**
- **AR tutorial** (`ui/jobs/ArTutorial.kt`): a short swipeable guide with a drawing for this kind of measurement. It can be skipped, and appears only the first time per shape in each app session.
- **AR measure** (`platform/ArMeasure*`): ARCore on Android and ARKit on iOS. It has three modes: pairs (width and height), shape (closed area) and line (total length). Points are placed with **+**, with Undo, Close shape and Done. It's only offered on devices that support AR.

### Job submitted (`ui/jobs/JobSubmittedScreen.kt`)
Confirms the job has been submitted. It says contractors will review the accepted scope and may ask for a deposit before scheduling work, and lists what happens next. It offers **View my jobs** and **Create another job**.

### Job messages (`ui/messaging/JobThreadsScreen.kt`)
For one of the customer's jobs: the contractors who have messaged about it. Tap one to open the chat.

---

## Contractor side

### Your services (`ui/contractor/ServicesScreen.kt`)
The contractor picks which services they offer, with Select all and Clear all; at least one is required.

- It's shown first after a contractor signs up. Backing out of it signs out, so nobody is left half set up.
- It can be reached again from **Edit** on Available jobs.

### Available jobs (`ui/contractor/ContractorJobsScreen.kt`)
The contractor's home screen: jobs customers have submitted.

- **What's listed:**
  - It starts on **My services**. **All jobs** shows everything and flags jobs that aren't in their services.
  - A job counts as theirs if any of its services is one they offer.
- **Filters:**
  - property type
  - timing: any time, the next 7 days or the next 30 days. Jobs with flexible dates only show under "any time".
  - **Needs a quote**, which hides jobs already quoted
- **Sorting:** soonest preferred start first; flexible jobs come last.
- **Each card shows:**
  - its services and their measurements
  - confidence and dates
  - whether a quote has been sent, and its price
- The header has the messages inbox and the account menu.

### Job (contractor view) (`ui/contractor/ContractorJobScreen.kt`)
The full scope, in the same review layout the customer accepted, but **without the address**. It shows "Shared once the customer accepts your quote".

- **Message the customer** opens the chat.
- **Quote form:**
  - total price in dollars, with a preview of what the customer will see
  - availability: "Their dates work", or "Suggest other dates" with a date range. Only "Your dates" is offered when the customer is flexible.
  - optional notes
- If a quote was already sent, it's shown with **Update** until the customer decides.

### Quote sent (`ui/contractor/QuoteSentScreen.kt`)
Confirms the price offered for the job. Next steps: the customer compares quotes, and if they accept, the contractor gets the address. The quote can be updated until then.

---

## Both sides

### Messages inbox (`ui/messaging/InboxScreen.kt`)
Every conversation the user is in, most recent activity first. Each row shows the other person, the job title, the last message and an unread count.

### Chat (`ui/messaging/ChatScreen.kt`)
A conversation between a job's customer and one contractor.

- Text messages, plus photos and videos from the camera or gallery.
- A 🔒 banner reminds both sides the address stays private until a quote is accepted.
- If the customer types their own address before accepting a quote, they're asked to confirm before it's sent.
- Opening the chat marks its messages as read.

### Photo and video viewer (`ui/media/MediaViewer.kt`)
A full-screen, swipeable view of job photos and videos. Only the video on screen plays; Back or Close dismisses it. It opens from job cards, the wizard, the review screen, the contractor's job view and chat attachments.

---

## Not built yet

- **Customer side:**
  - seeing received quotes and accepting or declining them
  - job status beyond "Waiting for quotes"
- **Contractor side:**
  - contractor map and service radius
  - fair job pools
- **Both sides:**
  - account settings: profile, password, 2FA setup, sessions, account deletion. The API has these endpoints already.
  - Google, Apple and Facebook sign-in, which needs the provider SDKs
  - PDF export of the scope
  - jobs, quotes and messages saved on the server instead of only on the phone

