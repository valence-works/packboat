# 0021 · All new services are healthy before visitors move

25 December 2026. Owner approved the design. Works out the rollout from [Azure environments](0020-azure-environments.md) and uses the values from [settings per environment](0019-environment-values.md).

## Decision

Each service of an application is one Container App in the environment. An application has at most one public address. Packboat fills in the addresses that services use for each other.

    Applications → application → Deploy → Azure environment
      Review → what changes per service, the public address, missing secrets → Deploy
      Every service: Waiting → Starting → Healthy → Serving
        One fails → its reason, and the old version keeps serving
      Update | Roll back | Remove

- **Update.** Packboat starts a new revision of every service without traffic, waits until all of them are healthy, moves the traffic, and stops the old revisions. If Azure refuses to move one service, the services that already moved go back in the same way. If that fails too, the page says that visitors may see a mix of two versions, and the next deployment puts it right.
- **Every service has to keep running for a while before it counts as healthy.** That is 10 seconds after it answers its check, and 30 seconds without a port, because Azure can't ask such a service anything and calls it healthy even when it crashes over and over. A service that stopped before also needs 30 seconds. A stop starts the time again. When a service is down after its third restart, the deployment fails. A program that runs longer than this before it crashes still goes live. Its status in Operate then shows it. A longer wait would catch more, but it also delays every rollback. A program that is meant to finish, such as a script, can't be a service in Azure, because Azure starts it again every time.
- **Rollback.** Packboat starts the previous release again. A release records its images, settings and exact secret versions, so nothing is looked up or recalculated. Rolling back again returns to the newer release.
- **Interruption.** A release has a fixed identity that ends up in Azure's revision names. A worker that takes over sees what already runs and continues. If the new version turns out unhealthy by then, the worker looks at where Azure sends visitors. It starts the previous version again if that had stopped, waits until it is healthy, moves the visitors back and only then stops the new version. Each service goes back as soon as its own previous version is healthy, because that can depend on another service that went back first. One that doesn't become healthy in time stays where it is, and the page says so. A service without a port has no traffic to look at, so its previous version also starts again when somebody had stopped it in Azure.
- **Changes made in Azure.** Packboat stops before it touches anything and names the service. The owner can review again and choose to replace the change. This covers the image, variables, secrets, registries, ports, addresses and traffic. Settings that Packboat doesn't manage, such as a custom domain, are left alone and are no reason to stop. Azure refuses to drop a secret that a running revision uses and never returns its value, so somebody who added a secret and a variable for it in Azure has to remove both there first.
- **Remove.** The Container Apps go, the secret values stay. An app that doesn't carry this application's tag is never touched.

## Files

A service that keeps a folder gets an Azure Files share of its own. The share belongs to the environment and stays when somebody removes the application, so a new deployment of the same application finds its files again.

- **Every update and rollback starts with a snapshot of the share,** and so does a deployment that finds files from before a removal. The new version may change files that the old one can't read. Packboat keeps the last 20 snapshots of its own and leaves those of people alone. Restoring one happens in Azure. A rollback never brings old files back by itself.
- **Only the environment's subnet reaches the storage account.** Packboat creates the shares through Azure's management API, which the account's firewall doesn't cover.
- **Container Apps signs in with the account's key.** Signing in with an identity isn't in the stable version of Azure's API. The worker asks Azure for the key at each deployment and hands it to the environment. Packboat doesn't store it.
- During an update the old and new version use the same files for a moment.
- An environment that was created before this has no storage account. Adding one changes the network of the environment, and Packboat never changes existing infrastructure. Create a new environment instead.

## Secrets

The person types a value once. The portal writes it straight to the environment's Key Vault and keeps the address of that exact version, which is all that reaches Packboat's database and the worker. The services read the value with the environment's own identity. An empty field keeps the value from the last attempt.

The revisions of a Container App share its secrets. Azure refuses to remove one that a running revision uses, refuses to start a revision whose secret is gone, and checks every change against the template of the last attempt. So a deployment keeps the secrets of what still runs, drops the others, and a rollback first puts its own back. A withdrawn value stays referenced until the deployment after the one that replaced it.

The portal needs permission to write to that Key Vault. A hosted portal uses the identity from `Azure:ReaderClientId`, and the Pulumi program grants it. The role, Key Vault Secrets Officer, can also read values. Azure has no built-in role that only writes, and a custom role needs rights on the subscription that Packboat shouldn't have.

## Consequences

- Every service runs all the time. The [environment](0019-environment-values.md#copies-and-size) chooses the number of copies and their size, and the default is one copy with half a CPU core and 1 GB of memory. The number doesn’t follow the load. Container Apps restarts what stops, so the restart setting has no effect.
- Old and new services run next to each other for a moment. During the switch, a new service can still reach an old one, because services call each other by app name. A version must be able to work with the one before it.
- Azure publishes internal HTTP services on port 80, whatever port the container uses. Packboat adjusts the addresses it fills in. An address that somebody typed as a setting is not adjusted.
- Images must have a Linux AMD64 build that Azure can pull: a public image, or an Azure container registry on which the environment's identity has pull access. Packboat gives that access to registries in the resource group of the same connection. Packboat doesn't hand its other registry passwords to Azure.
- A custom container user is refused in the review.
- Names of Container Apps and secrets stay the same when somebody renames the application.
- Azure's own history of an application is not used. Packboat's journal says what runs, which is why a change outside Packboat needs a decision.

## Evidence

`tests/Packboat.Tests/Hosting/AzureApplicationTests.cs` runs the rollout against a simulated Container Apps service: update, rollback, an unhealthy service, a refused switch and its undo, an interruption before every change, a version that breaks after an interrupted switch, a change from outside, somebody else's app and a service that left the application. `AzureReleasePlanTests.cs` covers what a release contains. `--azure-environment` runs the journey in the browser with a fixture provider, including a refused secret, a failed update and a phone-sized review.

`AzureApplicationProof` runs three connected services in a real subscription. On 25 December 2026 it refused a first version that never became healthy, deployed, updated, refused a broken update, rolled back and removed everything. A deployment took a little under two minutes, a rollback too, and a broken version was refused after seven. A visitor who kept requesting the site during the update, the broken update and the rollback made 1217 requests, and none failed. A later plan for the environment had nothing to change.

Two earlier runs failed on the rollback. They showed Azure's rules for secrets described above, which the simulation now has too.

Not tested in Azure: an image from a private Azure registry, and a hosted portal that writes secrets with its own identity.
