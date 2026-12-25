# Protected secret grants on local Docker

A workspace owner can authorize one saved workload to receive reviewed revisions of a named secret. A deployment manager can select the approved source without reading the value in Packboat. The [access decision](../../product/decisions/0013-protected-secret-grants.md) covers an exact saved application version, service, input and environment. The grant remains valid for a redeployment of that version. A different version needs a new grant, even if it uses the same image.

## Try a routine rotation

1. Save a version with a secret input. Choose a [named Docker environment](environments.md) already associated with the local engine.
2. As owner, open **Applications → Shared secrets**, choose the environment, enter a name and value and choose **Create secret**. Under **Workload access**, select the version, service and input, then **Grant access**. Repeat for each intended consumer.
3. Open the saved application version. Select the same environment. For each authorized input choose **Follow** or **Pin**. **Enter once** supplies a separate deployment value. Review the name, version and image before deploying.
4. In **Shared secrets**, enter the replacement value and choose **Stage revision**. No containers change. Choose **Review rotation**, inspect the followers and pins and choose **Apply rotation**. Eligible followers restart on the same image digest and receive new loopback ports. A pin keeps its selected version.
5. Check the actual dependency. Only retire a superseded revision after all consumers have moved off it. Disable the old credential at its issuer separately. **Revoke access** blocks future delivery to a selected recipient. A running process may still hold the credential.

## Boundaries

- The runner stores protected bytes under each environment using ASP.NET Core Data Protection. The runner can start from a different folder with the same key ring. Keep the runner key ring persistent, access controlled and separate from the deployment artifacts. Unix files holding protected values use owner-only permissions. Version references are scoped to workspace, environment, source and version. Retiring a revision blocks its use in Packboat and does not erase the protected file.
- Upgrading from a runner that tied protected values to its folder makes every value saved before the upgrade unreadable, even with the same key ring. Finish any pending rollout recovery before upgrading, because recovery needs the old values. Afterwards remove the applications that use shared secrets, enter each value again with **Stage revision** and **Apply rotation**, then deploy the applications again. This includes pinned uses, which rotation does not move. An older runner cannot read values saved after the upgrade.
- A grant authorizes the workload to receive the value. Only use images you trust. Docker administrators and the workload itself can read its environment. This local provider does not contact an external credential issuer.
- Automatic replacement covers running stateless HTTP services with readiness checks and no dependent services. The pilot checks readiness. The test additionally authenticates directly against the disposable service. Readiness alone cannot guarantee a successful login to a third-party dependency.
- Before commit the runner can restore the old containers after failed readiness if the previous revision remains valid. After commit it finishes retiring the old containers. An interruption leaves the environment locked for recovery. A current workspace owner can choose **Review recovery**, check each service, then confirm the [recovery action](rollout-recovery.md). A stale review requires a fresh review.

## Recover after revocation at the issuer

In **Shared secrets**, open **Report revocation at issuer**, select the exact version, check the recipients and confirm. The report is irreversible. It records an external event. The local runner has no access to the issuer. A report immediately blocks delivery and rollback of that reference, including pinned uses. Existing processes keep running and may lose access. The runner disables Docker automatic restart on affected launches. If Docker is unavailable, retry the restart protection when available. Operators with direct Docker access still control those containers.

Review a valid replacement. The review identifies invalid pins that will move and stay pinned. Only an explicit approval authorizes the replacement. If an attempt stops a consumer and fails, that consumer stays stopped until a subsequent approved attempt succeeds. After interruption choose **Finish cleanup** before reviewing a replacement. A separate manually supplied value is outside this versioned reference.

### Local evidence for issuer reports

Product revision `1823fccb8d8acf9af2e7a7021c90e3694f9d0336` passed the signed-in [SQLite](forward-sqlite.json) and [SQL Server](forward-sqlserver.json) runs on macOS arm64 with local OrbStack and Linux arm64 containers. SQLite also exercised the ordinary settings rollout in the same workspace. The [incident notice](issuer-revoked.png) covers both recipients. The [desktop](issuer-review.png) and [narrow review](issuer-mobile.png) show the pin and follower before approval.

The disposable issuer report for v3 preserved both original start times, disabled automatic restart and invalidated old deployment and rotation reviews. A failed v4 could not restore the revoked credential. The test stopped the runner during v5, reported v5 revoked while recovery was pending and finished cleanup without restarting the old consumer. A fresh v6 review restored both HTTP authentication checks on the same image digests, with the original pin policy and an unrelated service unchanged. The test checked generated values against stored artifacts, logs and pending records. No live issuer was contacted.

The separate [SQLite Kubernetes check](forward-kubernetes.json) verified the saved stateless application, peer read, scoped secret, runner restart, stale destination, failure cleanup and preserved Docker service in an isolated kind cluster. The cluster was removed. Named secret rotation remains Docker-only. The full first-slice suite and any rollout to the original preview stayed outside this check.

## Reproduce locally

Build the web app and .NET solution and use the local Docker fixtures. See [environment setup](environments.md) for optional bridge subnets.

```sh
dotnet run --project tests/OciRegistryChecks
npm --prefix src/Web run test:e2e -- Sqlite --application-definitions --docker-environments --shared-settings --protected-secrets
npm --prefix src/Web run test:e2e -- SqlServer --application-definitions --docker-environments --protected-secrets
```

The [signed-in test](../../../tests/protected-secrets.mjs) generates temporary values in memory. It checks the saved definitions, review responses, deployment receipts, protected files, stored JSON and local logs for the generated plaintext. Do not copy raw diagnostic logs or data protection keys into this evidence directory.

## Observed on 22 December 2026

Product revision `1708ed48efe76c9287ad8288b47ea424eb1a5537` ran on macOS arm64 with local OrbStack and Linux arm64 containers. The [desktop](secrets-review.png) and [390-pixel review](secrets-mobile.png) show the same three consumers. The test entered Shared secrets via keyboard, checked the exact source and version on the deployment review and checked for horizontal overflow.

Both the [SQLite run](secrets-sqlite.json) and the [SQL Server run](secrets-sqlserver.json) passed. SQLite exercised ordinary settings and protected rotations in the same workspace. A failed second replacement, forced runner exit, recovery and retry of ordinary settings preceded the secret rotation. SQL Server exercised the protected rotation directly. An owner created TEAM_KEY and granted access to the saved inputs. A deployment manager could use the approved input and could neither list the workspace's secret library nor create a secret. The portal refused the grant for a different version, service or environment. Another workspace could not access the library. Every value used in the test was disposable.

| Service | Reviewed choice | Result |
|---|---|---|
| Directory and Reporting | Follow | Both accepted v3 and rejected v1 over HTTP. Each had a new container ID and the original image digest. |
| Archive | Pin v1 | Its original container still accepted v1 and rejected v3. It blocked retirement of v1 until removal. |
| Customer Portal | Separate value | Its container ID and authentication result were unchanged. It was absent from the impact list. |

An earlier v2 with an invalid credential length failed readiness and the runner restored the original containers. Changing an unused grant after the next review invalidated approval. The fresh review succeeded. Removing access between a deployment review and its execution blocked deployment. The test then temporarily withheld one protected file and confirmed that execution was refused. Restoring it allowed a new deployment, and authentication survived a runner restart. The tested previous credential remained valid during recovery.

### Regression checks

- The SQLite single-image journey extended one deployment to three services, read both peers, exercised an outage and recovered before removal.
- The [SQLite MongoDB regression](secrets-mongodb.json) exercised a fresh sign-in and read, preserved the deployed v1 after saving v2, verified read-only access and isolation, revoked a running reader and removed applications in either order. The server kept both records with zero scoped users. This used the existing local database grants independently of the protected secret test.
- The [SQLite Kubernetes regression](secrets-kubernetes.json) ran one saved stateless graph on Docker and an isolated kind cluster, checked the same image digest, peer access, a scoped Kubernetes Secret, restart, stale destination, partial failure and cleanup. The disposable cluster was removed. It did not receive a named Docker secret.
- Web type checking and production build, .NET build and OCI contract checks passed. The .NET build retained ASPIRE010 for the disabled Aspire CLI bundle. The full first-slice suite, external secret stores, live infrastructure and deployment to the existing preview were outside this check.
