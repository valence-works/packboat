# Named Docker environments and shared settings

A workspace owner can deploy the same version to two named environments on an existing local Docker engine.

1. Create **Staging** and **Production** in **Environments**. These are names inside the disposable local workspace.
2. Open **Applications**, open a saved version, choose **Local Docker**, select the environment and review its deployment inputs. The first approval associates that environment with the engine. A workspace owner must approve this step.
3. Choose **Deploy application**. Repeat in the second environment. Both copies can use the same service and volume names. Open each deployment to see its endpoint. The original **Local** option remains available without setup.

The environment ID scopes the bridge, service aliases, volumes, runner journals and operations. A rename keeps this identity. The same Docker host still controls all containers. An organization requiring a stronger isolation boundary should use separate infrastructure. Each environment has its own database grants. [Shared connection changes](shared-connections.md) are available for a workspace server in a named environment.

[Environment decision](../../product/decisions/0012-docker-environments.md) · [Deployments](environment-deployments.png) · [Narrow review](environment-mobile.png)

## Review a shared setting

Open a Staging deployment and choose **Shared settings**. Enter a name such as `TEAM_MESSAGE` and an ordinary value. Choose each service input explicitly. Packboat offers saved ordinary variables, excluding secret inputs and generated connections. A matching name alone grants no subscription.

| Selection | What the next review does |
|---|---|
| Saved value | Use the immutable application's value and detach from this setting. |
| Follow | Apply the reviewed value of this named setting. |
| Pin | Keep the selected revision across later releases. |
| Override | Supply a value for this service only. |
| Reset | Preview returning a pin or override to Follow. |

Choose **Review change**. Check **Update** and **Unchanged** before approving. Changing the suggested setting only changes which setting is offered first. A selection with the same effective value preserves the existing container. Editing or cancelling makes no deployment changes.

The local pilot supports workspace owners and stateless leaf services with a published HTTP endpoint and a readiness check. Input selections belong to a deployment. A new deployment starts with saved values. Do not enter credentials here. Ordinary setting revisions are stored in the environment's runner directory. The private Docker API still allows an operator to inspect a container's environment.

## Recovery

Replacements use the existing digest, runtime settings, network alias and an ephemeral loopback port. Expect a brief interruption and check the new address. The runner retains the original containers until every replacement passes readiness. It commits by atomically replacing the environment catalog. If a later replacement fails or the runner stops, open **Shared settings** and choose **Review recovery**. Check each service and confirm **Recover services** or **Finish cleanup** as appropriate. A current workspace owner can handle this even when the previous approver has lost access. [Recovery and evidence](rollout-recovery.md) cover the detailed checks. Other deployment changes in that environment remain blocked until recovery finishes. This procedure covers container configuration only. It cannot undo writes an application has made to another system.

## Local evidence

Product revision `ad7790ad26386a896eb02b572cfce9b64cc6a2ee` includes the environment work from `4753fb85b9502348231e1182f46b91c36a781a39`. The checks ran on macOS arm64 with Linux arm64 containers. Staging and Production here were disposable local environments. No live targets were involved.

| Check | SQLite | SQL Server |
|---|---|---|
| Saved v1 in Local and two named environments, independent Docker DNS and volumes, restart, stale review and removal | [Passed](environments-sqlite.json) | [Passed](environments-sqlserver.json) |
| Two followers, one override, pin, reset, no-op, suggestion, stale approval and recovery | [Passed](shared-settings-sqlite.json) | [Passed](shared-settings-sqlserver.json) |
| Same stateless graph on Docker and isolated Kubernetes, peer response, restart, cleanup | [Passed](settings-kubernetes.json) | Not repeated for this revision |

The [signed-in test](../../../tests/shared-settings.mjs) used a relay returning its effective `MESSAGE` over HTTP. The first review changed no containers. Both followers picked up v2 with new container IDs and the same digests. The portal's override kept its ID. Pinning Reporting to v1 held through v3. Reset brought it to v3. The second consumer then failed readiness during a separate rollout. The runner restored the original IDs and values. A forced runner exit during another attempt left a recoverable operation and blocked removal. Recovery and a successful retry survived restart. Production kept its original container IDs. This is the ordinary setting pilot. Secret rotation, connection changes and a combined rollout require separate proof.

[Review](settings-review.png) · [Mobile review](settings-mobile.png) · [Recovery](settings-recovery.png)

Run after building the web app and solution, with the local test images available.

```sh
dotnet run --project tests/OciRegistryChecks
npm --prefix src/Web run test:e2e -- Sqlite --application-definitions --docker-environments --shared-settings
npm --prefix src/Web run test:e2e -- SqlServer --application-definitions --docker-environments --shared-settings
tests/local-kubernetes.sh Sqlite
```

If Docker's local pools are exhausted, choose unused, non-overlapping bridge subnets. The harness accepts `PACKBOAT_PILOT_SUBNET_SERVICES` for Local and the runner accepts `Runner__Docker__EnvironmentSubnets__0` and `Runner__Docker__EnvironmentSubnets__1` for the two named environments. The first settings browser attempt timed out selecting the environment by label. The corrected test uses its accessible combobox name. Both reruns passed. The .NET build reported the existing Aspire CLI bundle warning. The full first-slice suite was outside this check.
