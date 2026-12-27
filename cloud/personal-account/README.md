# 9to1 personal account pilot

This is a private, single-owner installation. It is separate from the hosted CAKE ID service and does not grant the signed-in user any new local, organisation, Mesh or model permissions.

## Owner setup

1. Open **Home → Account → Profile → Set up from invitation** in the personal desktop build. Select the private `.9to1invite` file supplied to you outside the app.
2. Scan the QR code using your authenticator. Keep the invitation private, since it contains the authenticator seed. Choose your display name, email and a unique password of at least 15 characters. Enter a current code and select **Activate account**.
3. Sign in with your email, password and a fresh authenticator code. Each code can be used once. Sessions expire after 15 minutes. **Devices** lists active sessions and lets you end another session.
4. In **Cloud files**, choose **Upload file** or **Save a copy**. File transfers are explicit. Each upload creates a new immutable object, even when names match. The initial transfer limit is 64 MiB per file.
5. When the separately authorised email route is running, **Security → Verify email** sends a code to the account address. Confirm that code before using **Email me a code** at sign-in. Authenticator access remains available. SMS is not part of the pilot.

The invitation is usable for activation for seven days. The server invalidates its activation secret after the first claim. Keep an encrypted backup of your authenticator and protect or securely discard any remaining plaintext invitation copies. The invitation cannot be used to reset a claimed account.

## Runtime and data

Build the server from the repository root with the current locked .NET SDK, the guarded build workflow and `cloud/personal-account/NineToOne.PersonalAccount.csproj`. Publish a self-contained `linux-arm64` release for the Pi. Preserve the SHA-256 manifest of the complete package and check every file on the target before first launch. The service samples in `deploy/` use user-session systemd, a private installation directory and a versioned binary directory. Set the latter to the verified release in use.

The CLI accepts three operations. Use a newly created 0700 directory on a private system disk for STATE, and run with a 0077 umask.

- `prepare STATE SSD_MOUNT UUID` provisions exactly one account, a local invitation and a new randomly named vault on the already-mounted drive.
- `preview STATE` creates an isolated synthetic profile only, with separate local test storage. The test build uses `PersonalAccountLocalPreview=true` and connects only to loopback port 19462. Never distribute this build or use it with real credentials.
- `serve STATE` starts the existing service. A provisioned installation binds only to 127.0.0.1 on port 19461. The default desktop client uses an explicitly provisioned owner-only Unix socket at `$XDG_RUNTIME_DIR/9to1-personal-channel/account.sock` through a trusted encrypted link. It does not fall back to the public network. Never forward the listening port to the LAN.

Store the service keys, protected owner record, protected file catalogue and session records on the system disk. Back these up privately along with the **matching** encrypted objects and volume marker. Losing the keys loses access to the objects. This is server-side encryption. The service can read the content during transfer. The service checks the configured mount, UUID, current descriptor and authenticated marker before accessing the vault. Keep the original volume connected to use file storage. It never scans other drive folders.

## Optional Cloudflare deployment

The owner approved the pilot on 27 December 2026, only for account activation and login, protected files and devices, and email verification. The registered HTTPS relay is exactly `https://pilot.9to1.uk/internal/verification`. Cloudflare forwards only the reviewed `/v1/` operations. Unmatched paths return 404, including public health and registration. The Pi rejects non-HTTPS forwarded traffic. Keep the connector configuration and script routing scoped accordingly.

The mobile preview includes this endpoint. Set `PersonalAccountPublicPilot=false` to build without it. For a desktop pilot pass `-p:PersonalAccountPublicPilot=true`. Signing in is an explicit action.

The public transport is a separate, explicit deployment decision. Without it, keep the connector stopped, DNS and Worker routes unassigned and `PersonalAccountPublicPilot` unset. With owner approval, use a dedicated HTTPS hostname, a named tunnel with only the reviewed account routes pointed at the local service, and an HTTP 404 catch-all. Keep health checks off the public route. Test authentication, upload, download and revocation with synthetic data before inviting real usage. Cloudflare terminates TLS. Do not grant the tunnel access to the host network.

The email handler in `email/index.mjs` only accepts authenticated POSTs to its fixed verification path. Deploy with both a restricted send-email binding named VERIFICATION and an independent, high-entropy 64-hex-character MAIL_KEY secret. In the deployment API restrict the binding to the approved verified destination addresses from the account. Keep actual addresses and keys out of source. The Pi reads the same secret from `STATE/mail.key` with mode 0600. Never grant the Pi general Cloudflare API credentials. The checked-in metadata is a local reference. It intentionally contains no destination addresses, secret material, active route or public preview. Do not replace a restricted live binding with the local reference. Only enable email in a public pilot build after verifying the route.

## Rollback

Disable the account and connector user services and withdraw only their dedicated public routes if configured. Restore the previous verified binaries and matching local state from the private backup before resuming. Never format, remount, repurpose or recursively remove the storage volume. Keep the previous application and its profiles intact.
