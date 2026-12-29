# Architectural decisions

| Decision | Status | Scope |
| --- | --- | --- |
| [0001 · Independent products and compatible hosts](0001-independent-hosts.md) | Owner-approved direction, source audit complete | Package compatibility, product boundaries and cross-host proof |
| [0002 · Organization identity and configured relationships](0002-system-identities.md) | Owner-approved separation, relational design selected for P0 | Logical identity, deployment evidence and presentation |
| [0003 · Deployment change preview](0003-deployment-change-preview.md) | Selected for the preview increment | Shared change set, construction study and future execution boundary |
| [0004 · Add monitoring to a running application](0004-connected-monitoring.md) | Owner approved endpoint scope and review flow | Local Docker, reviewed execution and recovery |
| [0005 · Inspect a recorded connected system](0005-connected-service-observations.md) | Architecture reviewed for #51 | Provenance, tenant-scoped immutable observations and three inspection surfaces |
| [0006 · Explain severity at an observed instant](0006-observed-severity-and-impact.md) | Architecture reviewed for #52 | Server-owned event assessment, expected stops, corroboration and dependency impact |
| [0007 · Reuse a capability across independently released portals](0007-two-business-portals.md) | Architecture reviewed for #54 | Shared packages, portal-owned configuration, independent release and storage evidence |
| [0008 · Image build providers](0008-image-build-providers.md) | Superseded for stock projects by 0018 | Build provider boundary and independent image deployment |
| [0009 · Reusable application definitions](0009-application-definitions.md) | Owner-approved direction | Editable compositions, immutable versions and deployment inputs |
| [0010 · Kubernetes in the runner](0010-kubernetes-runner.md) | Owner-approved execution boundary | Optional local target, single namespace, private service network |
| [0011 · Read-only access to an existing database](0011-allocation-grants.md) | Owner-approved grant lifetime | One saved version, service, requirement and environment |
| [0012 · Docker environments](0012-docker-environments.md) | Owner-approved isolation | Separate Docker networks for named environments and an unchanged Local path |
| [0013 · Protected secret grants](0013-protected-secret-grants.md) | Owner-approved grant lifetime | Reviewed rotations for an exact saved version, service, input and environment |
| [0014 · Shared connection endpoints](0014-shared-connection-endpoints.md) | Local pilot | Verified aliases for a single managed database |
| [0015 · Rollout recovery](0015-rollout-recovery.md) | Local pilot | A current owner reviews the actual state before resuming recovery |
| [0016 · Kubernetes database assignments](0016-kubernetes-bindings.md) | Local pilot | Operator-granted access to an existing Service and Secret |
| [0017 · Managed Kubernetes readiness](0017-managed-kubernetes.md) | Local pilot | Namespace checks, private pulls and service recovery |
| [0018 · Build and verify with Rivetline](0018-rivetline-runner.md) | Owner approved for #123 | Stock host, reviewed package inputs, offline verification and a clean start |
| [0019 · Application file and values per environment](0019-environment-values.md) | Owner approved | Names from the application, values from the environment, YAML later |
| [0020 · Azure environments](0020-azure-environments.md) | Owner approved | Pulumi owns the infrastructure, the rollout owns the apps |
| [0021 · Azure rollout](0021-azure-rollout.md) | Owner approved | All new services are healthy before visitors move, and a rollback restores the exact release |
| [0022 · PostgreSQL in Azure](0022-azure-postgresql.md) | Owner approved | One private server per environment, one database and login per service |
| [0023 · Packboat on one server](0023-one-server.md) | Owner approved | One command installs and maintains Packboat, with an encrypted backup elsewhere |
| [0024 · Health of applications in Azure](0024-application-health.md) | Owner approved | A check every minute, the rules for each status, and never an old answer as the current one |
| [0025 · Permissions](0025-permissions.md) | Owner approved | One check on every address, for people now and for keys later |
| [0026 · Keys and the API for programs](0026-api-keys.md) | Owner approved | `/api/v1`, keys, their limits and how errors look |
| [0027 · Builds for programs and the .NET client](0027-api-client.md) | Owner approved | Builds in one request, results instead of exceptions, and how the client is released |
| [0028 · Any provider for signing in, or none](0028-sign-in.md) | Owner approved | OpenID Connect by settings, Keycloak's extras as a feature, and a switch for the website |
| [0029 · Infrastructure through the API](0029-infrastructure.md) | Owner approved | Logins for Azure in the database, next to those of the server |
| [0030 · Access through the API](0030-access.md) | Owner approved | Members keep the result of their roles, and groups count when somebody signs in |
| [0031 · A stable API and client](0031-stable-api.md) | Owner approved | `v1` only grows, and a release stops when it doesn't |
| [0032 · The portal uses the API](0032-portal-uses-the-api.md) | Owner approved | What somebody does in the portal goes through `/api/v1`, and nothing changes by accident |
| [0033 · Templates are application files](0033-templates.md) | Owner approved | A template is a file with questions, and moves between Packboats |
| [0034 · Programs that other people made](0034-programs-from-others.md) | Owner approved | Public registries, and database settings under the names that a program reads |

The [typed relationship API](../../api/connected-system.md) implements decision 0002. The [versioned deployment template contract](../../deployment-template-contract.md) and [protected distribution proof](../../protected-distribution.md) describe the two other executable foundations.

Earlier decisions and evidence remain in the [Harbor construction study](../../reviews/artisan-harbor/construction-architecture.md), [district discovery](../../discovery/expandable-districts.md), [publication Blueprint](../../discovery/logical-blueprint.md) and [Orchard storage contract](../../orchard-core-template.md). Date a replacement decision, link it to the previous one and identify the migration or user-visible consequence.
