# Mobile pairing protocol — v1 draft

## Purpose
The Android admin imports a short-lived pairing ticket displayed by an explicitly enabled Windows Host. Importing the ticket does not grant access by itself. The Host owner must approve the request on the Host screen.

## Ticket JSON

```json
{
  "version": 1,
  "deviceId": "host-guid",
  "displayName": "File server",
  "hostName": "FS01",
  "lanEndpoint": "tls://fs01.example.lan:47831",
  "relayEndpoint": "tls://relay.example.net:47832",
  "certificateSha256": "64-hex-character-certificate-fingerprint",
  "nonce": "at-least-32-characters-of-random-one-time-data",
  "expiresAt": "2026-12-14T18:00:00Z"
}
```

## Rules
- Version must be supported; device ID is bounded; SHA-256 certificate fingerprint is mandatory.
- Ticket expires within 10 minutes and is consumed once by Host.
- Only TLS/HTTPS endpoints are accepted. Never use trust-all certificate callbacks or `TrustedHosts=*`.
- Ticket import only registers a pending device. Host-side owner approval is mandatory before issuing a session token.
- The Android app encrypts saved endpoint metadata with an AES-GCM key held by Android Keystore. The one-time nonce is not persisted.
- Session tokens, when implemented, must be short-lived, revocable, scoped to explicit capabilities, and stored separately using Keystore-backed encryption.

## Not implemented yet
This iteration adds the shared DTO/rules and Android-side ticket validation/storage. It does not yet implement QR camera scanning, Windows Host ticket generation/consumption, certificate-pinned TLS transport, Relay mobile protocol, or command execution. Do not treat a saved ticket as a connected or authorized host.
