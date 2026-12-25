# 0012 · Separate Docker networks for named environments

The owner selected one bridge and service namespace per workspace and named environment on the same local Docker engine. Separate engines require additional operator setup. Sharing a bridge would allow accidental discovery and prevent reusing names. Keep the existing Local quick path and its journals unchanged.

An operator wants to run the same saved version in Staging and Production. Reuse the identities created by workspace configuration. An owner confirms the first association of an environment with the local engine during deployment. A deployment manager can then deploy there. Check that association, membership, review lifetime and environment revision again at admission. Use immutable IDs for network, storage and journal isolation. A rename must leave the deployed application reachable. Docker operators still control the host and can inspect the containers. This is a safeguard against accidental sharing within one trusted installation.

    Applications → Open version → Local Docker → Environment
      Local (default) | Staging | Production
      Enter deployment inputs → Review version, environment and network → Deploy
    Applications → application and environment → inspect status or confirm removal

Changing destination clears transient secret, resource and volume choices. Keep the saved graph and ordinary settings. With no named environments, keep the current path. Explain an unassigned engine, denied actions and unavailable targets. Reject stale or cross-environment approvals. Cancel leaves running services untouched. Do not copy Local resources into another environment. Start with saved versions. Existing Local grants stay in Local.

Verify the same service names and images against distinct bridges, independently resolved peer values and isolated storage. Check stale review, restart, removal, keyboard and narrow screens, and that Local and another named environment continue serving requests.

## Shared settings

An operator wants to update a named non-secret value once. In Applications, choose an environment and review which deployed service inputs use the value. Show effective and proposed values with revisions, including unchanged consumers. Allow Follow, Pin, Override and Reset without editing the saved version. Review is side-effect free. Confirming replaces only affected containers with the same digest. Keep a recoverable record for interruption and show errors without discarding the draft. Block unsupported replacements. Only declared ordinary settings qualify. Secret handling requires a separate protected source.
