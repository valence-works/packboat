# Phase 5.9 · Build once, deploy twice

An organization owner has a reviewed Purchase approvals recipe in local Rivetline Studio. They want to run the same application in Development and Staging with separate PostgreSQL data. Success means seeing the same verified image digest on both receipts, different database names, and a fresh readiness observation for each deployment.

Keep the existing placement in view. Reuse **Deployments → Purchase approvals · Development connections**. A separate import library adds a second destination picker. The local operator connects one trusted Studio recipe and supplies a short list of empty PostgreSQL databases per placement.

    Import from Rivetline                   Purchase approvals · Development
    Verified build  [time · short build ID  ▾]    Refresh
    PostgreSQL      [development_approval   ▾]
    Review deployment
        Decisions, Workflows → primary → development_approval
        Approved image digest · Archive download · Empty store initialization
        Deploy application     Cancel
    Deployment receipt · Check readiness

Offer the Studio recipe link when no builds are ready. Keep selections after a failed review. Cancel discards the review without loading an image or initializing a store. Block deployment when the build, digest, manifest or grant has changed. Only owners can select and confirm. Members can inspect recorded status. Distinguish readiness at launch from a fresh observation. Show progress and actionable errors. Preserve the standalone file path on placements without the Studio connection.

Exercise a new Studio build and both placements through their real UI, including narrow layout, cancellation, stale selections, receipt reload and readiness. Verify actual workflow behavior and PostgreSQL isolation. Leave independent empty placements for the owner. This is a local shared-connection pilot. Integration of the Rivetline SDK behind a Packboat build provider remains a separate decision for later implementation.
