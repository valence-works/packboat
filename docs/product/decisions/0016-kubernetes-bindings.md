# Existing databases in the local Kubernetes namespace

Local pilot implementation choice, 22 December 2026. Extends decisions 0009–0011. Keep the saved requirement portable. The namespace operator supplies existing database access and retains ownership of its lifecycle.

## Operator journey

Open a saved version, choose Kubernetes, then select the database node. Offer a labeled list of compatible endpoints and access levels. Show a clear next step if none are available. Reset the choice when switching destinations. Review the consumer, logical requirement, namespace, host, allocation and access before deployment. Keep these details available in the running application's service inspector. Reuse the diagram to show the service connected to its external database. Selecting the database or link reveals the current endpoint and access. Keep the operator's objects out of deployment removal. Use keyboard controls and check the review on a narrow screen.

## Boundaries

The existing namespace marker lists approved grants. Each binds a single saved version, image, consumer and logical input to an existing Service and a separate immutable Secret. Trust the namespace operator to provision and revoke actual database permissions and never reuse a Secret name. The runner has no permission to read Secrets. The portal accepts only a grant ID. Invalidate outstanding reviews when the marker or backing Service changes. Block new delivery after grant removal. Show loss of a grant on an existing deployment. Running processes keep their existing environment until retired.

Keep mounts and database provisioning outside this pilot. For a change, deploy a second reviewed copy, verify it, then retire the previous copy. If the replacement fails, remove its owned objects and keep the original serving. Never remove the operator's objects. Test writer and reader against a real shared database, denied writes, changed reviews, recovery, removal and the unchanged original Docker deployment in isolated local runs.
