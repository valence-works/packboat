# 0011 · Read-only access to an existing database

The owner selected access for one saved version, service, requirement and environment. A newer version requires another approval. A grant per deployment would complicate routine redeployment. Automatically carrying permission across versions would let a different image inherit access.

A workspace owner starts with a working application and a second saved application. They want the second to read a specific database. The pilot environment is this workspace's local Docker placement. A different workspace, target, server launch or volume cannot use the grant.

    Resources → Database → Grant read-only access
      Select saved version, service and requirement
      Check source, scope, image and environment → Confirm grant
    Applications → Open version → Database server
      New private database (default) | Use existing allocation · read only
      Review deployment → Deploy application
    Resources → Read-only access → Revoke → Confirm revocation

The owner chooses a private allocation on a workspace server. Each recipient gets its own database user at deployment. Revocation disables further deployments before dropping the user's database access. The service stays deployed and may fail its readiness check. Show interrupted revocation and allow retry. Removal drops the departing user's credentials and keeps data. The grant remains reusable until revoked, even if the original writer is removed. Block removing a server with a live grant. Cancel leaves the previous state intact. A failed or outdated selection needs review, never a fallback to different data.

Only workspace owners may grant or revoke in this pilot. Deployment managers may use an existing matching grant. Other members have no grant controls. Check the source receipt and target again under the runner's workspace lock. Keep database identities and grants out of saved definitions. Demonstrate reads, denied writes, private data isolation, a stale review, revocation, both removal orders and successful redeployment on disposable Docker.
