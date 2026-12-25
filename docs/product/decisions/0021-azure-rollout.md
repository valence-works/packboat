# 0021 · All new services are healthy before visitors move

25 December 2026. Owner approved the design. Works out the rollout from [Azure environments](0020-azure-environments.md) and uses the values from [settings per environment](0019-environment-values.md).

## Decision

Each service of an application is one Container App in the environment. An application has at most one public address. Packboat fills in the addresses that services use for each other.

    Applications → Azure → Deploy a version → saved version, environment
      Review → what changes per service, the public address, missing secrets → Deploy
      Every service: Waiting → Starting → Healthy → Serving
        One fails → its reason, and the old version keeps serving
      Update | Roll back | Remove

- **Update.** Packboat starts a new revision of every service without traffic, waits until all of them are healthy, moves the traffic, and stops the old revisions. If Azure refuses to move one service, the services that already moved go back. If that fails too, the page says that visitors may see a mix of two versions, and the next deployment puts it right.
- **Rollback.** Packboat starts the previous release again. A release records its images, settings and exact secret versions, so nothing is looked up or recalculated. Rolling back again returns to the newer release.
- **Interruption.** A release has a fixed identity that ends up in Azure's revision names. A worker that takes over sees what already runs and continues.
- **Changes made in Azure.** Packboat stops before it touches anything and names the service. The owner can review again and choose to replace the change. This covers the image, variables, secrets, registries, ports, addresses and traffic. Settings that Packboat doesn't manage, such as a custom domain, are left alone and are no reason to stop. Azure refuses to drop a secret that a running revision uses and never returns its value, so somebody who added a secret and a variable for it in Azure has to remove both there first.
- **Remove.** The Container Apps go, the secret values stay. An app that doesn't carry this application's tag is never touched.

## Secrets

The person types a value once. The portal writes it straight to the environment's Key Vault and keeps the address of that exact version, which is all that reaches Packboat's database and the worker. The services read the value with the environment's own identity. An empty field keeps the value from the last attempt.

The revisions of a Container App share its secrets. Azure refuses to remove one that a running revision uses, refuses to start a revision whose secret is gone, and checks every change against the template of the last attempt. So a deployment keeps the secrets of what still runs, drops the others, and a rollback first puts its own back. A withdrawn value stays referenced until the deployment after the one that replaced it.

The portal needs permission to write to that Key Vault. A hosted portal uses the identity from `Azure:ReaderClientId`, and the Pulumi program grants it. The role, Key Vault Secrets Officer, can also read values. Azure has no built-in role that only writes, and a custom role needs rights on the subscription that Packboat shouldn't have.

## Consequences

- Every service runs all the time. The [environment](0019-environment-values.md#copies-and-size) chooses the number of copies and their size, and the default is one copy with half a CPU core and 1 GB of memory. The number doesn’t follow the load. Container Apps restarts what stops, so the restart setting has no effect.
- Old and new services run next to each other for a moment. During the switch, a new service can still reach an old one, because services call each other by app name. A version must be able to work with the one before it.
- Azure publishes internal HTTP services on port 80, whatever port the container uses. Packboat adjusts the addresses it fills in. An address that somebody typed as a setting is not adjusted.
- Images must have a Linux AMD64 build that Azure can pull: a public image, or an Azure container registry on which the environment's identity has pull access. Packboat doesn't hand its other registry passwords to Azure.
- Databases, file storage and a custom container user are refused in the review. The first two follow in the next step.
- Names of Container Apps and secrets stay the same when somebody renames the application.
- Azure's own history of an application is not used. Packboat's journal says what runs, which is why a change outside Packboat needs a decision.

## Evidence

`tests/Packboat.Tests/Hosting/AzureApplicationTests.cs` runs the rollout against a simulated Container Apps service: update, rollback, an unhealthy service, a refused switch and its undo, an interruption before every change, a change from outside, somebody else's app and a service that left the application. `AzureReleasePlanTests.cs` covers what a release contains. `--azure-environment` runs the journey in the browser with a fixture provider, including a refused secret, a failed update and a phone-sized review.

`AzureApplicationProof` runs three connected services in a real subscription. On 25 December 2026 it refused a first version that never became healthy, deployed, updated, refused a broken update, rolled back and removed everything. A deployment took a little under two minutes, a rollback too, and a broken version was refused after seven. A visitor who kept requesting the site during the update, the broken update and the rollback made 1217 requests, and none failed. A later plan for the environment had nothing to change.

Two earlier runs failed on the rollback. They showed Azure's rules for secrets described above, which the simulation now has too.

Not tested in Azure: an image from a private Azure registry, and a hosted portal that writes secrets with its own identity.
