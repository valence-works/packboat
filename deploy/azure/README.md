# Packboat on Azure staging

The Packboat portal and worker run as separate Container Apps. Keycloak handles sign-in and Azure SQL holds the portal queue and identity data in separate databases. Azure Batch runs each plan or build in its own one-node Linux pool. The worker publishes verified archives to a private ACR repository using a separate managed identity. The build node receives scoped Blob URLs for its inputs and outputs.

Existing installations use `nuplane` identifiers for Azure identities, registry paths, Pulumi state and Keycloak clients. Keep those identifiers when redeploying Packboat so it can access the same resources and resume pending operations. The templates in this folder only grant access to `nuplane/`, so leave `Portal__Namespace` unset here. New installations on [one server](../../docs/product/decisions/0023-one-server.md) use `packboat`.

## Pre-release cutover to Rivetline

Stop new submissions and all workers. Wait for every dispatched Batch job to finish or terminate it and verify that no tasks remain active or queued. Start the new deployment with an empty application database and a fresh artifact location outside the scope of any previous job’s write URLs. Keep the runner bootstrap files, identity configuration and published images. See [decision 0018](../../docs/product/decisions/0018-rivetline-runner.md).

## Provision staging

Use an approved subscription and resource group. Start with these Bicep templates in order, compiling each with `az bicep build --file <file>` before deployment.

1. Deploy `build-services.bicep` for private Blob containers, ACR, Batch, and workload identities. Check the pool quota and the total and per-family dedicated vCPU quotas in the Batch account. Set `batchVmSize` when deploying the portal to choose a size in a family with enough dedicated vCPUs. [Azure Batch quotas](https://learn.microsoft.com/azure/batch/batch-quota-limit)
2. Deploy `portal-data.bicep` for the Azure SQL logical server and the `portal` and `keycloak` databases. Create contained users `nuplane_portal`, `nuplane_worker`, and `nuplane_keycloak` in their respective databases. Portal and Keycloak run their schema migrations at startup. Use unique generated credentials through secure deployment parameters. The template allows Azure service traffic to SQL for this staging topology.
3. Deploy `identity-host.bicep`. In Keycloak, configure the invite-only realm with the portal's HTTPS callback and logout callback. Record its OIDC authority, confidential client secret, and the subject of the initial portal operator. Use a PKCE-enabled client with an exact callback URL.
4. Build and publish the `portal` and `worker` Dockerfile targets to `nuplane/system/portal` and `nuplane/system/worker` in the staging registry. Give the deployment principal write access to that namespace. Pass image references pinned to registry digests to `portal-host.bicep`.
5. Stage the `runner` target and `batch-task.sh` in the `build-artifacts` container under a versioned prefix. Pass the prefix and SHA-256 of the runner archive to `portal-host.bicep`. Give the deployment principal Blob Data Contributor on the containers used for bootstrap uploads.
6. Deploy `portal-host.bicep` with the SQL connection strings, Keycloak settings, feed URL, and outputs from `build-services.bicep`. Include `Command Timeout=180` in the portal and worker SQL connection strings to allow time for Wolverine's initial schema inspection. For a standard NuGet v3 feed, provide a read-only token if required. For a private Azure Blob feed, use the portal's managed identity and a service index under the `packages` container. Assign registered feeds to individual projects to resolve their transitive dependencies.

Keep deployment parameter files containing credentials outside version control. The templates accept secure parameters for the SQL, Keycloak and optional NuGet credentials.

Set the secure `workspaceCredentialKey` parameter to a Base64-encoded 32-byte random key for organization-owned connections. Keep the same key across portal and worker redeployments. Both services need it to read stored credentials and authorize per-plan feed requests. The portal uses stored feed credentials on behalf of the plan. Owners can register a NuGet feed using a read token and a public Azure Container Registry using a repository-scoped token. Grant that token `content/read` and `content/write` for the destination repository. Deploy the current runner bundle so reviewed plans include workspace revision, destination, and the locked package archives. [ACR repository-scoped tokens](https://learn.microsoft.com/azure/container-registry/container-registry-token-based-repository-permissions)

Set `batchWaitForPlanPoolRelease` for a pilot with one Azure Batch pool slot. Plans and builds across projects remain queued in the portal while another job is active or Azure is releasing its pool. Candidate publication runs on the worker.

Staging keeps one worker replica warm at 0.75 vCPU and 1.5 GiB and uses S0 for the portal database. To restore the previous sizes, deploy the host with `workerCpu=1` and `workerMemory=2Gi`, or deploy the data template with `portalDatabaseServiceObjective=S1`. Drain queued work before changing the database tier.

The worker also moves the `stable` tag. The portal serializes promotions per repository and checks the current digest against the reviewed digest before writing. Use the portal as the writer of that tag to coordinate concurrent promotions.

## Update Keycloak

`identity-host.bicep` names the Keycloak release. Deploying a newer one upgrades the `keycloak` database at its first start, and the older release can't use that database any more. Make sure that you can restore the database first. Nobody can sign in during the upgrade.

Deploy the portal of the same Packboat version first. An older portal doesn't ask Keycloak 26.8 to confirm the email address, and then new people can't accept their invitation. Password-setup links that the older portal sent have the same problem. They expire after 30 minutes at most, so wait that long between the two.

From a release before 26.8.2, do this right after the upgrade when you use invitation emails: in the customer realm, open the client `nuplane-invitations`, choose **Client scopes** and add `kc-admin-api` as a default scope. Until then Keycloak answers its requests with 401 and Packboat can't send invitations. Do the same for every other client of your own that uses the Admin REST API. The scope doesn't exist before the upgrade. [Keycloak upgrading guide](https://www.keycloak.org/docs/26.8.4/upgrading/)

## Deliver organization invitations

Deploy `invitation-email.bicep` to create Azure Communication Services Email with an Azure-managed sender domain. Create an SMTP username linked to a dedicated Microsoft Entra application and scope its email role to the Communication Services resource. Both Packboat and Keycloak use `smtp.azurecomm.net` on port 587 with STARTTLS. Use the return value `sender` as the From address. [Azure SMTP authentication](https://learn.microsoft.com/azure/communication-services/quickstarts/email/send-email-smtp/smtp-authentication)

Configure the shared customer realm's SMTP settings. Create a confidential `nuplane-invitations` client with service accounts enabled and interactive flows disabled. Give its service account the realm-management `manage-users` role in the customer realm. Allow the portal's HTTPS origin followed by `/invite/return/*` as the redirect URI. Keycloak emails password setup to new users and confirms ownership of the address. The portal sends the organization link directly to existing users.

Add `nuplane-invite-provisioned` under the realm's user profile attributes. Give only administrators permission to view and edit it. Packboat uses the attribute to restrict password setup to accounts created by its invitation service.

Assign the client scope `kc-admin-api` to `nuplane-invitations` as a default scope. Keycloak 26.8.2 and later refuse its requests without that scope.

Pass `invitationSmtpSender`, `invitationSmtpUsername`, and the secure `invitationSmtpPassword` and `invitationKeycloakSecret` to `portal-host.bicep`. It then turns on the portal's `Keycloak` feature, which makes these accounts. A portal that you configure yourself needs `CShells__Shells__api__Features__Keycloak=true` from this version on, and doesn't start when it sends invitations and has the Keycloak secret alone. With another provider, leave `invitationKeycloakSecret` out. Never leave it out with Keycloak: since this version Packboat then still sends invitations, also to people without an account. Update the SMTP secret in both services when rotating it. Organization owners can send or resend from **Organization access**. Resending replaces the previous link. The app records submission to the mail provider, and owners can retry if the submission fails. Keycloak password-setup links expire after 30 minutes at most, while portal invitations expire after seven days.

## Package the runner

```sh
docker buildx build --platform linux/amd64 --target runner --load \
  -f deploy/azure/Dockerfile -t nuplane-azure-runner:staging .
docker save nuplane-azure-runner:staging -o runner.tar
shasum -a 256 runner.tar
```

Upload `runner.tar` and `batch-task.sh` beneath the same versioned prefix. The runner includes Skopeo. Each build starts a temporary BuildKit container pinned by digest in `batch-task.sh` for OCI export, so the VM needs access to the BuildKit image and the pinned base registry. The task checks the runner archive digest and uses a conditional Blob create before execution. The worker adopts the Batch job ID after ambiguous dispatch. The task uploads `result.json` after the verified archive or plan inputs, so the worker can distinguish completed work from interrupted artifact transfer.

## Verify with a real build

- Sign in as the staging operator, create an organization, and use the owner invite. Add a developer and verify that another organization cannot see that project's plans or logs.
- In the developer session, select **Use a package from the connected feed**, enter a package ID and exact version, and review the pinned plan. Confirm the archive includes its package source and digest without feed credentials.
- Build and verify the plan, publish the candidate, and pull the recorded digest from ACR. Assign the user read access to the exact project repository. Confirm that another identity with no assignment cannot pull it. [ACR repository permissions](https://learn.microsoft.com/azure/container-registry/container-registry-rbac-abac-repository-permissions)
- Kill the worker after Batch accepts a build. On restart, check that it adopts the same Batch job and only one execution writes a verified result.

Previously provisioned sample projects continue to use the deployment's feed and registry unless an owner configures workspace resources for them.

## Customer registries and deployment targets

The **Container registries** page offers **Preview with Pulumi** when the operator has configured a cloud connection for the organization. The preview uses a Pulumi stack and saves the update plan. Approving it applies that plan and registers the resulting ACR in the workspace. The ACR uses the Basic SKU, with authenticated access to images and a public service endpoint. Assign it to an image project and set the repository to `nuplane/<project>`. Build and publish a candidate as usual.

If the connection includes a Container App, an organization owner can select a published candidate on **Releases**, choose **Review deployment**, and confirm the registry, repository, digest, and target. The worker verifies the published manifest, updates the named container on the existing app, and records the revision after Azure reports it active and healthy. The deployment uses the app's system-assigned identity to pull the image. Pulumi manages the registry and its access assignments in their own stack. Container App releases update the app through Azure's revision API and preserve its existing application settings.

### Authorize a connection

Have the customer administrator authorize the Azure identity against a dedicated registry resource group, and register the `Microsoft.ContainerRegistry` provider in that subscription. The identity running Pulumi needs permission to create the registry and write the two scoped role assignments. Use Azure role-assignment conditions where applicable to limit which roles and principals it can grant. When connecting an app, grant the identity read and update access on that specific app. Check that the app runs in single-revision mode, has a system-assigned identity, and contains the named container. The registry publisher and Container App identity receive ABAC permissions for `nuplane/*` on the ACR.

Set the following connection in the portal and worker configuration. The GUID key is a stable connection ID. Use the actual organization ID and approved Azure resource IDs and names. The publisher principal is the Entra object ID for the connection identity. The runtime principal is the app identity's object ID. `ContainerApp`, `ContainerAppResourceGroup`, `Container`, and `PullPrincipalId` can be omitted together for registry-only provisioning.

```json
{
  "Cloud": {
    "Connections": {
      "00000000-0000-0000-0000-000000000001": {
        "OrganizationId": "00000000-0000-0000-0000-000000000002",
        "Name": "Workload staging",
        "Provider": "azure",
        "Azure": {
          "SubscriptionId": "00000000-0000-0000-0000-000000000003",
          "TenantId": "00000000-0000-0000-0000-000000000004",
          "ResourceGroup": "rg-customer-registries",
          "Location": "westeurope",
          "Authentication": "WorkloadIdentity",
          "ClientId": "00000000-0000-0000-0000-000000000005",
          "TokenFilePath": "/var/run/secrets/azure/tokens/azure-identity-token",
          "PublisherPrincipalId": "00000000-0000-0000-0000-000000000006",
          "ContainerApp": "customer-staging",
          "ContainerAppResourceGroup": "rg-customer-apps",
          "Container": "application",
          "PullPrincipalId": "00000000-0000-0000-0000-000000000007"
        }
      }
    }
  }
}
```

Authentication options are `WorkloadIdentity` with `TokenFilePath`, `ManagedIdentity` with a user-assigned `ClientId`, `ClientSecret` with a deployment secret reference, and `Cli` for local development. Use secret-backed configuration for credentials. The app stores no Azure credentials in the registration, approval, or release records. Use a distinct connection ID for each customer authorization and keep it stable across redeploys.

For hosted deployments, use separate data-plane identities so the portal only needs registry read access. Set `Azure:PublisherClientId` to the worker's publishing identity and `Azure:PublisherPrincipalId` to its object ID. Set `Azure:ReaderClientId` and `Azure:ReaderPrincipalId` to the read identity's client and object IDs, and attach that identity to the portal and worker. The Pulumi program grants the same repository prefix to those identities. Attach the identity that provisions Azure resources only to the worker. If a separate data-plane identity is omitted, the connection authentication supplies it.

Configure `Cloud__PulumiBackend` on the worker with a durable Pulumi backend accessible to each worker instance. Use `Cloud__PulumiOrganization` and a secret-backed `Cloud__PulumiAccessToken` for Pulumi Cloud. For an Azure Blob backend, set `AZURE_CLIENT_ID` to the state backend's managed identity client ID and grant it Blob Data Contributor on the state container. For a self-managed backend, configure its access separately and provide a Pulumi secrets provider or a secret-backed `Cloud__PulumiPassphrase`. The worker image contains the pinned Pulumi CLI, the Azure Classic plug-in for registries and the Azure Native plug-in for environments. Keep the same backend across upgrades so recovered requests can find their existing stacks. For local proof, the browser suite uses a temporary file backend and Azure CLI authentication.

The job service handles approval, restart recovery, and state updates independently of the cloud provider. Each provider supplies its scope validation, Pulumi program and authentication, and rollout verification. The shared Pulumi code runs preview and apply, persists the native plan between them, and reads the provider's outputs. A new provider can use the same flow with its own supported Pulumi provider and registry authentication.

### Create environments for composed applications

**Environments → Create in Azure** uses the same connection. It creates a private network, a Container Apps environment, log storage, a Key Vault, a storage account and an identity in the connection's resource group. With PostgreSQL it also creates a database server with its own subnet, private DNS zone and identity. [Decision 0020](../../docs/product/decisions/0020-azure-environments.md) describes who owns what.

Use a dedicated resource group. Give the connection's identity these roles on that resource group only:

- **Contributor**, to create the resources.
- **Role Based Access Control Administrator**, with a condition that allows only the roles **Key Vault Secrets User** and **Key Vault Secrets Officer**. If the connection also creates registries, allow **Container Registry Repository Writer** and **Container Registry Repository Reader** too. If applications use another registry in the same resource group, also allow **Container Registry Repository Reader** when that registry uses repository permissions, and **AcrPull** when it doesn't.

An administrator registers these resource providers in the subscription once, because the identity can't: `Microsoft.App`, `Microsoft.ContainerService`, `Microsoft.Network`, `Microsoft.OperationalInsights`, `Microsoft.Insights`, `Microsoft.KeyVault`, `Microsoft.ManagedIdentity`, `Microsoft.Storage` and `Microsoft.DBforPostgreSQL`. For example: `az provider register --namespace Microsoft.App`.

A portal with its own identity (`Azure:ReaderClientId` and `Azure:ReaderPrincipalId`) gets **Key Vault Secrets Officer** on each environment's Key Vault, because it writes the secret values that people type. [Decision 0021](../../docs/product/decisions/0021-azure-rollout.md) explains the rollout.

Applications can use public images, and images from a private Azure container registry in the connection's resource group. A deployment gives the environment pull access to that one. Packboat doesn't take that access back. When no application there uses the registry any more, remove the role assignment of the environment's identity on it in Azure. For an Azure registry somewhere else, or when the connection's identity may not give access, give the environment's identity (its name ends in `-apps`) pull access on that registry: **Container Registry Repository Reader** for a registry that Packboat created or that uses repository permissions, and **AcrPull** for any other. Azure ignores AcrPull on the first kind.

An environment costs money without any app: Azure bills a load balancer and at least one public IP address. A PostgreSQL server is billed for as long as it exists. Packboat doesn't remove environments yet. To remove one by hand, delete only the resources whose tag `packboat-environment` has its ID. Other environments and registries of the same connection share the resource group, so don't delete the group while they are in use. Azure keeps the name of a deleted Key Vault reserved until its retention period ends.

### Verify against Azure

Build the solution and web app, install the Playwright browser, and make `az`, `pulumi`, and `skopeo` available on `PATH`. Sign in to Azure CLI as an operator authorized for a disposable resource group and a dedicated, existing Container App with external ingress on port `8080`. Point `NUPLANE_AZURE_PROOF` at a JSON file with `connectionId`, `subscription`, `tenant`, `location`, `resourceGroup`, `publisher`, `registry`, `app`, `appResourceGroup`, `container`, and `pullPrincipal`. Use a unique registry name and the CLI user's Entra object ID for `publisher`. Set `baseImage` to an optional digest-pinned CShells base image for Linux AMD64. Run `npm --prefix src/Web run test:e2e -- Sqlite`. The test creates a billable ACR, publishes a verified Linux AMD64 sample, updates the connected app, and saves the digest, revision, and HTTP result under `.artifacts/tests`. Use a dedicated test app because the operation changes its running image.

## Release to staging

Deploy meaningful user-facing and operational milestones after the merged revision passes both database suites. Use the same commit for the portal, worker and Batch runner when their contracts change. Record the previous revision and runner bundle before rollout. Verify the served web asset, worker readiness and a signed-in journey on the staging URL. For a hosted Berth release, exercise a separate, authorized workload Container App and verify its served digest and HTTP response.

The hosted Berth observes Azure using the portal's configured `Azure:ReaderClientId`. Grant that identity read access to the specific connected workload app and its revisions (`Microsoft.App/containerApps/read` and `Microsoft.App/containerApps/revisions/read`). The worker uses its deployment identity for updates. A missing read grant appears as an unavailable observation in the inspector. The hosted Berth uses Azure's reported revision and public HTTP ingress. The local Docker Berth requires a local runner.

API clients first POST the publication, image and connection to the project's `/deployments/review` endpoint. Submit the returned review unchanged to `/deployments` to approve it. A changed target or expired ticket requires a fresh review. The worker rechecks the Azure configuration before updating and uses `If-Match` when Azure supplies an ETag. Without an ETag, a third-party edit between the last read and the update can still race. The worker subsequently verifies the requested revision and image.
