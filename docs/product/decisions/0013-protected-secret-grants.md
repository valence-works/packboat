# 0013 · Grant a saved workload access to a named secret

The owner selected access for one immutable application version, service, input and environment. One grant permits deployment and future reviewed rotations of that named secret. Each new application version needs a new grant. Granting once per rotation adds repeated approval per consumer. Granting to the application name could expose credentials to new images.

An owner needs to rotate a credential across two services without sharing it with the person deploying them. A deployment manager starts with an existing saved version. Both should be able to confirm the exact revision in use without reading a credential.

    Applications → Shared secrets → Environment
      Create a secret → Grant access to an exact saved input
    Applications → Saved version → Environment → Secret source
      Enter once | Follow a granted secret | Pin a granted revision
      Review version and image → Deploy
    Shared secrets → Stage a revision → Review affected and unchanged consumers
      Apply once → Check readiness → Retire the previous version when safe

Only a workspace owner manages sources, grants and releases in the pilot. A deployment manager can select an existing grant for that exact workload. Grants are independent of deployment rights. Sending a value to the store does not authorize delivery. The runner resolves protected values for the reviewed service at execution. Keep them out of receipts, saved versions, diagnostics, exports and review tickets. On Docker the host administrator can inspect process environments.

Show the current revision, pending revision, followers, pins, blocked consumers and consequences of revocation. A manually supplied secret stays local to the deployment. Never silently switch to a different source. Cancelling a review preserves the running revision. A stale grant, missing value, wrong environment or changed service blocks delivery. Denying future delivery does not invalidate a credential at its issuer. Refuse retirement while still in use during routine rotation. An invalid previous credential must never be restored.

Demonstrate independent authentication with two followers, an unaffected consumer, an invalid credential, a revoked grant, a changed saved version, a stale approval and runner restart. Inspect the signed-in flow on narrow screens and check the recorded evidence for plaintext.

## Revocation at the issuer · 22 December 2026

The owner selected keeping running services up. Stopping every consumer immediately risks an additional outage. Asking for an incident-specific stop policy would delay the decision that matters, which is ensuring no one can deliver the invalid revision again.

An owner who has already revoked a credential at its issuer opens **Shared secrets** in the affected environment. They need to identify the revision, see which services hold it and prevent further use, including during recovery. The issuer remains responsible for invalidating the credential.

    Select secret → Report revocation for vN → Check affected services → Confirm or cancel
    Affected services → Replacement required → Stage a valid value
    Review replacement → Check followers and any pins to be replaced → Apply replacement
    Failed or interrupted → Clean up without restarting revoked versions → Review a new attempt

An owner can report revocation during an interrupted change. Recording it is irreversible. Leave running containers in place, disable Docker automatic restart for affected launches and flag them in the deployment and secret views. A stopped service stays stopped until reviewed replacement. Surface any failure to change Docker's restart policy and allow retry. Deny new use and stale reviews even if the runner restarts. A deployment manager cannot report revocation or bypass it with a pin. During replacement, explicitly show which invalid pins will be pinned to the replacement. Keep other pins and unrelated applications unchanged. Confirm with real containers, failed readiness, interruption, both kinds of recipient and an unrelated service.
