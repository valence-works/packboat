# 0020 · Pulumi owns the infrastructure, the rollout owns the apps

25 December 2026. Owner approved, together with Azure Container Apps as the first target for composed applications. Extends [reusable definitions](0009-application-definitions.md) and [named environments](0012-docker-environments.md).

## Decision

| | Pulumi | Packboat's rollout |
| --- | --- | --- |
| Owns | Network, Container Apps environment, logs, Key Vault, storage account, identities, [PostgreSQL server](0022-azure-postgresql.md) | Container Apps, their versions, traffic and settings, file shares, databases and logins |
| Runs when | An owner creates or changes an environment | Someone deploys, updates, rolls back or removes an application |
| Approved by | Reviewing the Pulumi plan | Reviewing the application change |

The Pulumi program does not contain the apps. Running it again can't undo an image update, because it doesn't know that the app exists. Rejected: Pulumi owning the apps, which turns each image update into an infrastructure run, and Pulumi creating an app while ignoring later changes, which gives one resource two owners.

New stacks use the Azure Native provider. Registry stacks stay on Azure Classic, because moving live registries carries risk and gains nothing now.

## An owner creates an environment

    Environments → Create in Azure → name (and connection, if there are several)
      Show the plan → what Pulumi creates, where, and what costs money without any app
      Approve and create | Discard
      Creating → Ready, with the domain for apps
                 Failed → reason → Try again, which continues with what exists
                                   → Stop trying, which frees the environment and leaves Azure's resources

Only an owner sees this. Nothing is created before approval, and only the previewed plan can be applied. A changed connection invalidates the plan. The environment keeps the identity of a named environment that isn't in use yet, so its settings and history stay together. A plan that would change or delete existing infrastructure is refused.

Creating takes minutes, and a worker can stop halfway. Packboat therefore saves the environment before it touches Azure, so nobody else can take its name or connect it to another target. A repeated attempt waits until Azure is done, adds what the stopped run was still creating to Pulumi's state, and compares that state with Azure before it applies the plan. When Azure itself failed to create the Container Apps environment, an administrator deletes that one resource first. Packboat never deletes it, because it can't tell a failed creation from a failed change to a running environment.

## Consequences

- The environment gets its own network, because Azure can't change that later and a private database needs it. Azure then bills a load balancer and at least one public IP address for as long as the environment exists. [Azure documentation](https://learn.microsoft.com/azure/container-apps/custom-virtual-networks)
- Logs go through Azure Monitor, so no workspace key ends up in the plan or in Pulumi's state.
- Apps get one shared identity that can read secrets in this environment's Key Vault. Applications that must not read each other's secrets need separate environments.
- The Azure resource names contain the environment's first name and never change. Renaming an environment changes only what Packboat shows.
- Azure answers with version stamps (`etag`) that change by themselves, and Pulumi records them as settings. Packboat removes them from the saved state after every refresh. Otherwise a next plan looks like a change and is refused. A real change that somebody made in Azure is still refused.
- Creating an environment has its own queue, so registries and deployments don't wait for it.
- Removing an environment is not part of Packboat yet. Its network, Container Apps environment, Key Vault, storage account and identity are protected against deletion by Pulumi.

## Evidence

`tests/Packboat.Tests/Hosting/AzureEnvironmentTests.cs` runs the real Pulumi engine and Azure Native provider against a simulated Azure Resource Manager. It covers the plan, the apply, a repeated request, a run after an image update, a refused resource, an environment that fails after Azure accepted it, a worker that stops halfway, and resources that were deleted outside Packboat. `--azure-environment` runs the owner's journey in the browser with a fixture provider. The simulation accepts any well-formed resource, so `AzureEnvironmentProof` does the same in a real subscription on request. On 25 December 2026 it created an environment, stopped the worker halfway, continued, and a second run had nothing to change. The whole run took four minutes. The first attempt found the changing version stamps described above, which the simulation now has too.
