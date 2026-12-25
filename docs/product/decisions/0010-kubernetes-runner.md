# 0010 · A Kubernetes target in the local runner

**Direction selected by the owner** · Run a replaceable module in the existing Packboat runner with operator-configured access to one namespace. [Saved versions](0009-application-definitions.md) stay independent of the target. An in-cluster agent and an export workflow can be added later.

## First local journey

A deployment manager has a working version on Docker. They want to test the same version on a disposable Kubernetes cluster while the first deployment continues to run.

    Applications → Saved applications → Open version
      Deployment target   Local Docker | Kubernetes · namespace
      Services and connections · required secret values
      Review deployment → version, image digests, private addresses and operations
      Deploy application → status and service graph · Remove application

Keep the target beside the name. Start on Docker. Offer the extra target only in the configured workspace. Pin the choice at review. Keep drafts on validation errors and back navigation. An operator can compare both deployments under Applications. Show private addresses in the graph and inspection view. Removal needs confirmation and affects only the selected deployment. Read-only members may observe deployments.

For this proof, preserve the declared restart policy with individual Pods. Use cluster-internal Services, immutable per-service Secrets and HTTP readiness checks. Show the lack of external access and automatic Pod replacement before deployment. Reject incompatible assignments explicitly. Storage and database lifecycle decisions remain separate. Verify a real cross-service read using the same immutable version in both runtimes, isolation of secret values, authorization boundaries, stale approvals, runner restart, cleanup and preservation of the original deployment.

## Execution boundary

The pilot uses one dedicated namespace for one workspace on a loopback cluster. Only the runner reads the operator's CA and short-lived token file. No request chooses the API endpoint, credentials, namespace, service account or a raw manifest. The test harness owns temporary cluster setup. The product cannot create namespaces, configure clusters or grant itself access. Protect the reviewed plan for a specific actor, workspace and destination. Use unique names and Kubernetes UID preconditions for removal. Keep a value-free journal so a failed run can be inspected and cleaned up after restart.
