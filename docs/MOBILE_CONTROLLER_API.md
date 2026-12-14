# Mobile Controller API (development MVP)

Android and future Web Admin connect only to the Windows Controller. Managed Agents must connect to the Controller; mobile clients must never address agents directly.

All endpoints except health require `Authorization: Bearer <token>`. HTTPS only. Configure a PFX and a random token of at least 32 characters using environment variables documented in README. This shared token is a temporary development bootstrap and must be replaced before production with operator/device identities, pairing, mTLS or pinned certificates, RBAC and revocation.

- `GET /api/v1/health` — liveness.
- `GET /api/v1/mobile/overview` — controller summary and registered devices.
- `GET /api/v1/mobile/devices` — managed device catalog.
- `GET /api/v1/mobile/events?limit=50` — recent threshold diagnostic events.
- `GET /api/v1/mobile/audit?limit=100` — audit JSONL records stored on controller.
- `POST /api/v1/agent/heartbeat` — agent heartbeat (currently authenticated by bootstrap token).
- `POST /api/v1/mobile/devices/{deviceId}/commands` — enqueue allowlisted command.
- `GET /api/v1/agent/{deviceId}/commands` — agent polls commands.
- `POST /api/v1/agent/{deviceId}/commands/{commandId}/result` — agent posts command result.
- `GET /api/v1/mobile/commands/{commandId}` — operator polls command state.

Command states: `queued`, `delivered`, `succeeded`, `failed`. Queue and device registry are currently in-memory; command/audit durability and authenticated per-agent identity are required before production. Threshold events are advisory and do not automatically execute remediation.
