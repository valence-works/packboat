# Phase 5.8 · Import a reviewed application

A signed-in organization owner has a verified Rivetline build and a local placement prepared by the operator. They want to deploy the same image to Development and Staging with separate PostgreSQL bindings. Success means each placement has its own receipt, the expected database contains the workflow and decision, and the results survive a restart.

Use the existing **Deployments → Purchase approvals · Development connections** panel. Keep the service and environment visible. A global upload page would require choosing the same placement again.

    Import application requirements       Purchase approvals · Development
    Choose application-requirements.json  → Review deployment
    Decisions   primary → development_approval
    Workflows   primary → development_approval
    Empty database initialization · Image details
    Deploy application                     Cancel

The file supplies logical intent only. An operator authorizes the image and prepares local grants independently. Members see status. Only owners can review and deploy. Keep the file in memory during review, clear it on cancel and never launch on selection. Show a waiting state during review and startup. Reject an unsupported file before launch. A stale review requires another review. An ambiguous launch blocks retries pending inspection. Show the recorded receipt after reload without inferring ongoing health.

Verify the signed-in flow, narrow layout, cancellation, read-only and organization boundaries, stale input and duplicate deployment. Check actual readiness, execution, persistence, isolation and restart against disposable PostgreSQL. Keep this local pilot independent of hosted delivery and Elsa GA.
