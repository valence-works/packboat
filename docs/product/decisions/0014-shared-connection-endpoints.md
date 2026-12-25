# Review a shared connection in a named environment

Local Docker pilot under the approved shared resources design. The workspace owner wants to change the endpoint for a running database once, see the effect on each application and preserve both data and permissions.

## Journey

Open **Resources**, select Staging, then create or find a workspace server. Assign that server to a saved version's database requirement in the same environment. Private allocations remain the default. Grant Reporting access to Harbor Notes separately before assigning the existing allocation. The grant belongs to this environment and the exact saved version, service and requirement.

Open **Shared connection** on the server. Keep the environment and server visible. Use the existing settings editor and review so Follow, Pin, Override and Reset behave consistently. Start each consumer on its original endpoint until explicitly selected. Show current and proposed endpoints, allocation and role, including the reason an override remains unchanged. Only offer verified aliases of this launch on this environment's private network. Show the interruption and recovery consequences before approval. Back keeps the draft. Cancel leaves running services untouched.

The resource card gives context that a separate list of hostnames would lose. Keep Local available as the initial choice. Hide editing from users without owner access. If the server, volume, grants, deployment revision, current settings or aliases cannot be verified, stop and require a fresh review. Show loading, retry, no consumers, unsupported automatic replacement, no changes and pending recovery in place.

## Local acceptance

Review two followers and one override by keyboard and on a narrow screen. Apply once. Both followers must use the second alias to read the original record. Reporting must still be denied a write. Customer Portal must retain its independent record, endpoint and container. Verify the same image, allocation, credentials and grants. Cover a stale plan and an ambiguous alias. Keep physical inputs and secret values out of the saved graph. No server move, database migration, new image, cross-environment access or Kubernetes storage policy is implied.
