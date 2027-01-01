# 9to1 desktop privacy policy

**Draft for review · [TO CONFIRM] effective date, version and covered builds**

You can work on local files in 9to1 Haven without signing in to a 9to1 Account. Connecting a service changes who can see the information you use with it. For example, searching a Google Drive folder sends the search words to Google. Searching a local folder uses the files on your device.

## Who is responsible

The [website and private account beta notice](https://9to1.uk/privacy/) names Jacob Bailey, based in the United Kingdom, as the controller for those services. Contact [support@9to1.uk](mailto:support@9to1.uk) for privacy questions, requests or complaints. Public registration and invitation redemption are closed under the current beta arrangements.

**[TO CONFIRM]** Identify the legal operator and controller for each desktop service, their postal address, any representative or data protection officer, and the contact details that will apply at launch. If a school or employer manages your account or files, ask them which records they control.

## On your device

Haven uses a local profile to reopen work and remember choices. Depending on the features you use, it can contain preferences, recent locations, browsing data, drafts, messages, attachments, conversation history, search indexes, recovery copies and logs. Documents and exports may also be in folders you choose. On Linux the usual profile is `~/.config/Haven`. Your installation can use a different location.

Protect your device account and backups. Other applications, people with access to your device and any sync or backup service you use may be able to read local copies. Removing the app can leave your profile, downloads, backups and documents in place.

## When information leaves your device

| Action | Information and recipient |
| --- | --- |
| Sign in to an available 9to1 Account | The account service handles identifiers, name, username, email, verification, optional profile details, session and device information. Cloudflare provides hosting and access checks. Your browser may keep sign-in and security cookies. See the [cookie notice](https://9to1.uk/cookies/). |
| Connect mail and calendars | Google or Microsoft may ask for calendar and mail access together. Permissions can include reading and changing events, reading and changing mail, and sending messages. Sync and delivery can involve addresses, participants, dates, locations, subject lines, messages, drafts and attachments. Recipients receive what you send or share. |
| Browse, search or use maps | Sites, search engines and map services receive requests such as addresses, search words, map areas or route points. Sites can set their own cookies. |
| Download a model or use remote AI | Model hosts such as Hugging Face receive searches and download requests. A selected remote model provider can receive prompts, relevant conversation context, attachments, images, audio or other material included in the request. Review the provider and context first. Local model processing and model downloads are separate operations. |
| Share across devices or connect another service | Paired devices, selected recipients or the chosen service receive the files, instructions and related details needed for the operation. A recipient may keep a copy. |
| Ask for help | Your email address, message and attachments go to support. The current support inbox uses Google Gmail. Review logs before sending them and remove confidential material. Never send passwords, tokens or sign-in codes. |

The native 9to1 Account client keeps its account access token in memory. On a restricted beta build, Cloudflare Access may also require a separate sign-in through a browser and a local helper. These can keep their own sign-in state. If sign-out fails while offline, check your active sessions with the account service when you reconnect.

Mail and Calendar can share one provider connection. The desktop stores the tokens for that connection in the local credential store on Linux or in files protected for your Windows user. Disconnecting the account removes its saved tokens when successful. Check for local messages, events and attachments separately, and use your provider’s account settings to withdraw its permission.

Online services also receive connection details such as your IP address, request time and browser or application information. A local profile does not prevent network requests from features you use. Background learning and sharing for model improvement have separate preferences, both off by default. A provider may have its own data-use and retention terms.

**[TO CONFIRM]** Check the release configuration for updates, diagnostics, crash reporting and analytics, including any automatic requests, destinations, controls and retention. Confirm each AI provider’s terms and whether it uses submitted material for training.

## Google Drive in Files

Signing in to a 9to1 Account with Google gives no Drive access. To connect Drive, choose **Google Drive** in Files and review the separate Google OAuth request in your browser. You can decline and keep working locally.

- Files requests the full `https://www.googleapis.com/auth/drive` permission. This allows broad access to see, create, change and delete Drive files. It extends beyond files created by 9to1.
- Files sends search words, folder and file identifiers, and requested changes to the Google Drive API. It reads names, file types, sizes, dates and folder relationships. You can create folders, rename items, move items to Trash or restore them. Changes affect the connected Drive and can be visible to people who share those items.
- Opening a supported file downloads a copy and asks the operating system to open it with another application. That application can read it. Completed copies remain in the system temporary folder under `9to1-drive` until you or the system remove them.
- A saved connection uses the device credential service to keep a refresh token so Files can request access again. If you choose **Sign in for this tab** when offered, Files keeps the access token in memory for that tab and saves no refresh token.
- In **Files → Customise Drives**, disconnect Google Drive to remove that profile’s saved connection or end tab-only access. To withdraw Google’s permission, also remove the app in [Google Account connections](https://myaccount.google.com/connections). These steps leave your Drive files and existing downloads intact. Earlier test builds may have left a separate local sign-in file. The current connection flow leaves it untouched.

See [Google’s privacy policy](https://policies.google.com/privacy). **[TO CONFIRM]** Review the scope, storage, deletion procedure for earlier credentials and compliance with the [Google API Services User Data Policy](https://developers.google.com/terms/api-services-user-data-policy), including its Limited Use requirements, before offering the integration publicly.

## Why information is used and how long it stays

The private account beta relies on legitimate interests in providing the requested service, protecting accounts and answering enquiries, and on legal obligations where applicable. Account and support records are kept for those purposes, including investigating incidents and handling rights requests. Token expiry or sign-out does not erase those records.

Cloudflare, Google and other providers may process information outside the UK or European Economic Area, including in the United States. **[TO CONFIRM]** Document the lawful basis for each desktop use, the recipients, countries and transfer safeguards, how to obtain copies of them, and retention periods for active and inactive accounts, logs, support messages and backups.

## Your choices and rights

Delete unwanted local copies where you saved them. Check Trash, synchronised folders, other devices and backups separately. Use the relevant provider’s controls for records it holds. For information held by the operator, email [support@9to1.uk](mailto:support@9to1.uk) to request access, correction, erasure, restriction, a portable copy or account closure, or to object to processing. You can withdraw consent where it applies. Rights depend on the circumstances and we may need to verify your identity. You can complain to the [UK Information Commissioner’s Office](https://ico.org.uk/make-a-complaint/) or your local supervisory authority.

The private account beta is for invited people aged 13 or over. Contact support if you believe a younger child has an account. **[TO CONFIRM]** Review age limits, safeguards for young people and how changes to this policy will be communicated for each desktop service.

See also the [desktop terms of service](TERMS_OF_SERVICE.md).
